using System.Text.Json;

namespace GameVault.Core.Library
{
    /// <summary>One file of a crack: <see cref="Source"/> in the crack folder, <see cref="Target"/> in the installation ("/" separators).</summary>
    public record CrackFile(string Source, string Target, bool Replaces);

    /// <summary>The crack of an installation: kept in its "gamevault-crack" folder with the files it replaced.</summary>
    public class CrackLedger
    {
        public string Name { get; set; } = "";
        public DateTime At { get; set; }
        /// <summary>Its files are in place; false once the original files were put back (then not applied again by updates).</summary>
        public bool Applied { get; set; }
        /// <summary>Empty while nobody knows where it goes (no file of the game matched): the player picks the folder.</summary>
        public List<CrackFile> Files { get; set; } = new();
    }

    /// <summary>
    /// Crack folders of releases ("Crack", "RUNE", "CODEX"...): their files go over the installed game's, where the
    /// game has files of the same name. The crack and the replaced files are kept in the installation, so it is
    /// applied again after an update or an antivirus, and the original files can be put back.
    /// </summary>
    public static class CrackFolder
    {
        public const string FolderName = "gamevault-crack";
        private static readonly StringComparison Same = StringComparison.OrdinalIgnoreCase;
        private static readonly string[] Names =
        {
            "crack", "crackfix", "crack fix", "crack-fix", "rune", "codex", "skidrow", "tenoke", "empress", "plaza", "flt",
            "doge", "0xdeadc0de", "cpy", "hoodlum", "reloaded", "razor1911", "darksiders", "tinyiso", "goldberg",
        };
        // Release notes and links: not for the game's folder
        private static readonly string[] Skipped = { ".nfo", ".txt", ".url", ".diz", ".sfv", ".md5", ".lnk" };

        private static string Kept(string installation) => Path.Combine(installation, FolderName, "files");
        private static string Originals(string installation) => Path.Combine(installation, FolderName, "originals");
        private static string LedgerFile(string installation) => Path.Combine(installation, FolderName, "crack.json");

