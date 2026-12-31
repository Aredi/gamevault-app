using System.Globalization;
using System.Text.Json;

namespace GameVault.Core.CloudSaves
{
    /// <summary>An achievement of a cracked game: its Steam name, what it is called, and when it was earned (null: not yet).</summary>
    public sealed record CrackAchievement(string Name, string DisplayName, string? Description, bool Hidden, DateTime? EarnedAt);

    /// <summary>
    /// The achievements a cracked PC game earned, read from the files its Steam emulator keeps: RUNE and CODEX's
    /// achievements.ini, ONLINE-FIX's Stats/Achievements.ini, Goldberg's and gbe_fork's achievements.json (EMPRESS and
    /// RLD! where they are usually written). Every emulator's file is read, so a version with another crack keeps them.
    /// Their names come from the crack's steam_settings/achievements.json when it has one.
    /// </summary>
    public static class CrackAchievements
    {
        /// <summary>
        /// Where the emulators write them, from the Windows folders (inside the Wine prefix on Linux).
        /// shortcut: EMPRESS's and RLD!'s are where such releases usually write them, not checked on a real one.
        /// </summary>
        public static List<string> Files(string appId, WindowsFolders windows) => new()
        {
            Path.Combine(windows.Public, "Documents", "Steam", "RUNE", appId, "achievements.ini"),
            Path.Combine(windows.Public, "Documents", "Steam", "CODEX", appId, "achievements.ini"),
            Path.Combine(windows.AppData, "Steam", "CODEX", appId, "achievements.ini"),
            Path.Combine(windows.Public, "Documents", "OnlineFix", appId, "Stats", "Achievements.ini"),
            Path.Combine(windows.AppData, "GSE Saves", appId, "achievements.json"),
            Path.Combine(windows.AppData, "Goldberg SteamEmu Saves", appId, "achievements.json"),
            Path.Combine(windows.AppData, "EMPRESS", "remote", appId, "achievements.json"),
            Path.Combine(windows.Public, "Documents", "EMPRESS", appId, "remote", appId, "achievements.json"),
            Path.Combine(windows.ProgramData, "RLD!", appId, "achievements.ini"),
        };

        /// <summary>The achievements earned in one of these files, by their Steam name; none when it can not be read.</summary>
        public static Dictionary<string, DateTime?> Parse(string file, string text)
        {
            try
            {
                return file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? ParseJson(text) : ParseIni(text);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                Log.Ignored(ex);
                return new();
            }
        }

        private static DateTime? FromUnix(long seconds) => seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(Math.Min(seconds, 253402300799)).UtcDateTime : null;

        private static bool IsTrue(string value) => value.Trim().Trim('"') is "1" or "true" or "True" or "TRUE";

