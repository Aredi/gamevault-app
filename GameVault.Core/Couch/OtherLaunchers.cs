using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameVault.Core.Couch
{
    /// <summary>A game another launcher installed on this PC (Steam, Epic, GOG), as the living-room mode starts it.</summary>
    /// <param name="Launch">What starts it: a link of its launcher ("steam://rungameid/…"), or its program for GOG.</param>
    public sealed record OtherGame(string Store, string Id, string Name, string Launch, string? Arguments = null, string? WorkingDirectory = null, string? CoverFile = null, string? CoverUrl = null)
    {
        public string Key => $"{Store}:{Id}";
    }

    /// <summary>
    /// Reads the games of the other launchers from their own files: Steam's libraries (libraryfolders.vdf and each
    /// game's appmanifest), Epic's manifests (*.item) and GOG's list (Windows' registry, read by the client).
    /// Nothing is changed in them.
    /// </summary>
    public static class OtherLaunchers
    {
        public const string Steam = "steam", Epic = "epic", Gog = "gog";

        /// <summary>Steam's own tools, not games: Proton, its runtimes, the redistributables.</summary>
        private static readonly Regex SteamTools = new(@"^(Proton\b|Steam Linux Runtime|Steamworks Common Redistributables|SteamVR\b|Steam Audio)", RegexOptions.IgnoreCase);
        private static readonly HashSet<string> SteamToolIds = new() { "228980", "1070560", "1391110", "1628350", "1493710", "2180100", "250820" };

        /// <summary>
        /// Valve's KeyValues text ("key" "value" and "key" { … }), as libraryfolders.vdf and the .acf files are written.
        /// Keys are compared without case. A broken file gives what could be read.
        /// </summary>
        public static Dictionary<string, object> ParseVdf(string text)
        {
            var root = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<Dictionary<string, object>>();
            stack.Push(root);
            string? key = null;
            foreach (Match token in Regex.Matches(text, @"""((?:[^""\\]|\\.)*)""|([{}])"))
            {
                if (token.Groups[2].Success)
                {
                    if (token.Groups[2].Value == "{")
                    {
                        var child = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                        stack.Peek()[key ?? ""] = child;
                        stack.Push(child);
                        key = null;
                    }
                    else if (stack.Count > 1)
                        stack.Pop();
                    continue;
                }
                string value = Regex.Unescape(token.Groups[1].Value);
                if (key == null)
                    key = value;
                else
                {
                    stack.Peek()[key] = value;
                    key = null;
                }
            }
            return root;
        }

        private static Dictionary<string, object>? Section(Dictionary<string, object> parent, string key) =>
            parent.TryGetValue(key, out object? value) ? value as Dictionary<string, object> : null;

        private static string? Text(Dictionary<string, object> parent, string key) =>
            parent.TryGetValue(key, out object? value) ? value as string : null;

        /// <summary>The Steam libraries: Steam's folder, and the others libraryfolders.vdf names.</summary>
        public static List<string> SteamLibraries(string steamRoot)
        {
            var libraries = new List<string> { steamRoot };
            string file = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            try
            {
                if (File.Exists(file) && Section(ParseVdf(File.ReadAllText(file)), "libraryfolders") is { } folders)
                    foreach (object entry in folders.Values)
                        if (entry is Dictionary<string, object> folder && Text(folder, "path") is { Length: > 0 } path)
                            libraries.Add(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Ignored(ex);
            }
            return libraries.Select(l => Path.TrimEndingDirectorySeparator(l)).Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToList();
        }

        /// <summary>The games installed in Steam's libraries (fully installed, Steam's tools left out), with their cover kept by Steam.</summary>
        public static List<OtherGame> SteamGames(string steamRoot)
        {
            var games = new Dictionary<string, OtherGame>();
            foreach (string library in SteamLibraries(steamRoot))
            {
                string apps = Path.Combine(library, "steamapps");
                if (!Directory.Exists(apps))
                    continue;
                IEnumerable<string> manifests;
                try { manifests = Directory.EnumerateFiles(apps, "appmanifest_*.acf").ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Ignored(ex);
                    continue;
                }
                foreach (string manifest in manifests)
                {
                    try
                    {
                        if (Section(ParseVdf(File.ReadAllText(manifest)), "AppState") is not { } state || Text(state, "appid") is not { Length: > 0 } id
                            || Text(state, "name") is not { Length: > 0 } name || SteamTools.IsMatch(name) || SteamToolIds.Contains(id))
                            continue;
                        // 4: fully installed (an update waiting adds other flags)
                        if (!long.TryParse(Text(state, "StateFlags"), out long flags) || (flags & 4) == 0)
                            continue;
                        games.TryAdd(id, new OtherGame(Steam, id, name, $"steam://rungameid/{id}", CoverFile: SteamCover(steamRoot, id),
                            CoverUrl: $"https://cdn.akamai.steamstatic.com/steam/apps/{id}/library_600x900.jpg"));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Log.Ignored(ex);
                    }
                }
            }
            return games.Values.ToList();
        }

        /// <summary>The portrait cover Steam's library keeps, in its older ("123_library_600x900.jpg") or newer ("123/…") place.</summary>
        private static string? SteamCover(string steamRoot, string id)
        {
            string cache = Path.Combine(steamRoot, "appcache", "librarycache");
            foreach (string file in new[] { Path.Combine(cache, $"{id}_library_600x900.jpg"), Path.Combine(cache, id, "library_600x900.jpg") })
                if (File.Exists(file))
                    return file;
            return null;
        }

        /// <summary>The games Epic's launcher installed: its manifests (C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests), not the add-ons.</summary>
        public static List<OtherGame> EpicGames(string manifestsFolder)
        {
            var games = new List<OtherGame>();
            if (!Directory.Exists(manifestsFolder))
                return games;
            foreach (string file in Directory.EnumerateFiles(manifestsFolder, "*.item"))
            {
                try
                {
                    using JsonDocument json = JsonDocument.Parse(File.ReadAllText(file));
                    JsonElement item = json.RootElement;
                    string? Value(string name) => item.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                    bool Flag(string name) => item.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.True;
                    string? app = Value("AppName"), name = Value("DisplayName"), space = Value("CatalogNamespace"), catalogItem = Value("CatalogItemId");
                    if (app == null || name == null || space == null || catalogItem == null || Flag("bIsIncompleteInstall"))
                        continue;
                    // An add-on names the game it belongs to
                    if (Value("MainGameAppName") is { Length: > 0 } main && main != app)
                        continue;
                    if (Value("InstallLocation") is { Length: > 0 } location && !Directory.Exists(location))
                        continue;
                    string link = $"com.epicgames.launcher://apps/{Uri.EscapeDataString(space)}%3A{Uri.EscapeDataString(catalogItem)}%3A{Uri.EscapeDataString(app)}?action=launch&silent=true";
                    games.Add(new OtherGame(Epic, app, name, link));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    Log.Ignored(ex);
                }
            }
            return games;
        }

        /// <summary>A GOG game as Windows' registry lists it (HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\{id}): started by its own program.</summary>
        public static OtherGame? GogGame(string id, IReadOnlyDictionary<string, string> values)
        {
            string? Value(string name) => values.TryGetValue(name, out string? v) && !string.IsNullOrWhiteSpace(v) ? v : null;
            if (Value("gameName") is not string name || Value("exe") is not string exe || !File.Exists(exe))
                return null;
            // A DLC is listed with the game it needs
            if (Value("dependsOn") is { Length: > 0 })
                return null;
            return new OtherGame(Gog, id, name, exe, Value("launchParam"), Value("workingDir") ?? Path.GetDirectoryName(exe));
        }

        /// <summary>One list, by name; a game in two launchers is shown once per launcher.</summary>
        public static List<OtherGame> Sorted(IEnumerable<OtherGame> games) =>
            games.GroupBy(g => g.Key).Select(g => g.First()).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