        /// <summary>A name of the list, or "Crack" followed by something else than a letter ("Crack by X"; not "Crackdown").</summary>
        public static bool IsCrackName(string name) =>
            Names.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase) || System.Text.RegularExpressions.Regex.IsMatch(name, "^crack([^a-z]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// The crack folder of an extracted archive or a disc, relative to <paramref name="root"/>: at its top or one
        /// folder down ("Game/Crack"), holding a program or a library. Null when there is none. A folder holding
        /// most of the release is the game itself ("Darksiders/", "Rune/"), not its crack.
        /// </summary>
        public static string? Find(string root)
        {
            if (!Directory.Exists(root))
                return null;
            var options = new EnumerationOptions { IgnoreInaccessible = true };
            var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            IEnumerable<string> top = Directory.EnumerateDirectories(root, "*", options).ToList();
            long? release = null;
            foreach (string folder in top.Concat(top.SelectMany(dir => Directory.EnumerateDirectories(dir, "*", options))))
            {
                if (!IsCrackName(Path.GetFileName(folder)))
                    continue;
                var files = new DirectoryInfo(folder).EnumerateFiles("*", all).ToList();
                if (!files.Any(file => file.Extension.Equals(".exe", Same) || file.Extension.Equals(".dll", Same)))
                    continue;
                release ??= new DirectoryInfo(root).EnumerateFiles("*", all).Sum(file => file.Length);
                if (files.Sum(file => file.Length) * 2 > release)
                    continue;
                return Path.GetRelativePath(root, folder).Replace('\\', '/');
            }
            return null;
        }

        /// <summary>The files of a crack folder, relative ("/" separators), release notes left out.</summary>
        public static List<string> FilesOf(string crack) =>
            Directory.EnumerateFiles(crack, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(file => !Skipped.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                .Select(file => Path.GetRelativePath(crack, file).Replace('\\', '/'))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();

        /// <summary>
        /// Copies the crack into the installation, an older crack taken off first. The ledger names it and has no
        /// files yet: <see cref="Reapply"/> (or <see cref="Plan"/> then <see cref="Apply"/>) places it.
        /// </summary>
        public static void Keep(string crack, string installation)
        {
            // The older crack off where its files are still in place (an update replaced the others)
            CrackLedger? before = Read(installation);
            if (before != null)
                TakeOff(installation, before);
            string kept = Kept(installation);
            if (Directory.Exists(kept))
                Directory.Delete(kept, true);
            foreach (string file in FilesOf(crack))
            {
                string to = Path.Combine(kept, file);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(Path.Combine(crack, file), to, true);
            }
            Write(installation, new CrackLedger { Name = Path.GetFileName(crack.TrimEnd('/', '\\')), At = DateTime.UtcNow, Applied = before?.Applied ?? false });
        }

        /// <summary>
        /// For an update by pieces of a portable game (its files in "Files/"): the release's entries the installation
        /// keeps apart, by their path in the release. The originals the crack replaced are the game's files; the
        /// crack's own files and its release notes are not, and need no download while the kept copy is the same.
        /// </summary>
        public static Dictionary<string, (string? File, bool Listed)> KeptApart(string installation, IEnumerable<string> entries)
        {
            var apart = new Dictionary<string, (string? File, bool Listed)>(StringComparer.Ordinal);
            if (Read(installation) is not CrackLedger ledger)
                return apart;
            const string files = "Files/";
            foreach (CrackFile file in ledger.Files.Where(file => file.Replaces && file.Target.StartsWith(files, StringComparison.Ordinal)))
                if (ledger.Applied)
                    apart[file.Target[files.Length..]] = (Path.Combine(Originals(installation), file.Target), true);
            string kept = Kept(installation);
            if (!Directory.Exists(kept))
                return apart;
            var sources = new HashSet<string>(FilesOf(kept), StringComparer.Ordinal);
            foreach (string entry in entries)
            {
                // Under a folder of the crack's name, at the top or one folder down as Find looks
                string[] parts = entry.Split('/');
                int at = Array.FindIndex(parts, 0, Math.Min(2, parts.Length - 1), part => part.Equals(ledger.Name, Same));
                if (at < 0)
                    continue;
                string source = string.Join('/', parts[(at + 1)..]);
                if (sources.Contains(source))
                    apart[entry] = (Path.Combine(kept, source), false);
                else if (Skipped.Contains(Path.GetExtension(entry), StringComparer.OrdinalIgnoreCase))
                    apart[entry] = (null, false);
            }
            return apart;
        }

        public static CrackLedger? Read(string installation)
        {
            try { return File.Exists(LedgerFile(installation)) ? JsonSerializer.Deserialize<CrackLedger>(File.ReadAllText(LedgerFile(installation))) : null; }
            catch (JsonException) { return null; }
        }

        private static void Write(string installation, CrackLedger ledger)
        {
            Directory.CreateDirectory(Path.Combine(installation, FolderName));
            string temp = LedgerFile(installation) + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(ledger));
            File.Move(temp, LedgerFile(installation), true);
        }

        /// <summary>
        /// Where each file of the kept crack goes. Its program (else any of its files) is found in the game by its
        /// name, with as many of its parent folders as match: the crack's other files follow it. Null when no file
        /// matches or when two places match as well: nothing is copied at random, the player picks the folder.
        /// </summary>
        /// <param name="chosen">The folder of the game the player picked for the crack's files.</param>
        public static List<CrackFile>? Plan(string installation, string? chosen = null)
        {
            string kept = Kept(installation);
            if (!Directory.Exists(kept))
                return null;
            List<string> files = FilesOf(kept);
            if (files.Count == 0)
                return null;
            CrackFile Place(string source, string target)
            {
                target = AsOnDisk(installation, target);
                string relative = Path.GetRelativePath(installation, target).Replace('\\', '/');
                return new CrackFile(source, relative, File.Exists(target));
            }

            if (chosen != null)
            {
                // Only inside the installation ("Game 2" next to "Game" is another game)
                string inside = Path.GetRelativePath(installation, chosen);
                if (inside == ".." || inside.StartsWith(".." + Path.DirectorySeparatorChar) || Path.IsPathRooted(inside))
                    return null;
                // A crack wrapped in the game's folder name ("DawnOfWar4/..."), the game's folder picked
                string[] wrapper = files.Select(file => file.Split('/')).Where(parts => parts.Length > 1).Select(parts => parts[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                string strip = wrapper.Length == 1 && files.All(file => file.Contains('/')) && !Directory.Exists(Path.Combine(chosen, wrapper[0])) ? wrapper[0] + "/" : "";
                return files.Select(file => Place(file, Path.Combine(chosen, file[strip.Length..]))).ToList();
            }

            // The game's files by name, the kept crack left out
            var byName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(installation, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                string relative = Path.GetRelativePath(installation, file).Replace('\\', '/');
                if (relative.StartsWith(FolderName + "/", Same))
                    continue;
                string name = Path.GetFileName(file);
                if (!byName.TryGetValue(name, out var list))
                    byName[name] = list = new();
                list.Add(relative);
            }

            // Each match of a file says: the crack's folder P goes to the game's folder B
            var matches = new List<(bool Program, int Depth, string From, string To)>();
            foreach (string file in files)
            {
                if (!byName.TryGetValue(Path.GetFileName(file), out var found))
                    continue;
                string[] parts = file.Split('/');
                foreach (string game in found)
                {
                    string[] there = game.Split('/');
                    int depth = 0;
                    while (depth < parts.Length && depth < there.Length && parts[^(depth + 1)].Equals(there[^(depth + 1)], Same))
                        depth++;
                    matches.Add((Path.GetExtension(file).Equals(".exe", Same), depth,
                        string.Join('/', parts[..^depth]), string.Join('/', there[..^depth])));
                }
            }
            if (matches.Count == 0)
                return null;
            bool program = matches.Any(match => match.Program);
            int deepest = matches.Where(match => match.Program == program).Max(match => match.Depth);
            var places = matches.Where(match => match.Program == program && match.Depth == deepest)
                .Select(match => (match.From, match.To)).Distinct().ToList();
            if (places.Count > 1)
            {
                // The place where most of the crack's files land on files of the game
                var scored = places.Select(place => (place, score: files.Count(file => Under(file, place.From) is string rest && File.Exists(Path.Combine(installation, place.To, rest)))))
                    .OrderByDescending(item => item.score).ToList();
                if (scored[0].score == scored[1].score)
                    return null;
                places = new() { scored[0].place };
            }
            var (from, to) = places[0];
            if (files.Any(file => Under(file, from) == null))
                return null;
            return files.Select(file => Place(file, Path.Combine(installation, to, Under(file, from)!))).ToList();
        }

        /// <summary>
        /// The path with the case of the folders and file already on disk: a crack's "plugins/Steam_api64.dll" lands on
        /// the game's "Plugins/steam_api64.dll" on Linux too, not next to it.
        /// </summary>
        internal static string AsOnDisk(string installation, string target)
        {
            string path = installation;
            foreach (string part in Path.GetRelativePath(installation, target).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                string next = Path.Combine(path, part);
                if (!Path.Exists(next) && Directory.Exists(path))
                    next = Directory.EnumerateFileSystemEntries(path).FirstOrDefault(entry => Path.GetFileName(entry).Equals(part, Same)) ?? next;
                path = next;
            }
            return path;
        }

        private static string? Under(string file, string folder) =>
            folder.Length == 0 ? file : file.StartsWith(folder + "/", Same) ? file[(folder.Length + 1)..] : null;

        /// <summary>
        /// Puts the kept crack's files in place; each game file it replaces is kept first (unless it already is the
        /// crack's: applied again). Returns the ledger.
        /// </summary>
        public static CrackLedger Apply(string installation, List<CrackFile> plan)
        {
            string kept = Kept(installation), originals = Originals(installation);
            // Written first: a copy failing half way leaves a ledger that knows every file it may have replaced
            var ledger = Read(installation) ?? new CrackLedger { Name = "Crack" };
            ledger.Files = plan;
            ledger.Applied = true;
            ledger.At = DateTime.UtcNow;
            Write(installation, ledger);
            foreach (CrackFile file in plan)
            {
                string source = Path.Combine(kept, file.Source), target = Path.Combine(installation, file.Target);
                if (!File.Exists(source))
                    throw new FileNotFoundException($"The crack's file '{file.Source}' is gone", source);
                if (File.Exists(target))
                {
                    if (SameContent(source, target))
                        continue;
                    if (file.Replaces)
                    {
                        string original = Path.Combine(originals, file.Target);
                        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                        File.Copy(target, original, true);
                    }
                    File.SetAttributes(target, FileAttributes.Normal);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target, true);
            }
            return ledger;
        }

        /// <summary>
        /// Applies the crack again (after an update put the original files back, or an antivirus took some):
        /// where it went before, else where <see cref="Plan"/> finds. False when nothing says where it goes.
        /// Nothing is done for a crack whose original files were put back.
        /// </summary>
        public static bool Reapply(string installation, bool evenIfRemoved = false)
        {
            CrackLedger? ledger = Read(installation);
            if (ledger == null || (!ledger.Applied && !evenIfRemoved))
                return ledger != null;
            // Where it went (a kept file an antivirus took fails), else where it goes: a crack kept since
            List<CrackFile>? plan = ledger.Files.Count > 0 ? ledger.Files : Plan(installation);
            if (plan == null)
                return false;
            Apply(installation, plan);
            return true;
        }

        /// <summary>Puts the game's original files back and takes the crack's added files away; the crack stays kept.</summary>
        public static void Restore(string installation)
        {
            CrackLedger? ledger = Read(installation);
            if (ledger == null)
                return;
            TakeOff(installation, ledger);
            ledger.Applied = false;
            Write(installation, ledger);
        }

        /// <summary>
        /// The game's original files back and the crack's added files away, only where the crack's file is still in
        /// place: a file an update or a new installation replaced since stays, its old original is dropped. Each
        /// original goes once it is back: a failure half way keeps the others.
        /// </summary>
        private static void TakeOff(string installation, CrackLedger ledger)
        {
            foreach (CrackFile file in ledger.Files)
            {
                string target = Path.Combine(installation, file.Target), original = Path.Combine(Originals(installation), file.Target);
                string copy = Path.Combine(Kept(installation), file.Source);
                bool there = File.Exists(target);
                // The kept copy gone (an antivirus): the file in place is taken for the crack's
                if (there && File.Exists(copy) && !SameContent(copy, target))
                {
                    if (File.Exists(original))
                        File.Delete(original);
                    continue;
                }
                if (File.Exists(original))
                {
                    if (there)
                        File.SetAttributes(target, FileAttributes.Normal);
                    File.Copy(original, target, true);
                    File.Delete(original);
                }
                else if (!file.Replaces && there)
                    File.Delete(target);
            }
            string originals = Originals(installation);
            if (Directory.Exists(originals) && !Directory.EnumerateFiles(originals, "*", SearchOption.AllDirectories).Any())
                Directory.Delete(originals, true);
        }

        /// <summary>The applied crack's files that are gone, relative to the installation: in the game, or kept.</summary>
        /// <summary>
        /// A file of the crack in place was changed on purpose (the player's Steam account written in its settings): the
        /// kept copy follows, so the file is still taken for the crack's when the original files are put back.
        /// </summary>
        public static void Follow(string installation, string target)
        {
            if (Read(installation) is not { Applied: true } ledger)
                return;
            string relative = target.Replace('\\', '/');
            if (ledger.Files.FirstOrDefault(file => file.Target.Equals(relative, StringComparison.OrdinalIgnoreCase)) is not CrackFile crack)
                return;
            string placed = Path.Combine(installation, relative), copy = Path.Combine(Kept(installation), crack.Source);
            if (!File.Exists(placed) || !File.Exists(copy))
                return;
            File.SetAttributes(copy, FileAttributes.Normal);
            File.Copy(placed, copy, true);
        }

        public static List<string> Missing(string installation)
        {
            CrackLedger? ledger = Read(installation);
            if (ledger is not { Applied: true })
                return new();
            return ledger.Files.Where(file => !File.Exists(Path.Combine(installation, file.Target))).Select(file => file.Target)
                .Concat(ledger.Files.Where(file => !File.Exists(Path.Combine(Kept(installation), file.Source))).Select(file => $"{FolderName}/files/{file.Source}"))
                .ToList();
        }

        private static bool SameContent(string a, string b)
        {
            var (first, second) = (new FileInfo(a), new FileInfo(b));
            if (first.Length != second.Length)
                return false;
            using FileStream x = first.OpenRead(), y = second.OpenRead();
            byte[] one = new byte[81920], two = new byte[81920];
            int read;
            while ((read = x.Read(one, 0, one.Length)) > 0)
            {
                y.ReadExactly(two, 0, read);
                if (!one.AsSpan(0, read).SequenceEqual(two.AsSpan(0, read)))
                    return false;
            }
            return true;
        }
    }
}
