using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GameVault.Core.Library;

namespace GameVault.Core.CloudSaves
{
    /// <summary>
    /// A Steam emulator of cracks (RUNE, CODEX, Goldberg...): the files that tell it in a game's folder, and where it
    /// keeps the saves a game makes through Steam's cloud (its "remote" files). Each emulator has its own folder, so a
    /// new version of a game with another crack does not find the save of the previous one.
    /// </summary>
    /// <param name="Markers">
    /// A file name ("*.rne"), a folder ("SmartSteamEmu/"), a path's end ("steam_settings/configs.*.ini"), or a file
    /// holding a word ("steam_emu.ini~RUNE").
    /// </param>
    /// <param name="LocalSave">Markers telling that the emulator keeps the saves in the game's folder instead.</param>
    /// <param name="Saves">"{AppData}", "{LocalAppData}" or "{Public}" then the folder, with "{AppId}".</param>
    public record SteamEmulator(string Id, string Name, IReadOnlyList<string> Markers, IReadOnlyList<string> LocalSave, IReadOnlyList<string> Saves);

    /// <summary>The Windows folders the emulators' save folders start from (inside the Wine prefix on Linux).</summary>
    public record WindowsFolders(string AppData, string LocalAppData, string Public);

    /// <summary>A folder holding Steam cloud files of the game; <see cref="Emulator"/> is null for one in the game's folder.</summary>
    public record EmulatorSaveFolder(SteamEmulator? Emulator, string Path, DateTime LastChange);

    /// <summary>The emulator the installed version uses, and the folder it reads the saves from.</summary>
    public record EmulatorSaveTarget(string AppId, SteamEmulator Emulator, string Folder);

    /// <summary>A save of another emulator copied to the folder of the installed version's (the original is left).</summary>
    public record CarriedOverSave(EmulatorSaveFolder From, EmulatorSaveTarget To);

    /// <summary>
    /// The saves Steam emulators keep, followed whatever the crack: in a cloud save as "gamevault-steam/remote" (the
    /// same for every emulator, with the game's Steam id), put back into the folder of the installed version's
    /// emulator, and carried over from another emulator's folder when the installed version has none yet.
    /// </summary>
    public static class SteamEmulatorSaves
    {
        public const string BackupFolder = "gamevault-steam";
        private const string InfoFile = "save.json";
        private const string FilesFolder = "remote";
        /// <summary>Steam's test game: cracks that pretend to be it share its id, so its saves are nobody's.</summary>
        private const string Spacewar = "480";
        private const int Depth = 6;
        private const int MaxEntries = 100_000;
        private static readonly string[] Roots = { "{AppData}", "{LocalAppData}", "{Public}" };

        private static readonly Lazy<IReadOnlyList<SteamEmulator>> all = new(() =>
        {
            using Stream? stream = typeof(SteamEmulatorSaves).Assembly.GetManifestResourceStream("GameVault.Core.CloudSaves.steam-emulators.json");
            return stream == null ? Array.Empty<SteamEmulator>() : Parse(new StreamReader(stream).ReadToEnd());
        });

        /// <summary>The emulators of steam-emulators.json (kept with the client), the most telling first.</summary>
        public static IReadOnlyList<SteamEmulator> All => all.Value;

        /// <summary>The emulators of a JSON list; one without an id, a name or a valid save folder is left out.</summary>
        public static IReadOnlyList<SteamEmulator> Parse(string json)
        {
            var emulators = new List<SteamEmulator>();
            foreach (JsonNode? node in JsonNode.Parse(json) as JsonArray ?? new JsonArray())
            {
                if (node is not JsonObject item)
                    continue;
                // A save folder starts from a known Windows folder and names the game: nothing else is written to
                var saves = Texts(item, "saves").Where(s => Roots.Contains(s.Split('/')[0]) && s.Contains("{AppId}") && !s.Split('/').Contains("..")).ToList();
                string id = Text(item, "id"), name = Text(item, "name");
                if (id == "" || name == "" || saves.Count == 0)
                    continue;
                emulators.Add(new SteamEmulator(id, name, Texts(item, "markers"), Texts(item, "localSave"), saves));
            }
            return emulators;
        }

        private static string Text(JsonObject item, string key) => item[key] is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : "";

        private static List<string> Texts(JsonObject item, string key) =>
            (item[key] as JsonArray ?? new JsonArray()).Select(n => n is JsonValue v && v.TryGetValue(out string? t) ? t.Trim() : "").Where(t => t != "").ToList();

