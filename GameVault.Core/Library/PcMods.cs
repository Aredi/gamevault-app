using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameVault.Core.Library
{
    /// <summary>A file a mod put in the game's folder, relative ("/"); its size and time once written: a file an update replaced since is the game's again.</summary>
    public sealed record PcModFile(string Path, long Size, DateTime WrittenAt, bool Replaced);

    /// <summary>A mod SanctuaryVault put in a PC game's folder, from GameBanana, Thunderstore or Nexus Mods.</summary>
    public sealed class PcMod
    {
        /// <summary>GameBanana's mod (older ledgers have only it), else 0.</summary>
        public int ModId { get; set; }
        public int FileId { get; set; }
        /// <summary>"" for GameBanana, else "thunderstore" or "nexus".</summary>
        public string Source { get; set; } = "";
        /// <summary>Thunderstore's "Namespace-Name", Nexus Mods' "domain-modId": letters, digits, "_" and "-" only.</summary>
        public string Key { get; set; } = "";
        /// <summary>The version installed, when the source says it ("5.4.2333").</summary>
        public string? Version { get; set; }
        /// <summary>The mod in the ledger and its originals' folder: "12", "thunderstore-denikson-BepInExPack_Valheim".</summary>
        [System.Text.Json.Serialization.JsonIgnore] public string Id => Source.Length == 0 ? ModId.ToString() : $"{Source}-{Key}";
        public string Name { get; set; } = "";
        public DateTime At { get; set; }
        public List<PcModFile> Files { get; set; } = new();
        /// <summary>The folders it made, relative: taken away with it when empty.</summary>
        public List<string> Folders { get; set; } = new();
    }

    /// <summary>
    /// The mods of a PC game: an opened mod's files go where the game has folders of the same names ("Data/...",
    /// "Content/Paks/..."), else in its Unreal "~mods" folder, its program's folder (a .dll, an .asi) or its "Mods"
    /// folder. The game's files a mod replaces are kept in "gamevault-mods", so taking it away puts them back.
    /// </summary>
    public static partial class PcMods
    {
        public const string FolderName = "gamevault-mods";
        private static readonly StringComparison Same = StringComparison.OrdinalIgnoreCase;

        private static string LedgerFile(string installation) => Path.Combine(installation, FolderName, "mods.json");
        private static string Originals(string installation, string id) => Path.Combine(installation, FolderName, "originals", id);

        [GeneratedRegex(@"^[A-Za-z0-9_\-]{1,160}$")]
        private static partial Regex SafeId();

        public static List<PcMod> Installed(string installation)
        {
            try { return File.Exists(LedgerFile(installation)) ? JsonSerializer.Deserialize<List<PcMod>>(File.ReadAllText(LedgerFile(installation))) ?? new() : new(); }
            catch (JsonException) { return new(); }
        }

        private static void Write(string installation, List<PcMod> mods)
        {
            Directory.CreateDirectory(Path.Combine(installation, FolderName));
            string temp = LedgerFile(installation) + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(mods));
            File.Move(temp, LedgerFile(installation), true);
        }

        [GeneratedRegex(@"(^|/)(read ?me|license|licence|changelog|change ?log|credits|install(ation)?)[^/]*\.(txt|md|pdf|html?|rtf)$|\.url$", RegexOptions.IgnoreCase)]
        private static partial Regex Documentation();

        /// <summary>The mod's files, relative ("/"), its read-me and links left out.</summary>
        public static List<string> FilesOf(string opened) =>
            Directory.EnumerateFiles(opened, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Select(file => Path.GetRelativePath(opened, file).Replace('\\', '/'))
                .Where(file => !Documentation().IsMatch(file))
                .OrderBy(file => file, StringComparer.Ordinal)
                .ToList();

        private static string? Under(string file, string folder) =>
            folder.Length == 0 ? file : file.StartsWith(folder + "/", Same) ? file[(folder.Length + 1)..] : null;

        private static string Join(string folder, string rest) => folder.Length == 0 ? rest : rest.Length == 0 ? folder : folder + "/" + rest;

        /// <summary>
        /// Where the opened mod goes: its folder <c>From</c> (the archive's top, or a folder all its files are in) to the
        /// game's folder <c>To</c>, both relative. Null when nothing says, or two places say it as well: nothing is put at random.
        /// </summary>
        /// <param name="programFolder">The folder of the game's program, where loaders and plugins (.dll, .asi) go.</param>
        public static (string From, string To)? Place(string installation, string opened, string? programFolder)
        {
            List<string> files = FilesOf(opened);
            if (files.Count == 0)
                return null;

            // The game's folders and the names in each, the folders of SanctuaryVault left out
            var folders = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase) { [""] = new(StringComparer.OrdinalIgnoreCase) };
            var holding = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (string entry in Directory.EnumerateFileSystemEntries(installation, "*", options))
            {
                string relative = Path.GetRelativePath(installation, entry).Replace('\\', '/');
                if (relative.Split('/')[0].StartsWith("gamevault-", Same))
                    continue;
                int slash = relative.LastIndexOf('/');
                string parent = slash < 0 ? "" : relative[..slash], name = relative[(slash + 1)..];
                if (Directory.Exists(entry))
                    folders.TryAdd(relative, new(StringComparer.OrdinalIgnoreCase));
                if (!folders.TryGetValue(parent, out var names))
                    folders[parent] = names = new(StringComparer.OrdinalIgnoreCase);
                names.Add(name);
                if (!holding.TryGetValue(name, out var parents))
                    holding[name] = parents = new();
                parents.Add(parent);
            }

            // The folders all the mod's files are in, from its top down ("" then "Wrapper" then "Wrapper/Mod")
            var froms = new List<string> { "" };
            while (true)
            {
                string from = froms[^1];
                var firsts = files.Select(file => Under(file, from)!.Split('/')).ToList();
                if (firsts.Any(parts => parts.Length == 1) || firsts.Select(parts => parts[0]).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
                    break;
                froms.Add(Join(from, firsts[0][0]));
            }

            // Each of the mod's files lands where the game has its first folders: the more of them, the surer
            var scores = new Dictionary<(string From, string To), int>();
            foreach (string from in froms)
                foreach (string file in files)
                {
                    string[] parts = Under(file, from)!.Split('/');
                    // A loose "config.ini" is in many folders of a game: it says nothing of where the mod goes
                    if ((parts.Length == 1 && Path.GetExtension(parts[0]).ToLowerInvariant() is ".ini" or ".txt" or ".json" or ".cfg" or ".xml" or ".log" or ".png" or ".jpg")
                        || !holding.TryGetValue(parts[0], out var places))
                        continue;
                    foreach (string to in places)
                    {
                        int depth = 1;
                        string at = Join(to, parts[0]);
                        while (depth < parts.Length && folders.TryGetValue(at, out var names) && names.Contains(parts[depth]))
                            at = Join(at, parts[depth++]);
                        scores[(from, to)] = scores.GetValueOrDefault((from, to)) + depth;
                    }
                }
            if (scores.Count > 0)
            {
                var best = scores.OrderByDescending(score => score.Value).ToList();
                if (best.Count > 1 && best[0].Value == best[1].Value)
                    return null;
                return best[0].Key;
            }

            string inner = froms[^1];
            var rests = files.Select(file => Under(file, inner)!).ToList();
            // Unreal's packs: in the "~mods" folder beside the game's own packs (not the engine's)
            if (rests.All(rest => Path.GetExtension(rest).ToLowerInvariant() is ".pak" or ".utoc" or ".ucas" or ".sig"))
            {
                string? paks = folders.Keys.Where(folder => folder.EndsWith("Content/Paks", Same) && !folder.StartsWith("Engine/", Same)
                        && folders[folder].Any(name => name.EndsWith(".pak", Same)))
                    .OrderBy(folder => folder.Count(c => c == '/')).FirstOrDefault();
                if (paks != null)
                    return (inner, Join(paks, "~mods"));
            }
            // The game's "Mods" folder, for a mod in a folder of its own: kept ("Mods/<the mod>/manifest.json")
            string? mods = inner.Length == 0 ? null : folders.Keys.Where(folder => Path.GetFileName(folder).Equals("Mods", Same) && folder.Count(c => c == '/') <= 2)
                .OrderBy(folder => folder.Count(c => c == '/')).FirstOrDefault();
            // A loader or a plugin: beside the game's program, in BepInEx's plugins when the game has it
            string? program = programFolder == null ? null : Path.GetRelativePath(installation, programFolder).Replace('\\', '/');
            if (program == ".")
                program = "";
            if (program != null && !program.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(program) && folders.ContainsKey(program)
                && rests.All(rest => !rest.Contains('/')) && rests.Any(rest => Path.GetExtension(rest).ToLowerInvariant() is ".dll" or ".asi"))
            {
                string? plugins = folders.Keys.FirstOrDefault(folder => folder.Equals(Join(program, "BepInEx/plugins"), Same));
                bool forBepInEx = plugins != null && rests.All(rest => rest.EndsWith(".dll", Same))
                    && !rests.Any(rest => Path.GetFileName(rest).ToLowerInvariant() is "winhttp.dll" or "version.dll" or "dinput8.dll" or "d3d9.dll" or "d3d11.dll" or "dxgi.dll");
                if (forBepInEx)
                    return (inner, plugins!);
                if (mods == null)
                    return (inner, program);
            }
            return mods == null ? null : ("", mods);
        }

        private static readonly string[] BepInExFolders = { "plugins", "patchers", "core", "monomod" };

        /// <summary>
        /// Where a Thunderstore package goes, as r2modman puts it: BepInEx's own pack (the folder that holds its loader
        /// and "BepInEx/core") beside the game's program; a mod's "plugins", "patchers", "core" and "monomod" folders in
        /// BepInEx's, each in a folder of its own, its "config" in BepInEx's; the rest in "BepInEx/plugins/&lt;the mod&gt;".
        /// </summary>
        /// <param name="key">The package's "Namespace-Name".</param>
        /// <param name="gameRoot">The folder of the game's program, relative to the installation ("" for its top).</param>
        public static List<(string From, string To)> PlaceBepInEx(string opened, string key, string gameRoot)
        {
            var files = FilesOf(opened);
            string? pack = files.Where(file => Path.GetFileName(file).Equals("winhttp.dll", Same))
                .Select(file => file.Contains('/') ? file[..file.LastIndexOf('/')] : "")
                .FirstOrDefault(folder => files.Any(file => Under(file, Join(folder, "BepInEx/core")) != null));
            if (pack != null)
                return new() { (pack, gameRoot) };
            string bepInEx = Join(gameRoot, "BepInEx");
            string top = files.All(file => Under(file, "BepInEx") != null) ? "BepInEx" : "";
            var places = BepInExFolders.Select(folder => (Join(top, folder), Join(bepInEx, $"{folder}/{key}"))).ToList();
            places.Add((Join(top, "config"), Join(bepInEx, "config")));
            places.Add(("", Join(bepInEx, $"plugins/{key}")));
            return places;
        }

        /// <summary>
        /// Puts the mod's files in the game's folder; the game's files it replaces are kept, a file of another mod is
        /// handed over with its original. The same mod installed before is taken away first.
        /// </summary>
        public static PcMod Install(string installation, string opened, (string From, string To) place, int modId, int fileId, string name) =>
            Install(installation, opened, new[] { place }, new PcMod { ModId = modId, FileId = fileId, Name = name });

        /// <summary>
        /// Puts the mod's files in the game's folder, each by the place of the longest folder it is in (a file in none is
        /// left out); the game's files it replaces are kept, a file of another mod is handed over with its original. The
        /// same mod installed before is taken away first.
        /// </summary>
        public static PcMod Install(string installation, string opened, IReadOnlyList<(string From, string To)> places, PcMod mod)
        {
            if (!SafeId().IsMatch(mod.Id))
                throw new InvalidDataException($"Not a mod's name: '{mod.Id}'");
            if (Installed(installation).Any(other => other.Id == mod.Id))
                Remove(installation, mod.Id);
            string root = Path.GetFullPath(installation);
            var ordered = places.OrderByDescending(place => place.From.Length).ToList();
            var plan = new List<(string Source, string Target, string Relative)>();
            foreach (string file in FilesOf(opened))
            {
                var place = ordered.FirstOrDefault(place => Under(file, place.From) != null);
                if (place.To == null || Under(file, place.From) is not string rest)
                    continue;
                string to = place.To;
                string target = Path.GetFullPath(CrackFolder.AsOnDisk(installation, Path.Combine(installation, Join(to, rest))));
                string relative = Path.GetRelativePath(root, target).Replace('\\', '/');
                // Nothing outside the game's folder, nor in SanctuaryVault's own folders
                if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) || relative.Split('/')[0].StartsWith("gamevault-", Same))
                    throw new InvalidDataException($"The mod's file '{file}' would go outside the game");
                plan.Add((Path.Combine(opened, file), target, relative));
            }

            var mods = Installed(installation);
            mod.At = DateTime.UtcNow;
            mod.Files = new();
            mod.Folders = new();
            string originals = Originals(installation, mod.Id);
            foreach (var (_, target, relative) in plan)
            {
                for (string? folder = Path.GetDirectoryName(target); folder != null && folder.Length > root.Length && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
                {
                    string made = Path.GetRelativePath(root, folder).Replace('\\', '/');
                    if (!mod.Folders.Contains(made))
                        mod.Folders.Add(made);
                }
                bool replaced = false;
                if (File.Exists(target))
                {
                    PcMod? owner = mods.FirstOrDefault(other => other.Files.Any(f => f.Path.Equals(relative, Same)));
                    if (owner != null)
                    {
                        // The other mod's file: its original (the game's), when it had one, is now this one's
                        PcModFile owned = owner.Files.First(f => f.Path.Equals(relative, Same));
                        owner.Files.Remove(owned);
                        string theirs = Path.Combine(Originals(installation, owner.Id), relative);
                        if (owned.Replaced && File.Exists(theirs))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(originals, relative))!);
                            File.Move(theirs, Path.Combine(originals, relative), true);
                            replaced = true;
                        }
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(originals, relative))!);
                        File.Copy(target, Path.Combine(originals, relative), true);
                        replaced = true;
                    }
                }
                mod.Files.Add(new PcModFile(relative, -1, default, replaced));
            }
            // Written first: a copy failing half way leaves a ledger that knows every file it may have put
            mods.Add(mod);
            Write(installation, mods);
            for (int i = 0; i < plan.Count; i++)
            {
                var (source, target, _) = plan[i];
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                    File.SetAttributes(target, FileAttributes.Normal);
                File.Copy(source, target, true);
                var info = new FileInfo(target);
                mod.Files[i] = mod.Files[i] with { Size = info.Length, WrittenAt = info.LastWriteTimeUtc };
            }
            Write(installation, mods);
            return mod;
        }

        /// <summary>
        /// Takes the mod away: its files that are still its own (not replaced by an update since) are deleted and the
        /// game's files it replaced put back; the folders it made, once empty, go too.
        /// </summary>
        public static void Remove(string installation, int modId) => Remove(installation, modId.ToString());

        /// <inheritdoc cref="Remove(string, int)"/>
        public static void Remove(string installation, string id)
        {
            var mods = Installed(installation);
            PcMod? mod = mods.FirstOrDefault(m => m.Id == id);
            if (mod == null || !SafeId().IsMatch(id))
                return;
            string originals = Originals(installation, id);
            foreach (PcModFile file in mod.Files)
            {
                string target = Path.Combine(installation, file.Path), original = Path.Combine(originals, file.Path);
                var info = new FileInfo(target);
                bool ours = !info.Exists || file.Size < 0 || (info.Length == file.Size && info.LastWriteTimeUtc == file.WrittenAt);
                if (!ours)
                    continue;
                if (info.Exists)
                {
                    File.SetAttributes(target, FileAttributes.Normal);
                    File.Delete(target);
                }
                if (file.Replaced && File.Exists(original))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(original, target, true);
                }
            }
            foreach (string folder in mod.Folders.OrderByDescending(folder => folder.Length))
            {
                string path = Path.Combine(installation, folder);
                if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                    Directory.Delete(path);
            }
            if (Directory.Exists(originals))
                Directory.Delete(originals, true);
            mods.Remove(mod);
            Write(installation, mods);
        }
    }
}
