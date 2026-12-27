namespace GameVault.Core.Library
{
    /// <summary>What was installed: the server file of the game at installation time.</summary>
    public record InstalledVersion(string? Version, string? FilePath, string? Size);

    public static class GameUpdates
    {
        /// <summary>
        /// The server offers another build than the installed one: a new version (another file, GameVault 17 keeps
        /// all versions of a game and serves the newest) or the same file replaced (another size).
        /// Installations from before the file was recorded only compare the version text.
        /// </summary>
        public static bool IsUpdateAvailable(InstalledVersion installed, string? serverVersion, string? serverFilePath, string? serverSize)
        {
            if (!string.IsNullOrEmpty(installed.FilePath) && !string.IsNullOrEmpty(serverFilePath))
            {
                if (!SamePath(installed.FilePath, serverFilePath))
                    return true;
                return !string.IsNullOrEmpty(installed.Size) && !string.IsNullOrEmpty(serverSize) && installed.Size != serverSize;
            }
            return !string.IsNullOrWhiteSpace(installed.Version) && !string.IsNullOrWhiteSpace(serverVersion)
                && !string.Equals(installed.Version.Trim(), serverVersion.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static bool SamePath(string a, string b) => a.Replace('\\', '/') == b.Replace('\\', '/');
    }

    public static class UpdatedExecutable
    {
        /// <summary>
        /// The executable to start after an update put <paramref name="newFiles"/> in <paramref name="filesDirectory"/>.
        /// The one of before may still exist and be the old version: an installer put it beside "Files", or the new
        /// version comes in another folder. Null: <paramref name="current"/> stays.
        /// </summary>
        /// <param name="oldVersionFiles">Null when the list of the old version's files is not known (nothing old was deleted).</param>
        /// <param name="mostLikely">The game's executable among the new files, as "/" separated relative path, when none has the name of before.</param>
        public static string? Choose(string filesDirectory, string? current, IReadOnlyCollection<string>? oldVersionFiles, IReadOnlyCollection<string> newFiles, Func<string?> mostLikely)
        {
            if (string.IsNullOrEmpty(current) || !File.Exists(current))
                return null;
            string relative = Path.GetRelativePath(filesDirectory, current).Replace('\\', '/');
            bool inside = !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith("../", StringComparison.Ordinal);
            // Still there after the old files were deleted: the new version's, or one the player chose
            if (inside && (oldVersionFiles != null || newFiles.Contains(relative, StringComparer.OrdinalIgnoreCase)))
                return null;
            string? found = newFiles.Where(file => string.Equals(file[(file.LastIndexOf('/') + 1)..], Path.GetFileName(current), StringComparison.OrdinalIgnoreCase))
                .MinBy(file => file.Count(c => c == '/'));
            if (found == null && !inside)
                found = mostLikely();
            return found == null ? null : Path.GetFullPath(Path.Combine(filesDirectory, found));
        }
    }

    /// <summary>
    /// The files a portable game installed ("gamevault-files" next to its settings). An update replaces them with
    /// the new version, deletes the ones the new version no longer has and leaves every other file alone:
    /// saves and settings the game wrote into its folder survive.
    /// </summary>
    public static class InstallManifest
    {
        public const string FileName = "gamevault-files";

        public static string PathIn(string installationDirectory) => Path.Combine(installationDirectory, FileName);

        /// <summary>Paths relative to <paramref name="filesDirectory"/>, with "/" separators.</summary>
        public static List<string> List(string filesDirectory) =>
            Directory.EnumerateFiles(filesDirectory, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
                .Select(file => Path.GetRelativePath(filesDirectory, file).Replace('\\', '/'))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();

        public static void Write(string installationDirectory, IEnumerable<string> files)
        {
            string temp = PathIn(installationDirectory) + ".tmp";
            File.WriteAllLines(temp, files);
            File.Move(temp, PathIn(installationDirectory), true);
        }

        /// <summary>The files of the installed version, or null for installations made before manifests existed.</summary>
        public static List<string>? Read(string installationDirectory)
        {
            string file = PathIn(installationDirectory);
            return File.Exists(file) ? File.ReadAllLines(file).Where(line => line.Length > 0).ToList() : null;
        }

        /// <summary>
        /// Moves the extracted new version (<paramref name="newFiles"/>) over the installed one (<paramref name="installedFiles"/>).
        /// Files of the old version that are not in the new one are deleted (only when the old file list is known).
        /// Returns the file list of the new version.
        /// </summary>
        /// <param name="allNewVersionFiles">Every file of the new version when <paramref name="newFiles"/> only has
        /// the ones that changed (an update by pieces); the others are already installed and stay.</param>
        /// <param name="take">A repair: only the files it says are put in place, the others installed stay as they are (the player's options, saves).</param>
        public static List<string> ApplyUpdate(string newFiles, string installedFiles, IReadOnlyCollection<string>? oldVersionFiles, IReadOnlyCollection<string>? allNewVersionFiles = null, Func<string, bool>? take = null) =>
            ApplyUpdate(newFiles, installedFiles, oldVersionFiles, allNewVersionFiles,
                // Windows and macOS see "Data/Game.pak" and "data/game.pak" as one file: renamed in case only, it is kept
                OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal, take);

        internal static List<string> ApplyUpdate(string newFiles, string installedFiles, IReadOnlyCollection<string>? oldVersionFiles, IReadOnlyCollection<string>? allNewVersionFiles, StringComparer sameFile, Func<string, bool>? take = null)
        {
            List<string> arrived = List(newFiles);
            List<string> newVersionFiles = allNewVersionFiles?.OrderBy(path => path, StringComparer.Ordinal).ToList() ?? arrived;
            var keep = new HashSet<string>(newVersionFiles, sameFile);
            Directory.CreateDirectory(installedFiles);
            // Obsolete files go first: a new file where an old folder was (or the reverse) would stop the moves half way
            if (oldVersionFiles != null)
                DeleteObsolete(installedFiles, oldVersionFiles.Where(file => !keep.Contains(file)));
            foreach (string relative in arrived)
            {
                string target = Path.Combine(installedFiles, relative);
                if (take != null && !take(relative) && File.Exists(target))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(Path.Combine(newFiles, relative), target, true);
            }
            return newVersionFiles;
        }

        private static void DeleteObsolete(string installedFiles, IEnumerable<string> obsoleteFiles)
        {
            foreach (string relative in obsoleteFiles)
            {
                string obsolete = Path.GetFullPath(Path.Combine(installedFiles, relative));
                // Only inside the installation, whatever the list says
                if (!obsolete.StartsWith(Path.GetFullPath(installedFiles) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    continue;
                try
                {
                    if (File.Exists(obsolete))
                        File.Delete(obsolete);
                    RemoveEmptyParents(Path.GetDirectoryName(obsolete)!, installedFiles);
                }
                catch (Exception ex) { Log.Ignored(ex); }
            }
        }

        private static void RemoveEmptyParents(string directory, string root)
        {
            string stop = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            while (Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) != stop && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
                directory = Path.GetDirectoryName(directory)!;
            }
        }
    }
}