        /// <summary>[NAME] with Achieved=1 and UnlockTime= (RUNE, CODEX), achieved=true and timestamp= (ONLINE-FIX).</summary>
        private static Dictionary<string, DateTime?> ParseIni(string text)
        {
            var earned = new Dictionary<string, DateTime?>(StringComparer.Ordinal);
            string? section = null;
            bool achieved = false;
            DateTime? at = null;
            void Close()
            {
                if (section != null && achieved && !section.Equals("SteamAchievements", StringComparison.OrdinalIgnoreCase))
                    earned[section] = at;
            }
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    Close();
                    section = line[1..^1].Trim();
                    achieved = false;
                    at = null;
                    continue;
                }
                int equals = line.IndexOf('=');
                if (section == null || equals <= 0)
                    continue;
                string key = line[..equals].Trim().ToLowerInvariant();
                string value = line[(equals + 1)..].Trim();
                if (key is "achieved" or "state" or "earned")
                    achieved = IsTrue(value);
                else if (key is "unlocktime" or "timestamp" or "time" or "earned_time" && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long seconds))
                    at = FromUnix(seconds);
            }
            Close();
            return earned;
        }

        /// <summary>{"NAME": {"earned": true, "earned_time": 1700000000}} (Goldberg), or a list of {name, achieved, unlock_time}.</summary>
        private static Dictionary<string, DateTime?> ParseJson(string text)
        {
            var earned = new Dictionary<string, DateTime?>(StringComparer.Ordinal);
            using JsonDocument json = JsonDocument.Parse(text);
            IEnumerable<(string Name, JsonElement Value)> items = json.RootElement.ValueKind switch
            {
                JsonValueKind.Object => json.RootElement.EnumerateObject().Select(p => (p.Name, p.Value)),
                JsonValueKind.Array => json.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    .Select(e => (e.GetProperty("name").GetString()!, e)),
                _ => Enumerable.Empty<(string, JsonElement)>(),
            };
            foreach (var (name, value) in items)
            {
                if (value.ValueKind != JsonValueKind.Object)
                    continue;
                bool achieved = new[] { "earned", "achieved" }.Any(key => value.TryGetProperty(key, out var e)
                    && (e.ValueKind == JsonValueKind.True || e.ValueKind == JsonValueKind.Number && e.GetDouble() != 0 || e.ValueKind == JsonValueKind.String && IsTrue(e.GetString()!)));
                if (!achieved)
                    continue;
                long seconds = 0;
                foreach (string key in new[] { "earned_time", "unlock_time", "UnlockTime", "time" })
                    if (value.TryGetProperty(key, out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt64(out seconds))
                        break;
                earned[name] = FromUnix(seconds);
            }
            return earned;
        }

        /// <summary>The crack's list of the game's achievements (steam_settings/achievements.json), French names first.</summary>
        public static List<CrackAchievement> Definitions(string installation) => Definitions(installation, SteamEmulatorSaves.Entries(installation));

        private static List<CrackAchievement> Definitions(string installation, IReadOnlyList<string> entries)
        {
            string? file = entries
                .Where(e => e.Replace('\\', '/').EndsWith("steam_settings/achievements.json", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Count(c => c == '/')).Select(e => Path.Combine(installation, e)).FirstOrDefault();
            if (file == null)
                return new();
            try { return ParseDefinitions(File.ReadAllText(file)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Ignored(ex);
                return new();
            }
        }

        public static List<CrackAchievement> ParseDefinitions(string text)
        {
            try
            {
                using JsonDocument json = JsonDocument.Parse(text);
                if (json.RootElement.ValueKind != JsonValueKind.Array)
                    return new();
                static string? Text(JsonElement e, string key)
                {
                    if (!e.TryGetProperty(key, out var v))
                        return null;
                    if (v.ValueKind == JsonValueKind.String)
                        return v.GetString();
                    if (v.ValueKind == JsonValueKind.Object)
                        foreach (string language in new[] { "french", "english" })
                            if (v.TryGetProperty(language, out var t) && t.ValueKind == JsonValueKind.String)
                                return t.GetString();
                    return null;
                }
                return json.RootElement.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    .Select(e =>
                    {
                        string name = e.GetProperty("name").GetString()!;
                        bool hidden = e.TryGetProperty("hidden", out var h) && (h.ValueKind == JsonValueKind.Number ? h.GetInt32() != 0 : h.ValueKind == JsonValueKind.String ? IsTrue(h.GetString()!) : h.ValueKind == JsonValueKind.True);
                        return new CrackAchievement(name, Text(e, "displayName") is { Length: > 0 } shown ? shown : Pretty(name), Text(e, "description"), hidden, null);
                    })
                    .ToList();
            }
            catch (JsonException ex)
            {
                Log.Ignored(ex);
                return new();
            }
        }

        /// <summary>"ACH_WIN_ONE_GAME" as "Win one game", when nothing better names it.</summary>
        public static string Pretty(string name)
        {
            string words = name.StartsWith("ACH_", StringComparison.OrdinalIgnoreCase) ? name[4..] : name;
            words = words.Replace('_', ' ').Trim().ToLowerInvariant();
            return words.Length == 0 ? name : char.ToUpperInvariant(words[0]) + words[1..];
        }

        /// <summary>
        /// The game's achievements: the crack's list with what was earned in any emulator's file (the earliest date kept),
        /// and the earned ones the list does not name. Null without the game's Steam id.
        /// </summary>
        /// <summary>The game's Steam number and its achievements, earned or not; null when no crack of the game gives its number.</summary>
        public static (string AppId, List<CrackAchievement> All)? Of(string installation, WindowsFolders windows)
        {
            // The game's folder is walked once: it can hold many files
            List<string> entries = SteamEmulatorSaves.Entries(installation);
            if (SteamEmulatorSaves.AppIdOf(installation, entries) is not string appId)
                return null;
            var earned = new Dictionary<string, DateTime?>(StringComparer.Ordinal);
            foreach (string file in Files(appId, windows).Where(File.Exists))
            {
                string text;
                try { text = new FileInfo(file).Length > 5_000_000 ? "" : File.ReadAllText(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Ignored(ex);
                    continue;
                }
                foreach (var (name, at) in Parse(file, text))
                    earned[name] = earned.TryGetValue(name, out DateTime? known) && known != null && (at == null || known < at) ? known : at;
            }
            return (appId, Merge(Definitions(installation, entries), earned));
        }

        public static List<CrackAchievement> Merge(List<CrackAchievement> definitions, IReadOnlyDictionary<string, DateTime?> earned)
        {
            var named = definitions.Select(d => earned.TryGetValue(d.Name, out DateTime? at) ? d with { EarnedAt = at ?? DateTime.MinValue } : d).ToList();
            var known = definitions.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
            named.AddRange(earned.Where(e => !known.Contains(e.Key)).Select(e => new CrackAchievement(e.Key, Pretty(e.Key), null, false, e.Value ?? DateTime.MinValue)));
            return named;
        }
    }
}