        #region The installed version
        /// <summary>The game's files and folders ("/" separators, folders end with "/"), SanctuaryVault's kept crack left out.</summary>
        internal static List<string> Entries(string installation)
        {
            var entries = new List<string>();
            if (!Directory.Exists(installation))
                return entries;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = Depth, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (FileSystemInfo entry in new DirectoryInfo(installation).EnumerateFileSystemInfos("*", options))
            {
                string relative = Path.GetRelativePath(installation, entry.FullName).Replace('\\', '/');
                if (relative.Equals(CrackFolder.FolderName, StringComparison.OrdinalIgnoreCase) || relative.StartsWith(CrackFolder.FolderName + "/", StringComparison.OrdinalIgnoreCase))
                    continue;
                entries.Add(entry is DirectoryInfo ? relative + "/" : relative);
                if (entries.Count >= MaxEntries)
                    break;
            }
            return entries;
        }

        internal static bool Matches(string marker, IReadOnlyList<string> entries, string installation)
        {
            string pattern = marker, word = "";
            int tilde = marker.IndexOf('~');
            if (tilde > 0)
            {
                pattern = marker[..tilde];
                word = marker[(tilde + 1)..];
            }
            bool folder = pattern.EndsWith('/');
            string[] parts = pattern.TrimEnd('/').Split('/');
            foreach (string entry in entries)
            {
                if (entry.EndsWith('/') != folder)
                    continue;
                string[] names = entry.TrimEnd('/').Split('/');
                if (names.Length < parts.Length)
                    continue;
                bool same = true;
                for (int i = 1; i <= parts.Length && same; i++)
                    same = Glob(parts[^i], names[^i]);
                if (same && (word == "" || Holds(Path.Combine(installation, entry), word)))
                    return true;
            }
            return false;
        }

        private static bool Glob(string pattern, string name) =>
            Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase);

        /// <summary>A small text file holding a word (whole when it is one: "FLT" is not in "DEFAULT"), or starting a line with a setting.</summary>
        private static bool Holds(string file, string word)
        {
            try
            {
                if (new FileInfo(file).Length > 1_000_000)
                    return false;
                string text = File.ReadAllText(file);
                return word.All(c => char.IsLetterOrDigit(c) || c == '_')
                    ? Regex.IsMatch(text, $@"(?<![A-Za-z0-9_]){Regex.Escape(word)}(?![A-Za-z0-9_])", RegexOptions.IgnoreCase)
                    // A setting ("local_save_path=./saves"): at the start of a line, not in a comment
                    : Regex.IsMatch(text, $@"^[ \t]*{Regex.Escape(word)}", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>
        /// The emulator of the installed version: the one of the crack SanctuaryVault applied ("RUNE"), else the first
        /// whose files are in the game's folder. Null for a game without one (a DRM-free version, the real Steam).
        /// </summary>
        public static SteamEmulator? Detect(string installation, IReadOnlyList<SteamEmulator>? emulators = null) =>
            Detect(installation, Entries(installation), emulators ?? All);

        private static SteamEmulator? Detect(string installation, IReadOnlyList<string> entries, IReadOnlyList<SteamEmulator> emulators)
        {
            if (CrackFolder.Read(installation) is { Applied: true } ledger)
            {
                string group = Simple(ledger.Name);
                if (emulators.FirstOrDefault(e => Simple(e.Id) == group || Simple(e.Name) == group) is SteamEmulator named)
                    return named;
            }
            return emulators.FirstOrDefault(e => e.Markers.Any(m => Matches(m, entries, installation)));
        }

        private static string Simple(string name) => new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        /// <summary>The game's Steam id, written in its emulator's settings (steam_emu.ini, steam_appid.txt...).</summary>
        public static string? AppIdOf(string installation) => AppIdOf(installation, Entries(installation));

        private static string? AppIdOf(string installation, IReadOnlyList<string> entries)
        {
            (string File, string? Key)[] sources =
            {
                ("steam_emu.ini", "AppId"), ("OnlineFix.ini", "RealAppId"), ("SmartSteamEmu.ini", "AppId"), ("steam_appid.txt", null),
            };
            foreach ((string file, string? key) in sources)
            {
                foreach (string entry in entries.Where(e => Path.GetFileName(e).Equals(file, StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Count(c => c == '/')))
                {
                    string text;
                    try { text = new FileInfo(Path.Combine(installation, entry)).Length > 1_000_000 ? "" : File.ReadAllText(Path.Combine(installation, entry)); }
                    catch (IOException) { continue; }
                    catch (UnauthorizedAccessException) { continue; }
                    Match match = key == null
                        ? Regex.Match(text, @"^\s*(\d{1,10})\b")
                        : Regex.Match(text, $@"^\s*{key}\s*=\s*(\d{{1,10}})\b", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                    if (match.Success && match.Groups[1].Value != Spacewar && match.Groups[1].Value.TrimStart('0') != "")
                        return match.Groups[1].Value.TrimStart('0');
                }
            }
            return null;
        }

        /// <summary>The save folders of an emulator for a game, as on this computer.</summary>
        public static List<string> FoldersOf(SteamEmulator emulator, string appId, WindowsFolders windows) =>
            emulator.Saves.Select(template =>
            {
                string[] parts = template.Split('/');
                string root = parts[0] switch { "{AppData}" => windows.AppData, "{LocalAppData}" => windows.LocalAppData, _ => windows.Public };
                return Path.Combine(new[] { root }.Concat(parts.Skip(1).Select(p => p.Replace("{AppId}", appId))).ToArray());
            }).ToList();

        /// <summary>
        /// Where the installed version's emulator reads the saves: its folder that has some, else its first one; in the
        /// game's folder when the emulator is told to keep them there. Null when there is no emulator or Steam id, or
        /// for saves kept in the game's folder that the game did not make yet (where they go is not known).
        /// </summary>
        public static EmulatorSaveTarget? Target(string installation, WindowsFolders windows, IReadOnlyList<SteamEmulator>? emulators = null) =>
            Target(installation, Entries(installation), windows, emulators ?? All);

        private static EmulatorSaveTarget? Target(string installation, IReadOnlyList<string> entries, WindowsFolders windows, IReadOnlyList<SteamEmulator> emulators)
        {
            if (Detect(installation, entries, emulators) is not SteamEmulator emulator || AppIdOf(installation, entries) is not string appId)
                return null;
            if (emulator.LocalSave.Any(m => Matches(m, entries, installation)))
                return InGameFolder(installation, entries, appId) is string local ? new EmulatorSaveTarget(appId, emulator, local) : null;
            List<string> folders = FoldersOf(emulator, appId, windows);
            return new EmulatorSaveTarget(appId, emulator, folders.FirstOrDefault(f => LastChangeOf(f) != null) ?? folders[0]);
        }

        /// <summary>A "&lt;app id&gt;/remote" folder in the game's folder: saves an emulator keeps beside the game.</summary>
        private static string? InGameFolder(string installation, IReadOnlyList<string> entries, string appId) =>
            entries.Where(e => e.EndsWith('/') && e.TrimEnd('/').Split('/') is { Length: >= 2 } n && n[^1].Equals(FilesFolder, StringComparison.OrdinalIgnoreCase) && n[^2] == appId)
                .Select(e => Path.Combine(installation, e.TrimEnd('/'))).FirstOrDefault();

        /// <summary>Newest write time (UTC) of the folder's files, null when it has none.</summary>
        public static DateTime? LastChangeOf(string folder)
        {
            if (!Directory.Exists(folder))
                return null;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            DateTime? newest = null;
            foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*", options))
                if (newest == null || file.LastWriteTimeUtc > newest)
                    newest = file.LastWriteTimeUtc;
            return newest;
        }

        /// <summary>The folders holding saves of the game: those of every emulator, and the game's own.</summary>
        public static List<EmulatorSaveFolder> Existing(string installation, string appId, WindowsFolders windows, IReadOnlyList<SteamEmulator>? emulators = null) =>
            Existing(installation, Entries(installation), appId, windows, emulators ?? All);

        private static List<EmulatorSaveFolder> Existing(string installation, IReadOnlyList<string> entries, string appId, WindowsFolders windows, IReadOnlyList<SteamEmulator> emulators)
        {
            var found = new List<EmulatorSaveFolder>();
            foreach (SteamEmulator emulator in emulators)
                foreach (string folder in FoldersOf(emulator, appId, windows))
                    if (LastChangeOf(folder) is DateTime changed && !found.Any(f => SamePath(f.Path, folder)))
                        found.Add(new EmulatorSaveFolder(emulator, folder, changed));
            if (InGameFolder(installation, entries, appId) is string local && LastChangeOf(local) is DateTime localChange && !found.Any(f => SamePath(f.Path, local)))
                found.Add(new EmulatorSaveFolder(null, local, localChange));
            return found;
        }

        private static bool SamePath(string one, string other) =>
            string.Equals(Path.GetFullPath(one).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(other).TrimEnd(Path.DirectorySeparatorChar),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        /// <summary>
        /// The saves of the game as the installed version has them: in its emulator's folder, else (a version not
        /// played yet, a game without a known emulator) the newest folder of another emulator. Null when there is none.
        /// </summary>
        public static EmulatorSaveFolder? SavesOf(string installation, WindowsFolders windows, IReadOnlyList<SteamEmulator>? emulators = null) =>
            SavesOf(installation, Entries(installation), windows, emulators ?? All).Saves;

        private static (string? AppId, EmulatorSaveFolder? Saves) SavesOf(string installation, IReadOnlyList<string> entries, WindowsFolders windows, IReadOnlyList<SteamEmulator> emulators)
        {
            EmulatorSaveTarget? target = Target(installation, entries, windows, emulators);
            if (target != null && LastChangeOf(target.Folder) is DateTime changed)
                return (target.AppId, new EmulatorSaveFolder(target.Emulator, target.Folder, changed));
            string? appId = target?.AppId ?? AppIdOf(installation, entries);
            return (appId, appId == null ? null : Existing(installation, entries, appId, windows, emulators).OrderByDescending(f => f.LastChange).FirstOrDefault());
        }
        #endregion

        /// <summary>
        /// Before the game starts: when its emulator's folder has no save, the newest save of another emulator (an
        /// earlier version's crack) is copied there. The other folder is left as it was. Null when nothing was copied.
        /// </summary>
        public static CarriedOverSave? CarryOver(string installation, WindowsFolders windows, IReadOnlyList<SteamEmulator>? emulators = null)
        {
            emulators ??= All;
            List<string> entries = Entries(installation);
            if (Target(installation, entries, windows, emulators) is not EmulatorSaveTarget target || LastChangeOf(target.Folder) != null)
                return null;
            EmulatorSaveFolder? from = Existing(installation, entries, target.AppId, windows, emulators)
                .Where(f => !SamePath(f.Path, target.Folder)).OrderByDescending(f => f.LastChange).FirstOrDefault();
            if (from == null)
                return null;
            CopyFolder(from.Path, target.Folder);
            return new CarriedOverSave(from, target);
        }

        /// <summary>
        /// Adds the game's emulator saves to a cloud save being made in <paramref name="backup"/>, as
        /// "gamevault-steam/remote" with the game's Steam id. Returns the folder they came from, null when there are none.
        /// </summary>
        public static EmulatorSaveFolder? AddToBackup(string installation, WindowsFolders windows, string backup, IReadOnlyList<SteamEmulator>? emulators = null)
        {
            var (appId, found) = SavesOf(installation, Entries(installation), windows, emulators ?? All);
            if (appId == null || found is not EmulatorSaveFolder saves)
                return null;
            string folder = Path.Combine(backup, BackupFolder);
            CopyFolder(saves.Path, Path.Combine(folder, FilesFolder));
            File.WriteAllText(Path.Combine(folder, InfoFile), JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["appId"] = appId,
                ["emulator"] = saves.Emulator?.Id ?? "",
            }));
            return saves;
        }

        /// <summary>A cloud save (extracted in <paramref name="extracted"/>) that has emulator saves.</summary>
        public static bool IsIn(string extracted) => Info(extracted) != null;

        private static string? Info(string extracted) => Directory.Exists(extracted)
            ? Directory.EnumerateFiles(extracted, InfoFile, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3 })
                .FirstOrDefault(f => Path.GetFileName(Path.GetDirectoryName(f)) == BackupFolder)
            : null;

        /// <summary>
        /// Puts the emulator saves of an extracted cloud save into the installed version's emulator folder (or, with no
        /// emulator found, the one they came from), then takes them out of <paramref name="extracted"/> (Ludusavi
        /// restores the rest). Returns the folder written to; null when the cloud save has none.
        /// </summary>
        public static string? RestoreFromBackup(string extracted, string installation, WindowsFolders windows, IReadOnlyList<SteamEmulator>? emulators = null)
        {
            emulators ??= All;
            if (Info(extracted) is not string info)
                return null;
            string folder = Path.GetDirectoryName(info)!;
            string appId = "", emulatorId = "";
            try
            {
                var values = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(info)) ?? new();
                appId = values.GetValueOrDefault("appId", "");
                emulatorId = values.GetValueOrDefault("emulator", "");
            }
            catch (JsonException) { }
            string? written = null;
            // The id names a folder: digits only
            if (Regex.IsMatch(appId, @"^\d{1,10}$"))
            {
                string? to = Target(installation, windows, emulators)?.Folder
                    ?? (emulators.FirstOrDefault(e => e.Id == emulatorId) is SteamEmulator from ? FoldersOf(from, appId, windows)[0] : null);
                if (to != null && Directory.Exists(Path.Combine(folder, FilesFolder)))
                {
                    CopyFolder(Path.Combine(folder, FilesFolder), to);
                    written = to;
                }
            }
            Directory.Delete(folder, true);
            return written;
        }

        /// <summary>Copies a folder's files over another's, with their times (a copy is not a newer save).</summary>
        internal static void CopyFolder(string from, string to)
        {
            Directory.CreateDirectory(to);
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (FileInfo file in new DirectoryInfo(from).EnumerateFiles("*", options))
            {
                string target = Path.Combine(to, Path.GetRelativePath(from, file.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string temp = target + ".gvpart";
                file.CopyTo(temp, true);
                File.Move(temp, target, true);
                File.SetLastWriteTimeUtc(target, file.LastWriteTimeUtc);
            }
        }
    }
}
