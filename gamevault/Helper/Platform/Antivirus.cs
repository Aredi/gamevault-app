using GameVault.Core;
using GameVault.Core.Library;
using gamevault.Localization;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace gamevault.Helper.Platform
{
    /// <summary>A game's files that an antivirus took away, and how they came back.</summary>
    public sealed record AntivirusRemoval(string Game, int Files, int Restored, DateTime At)
    {
        public string Text => (Restored, Files - Restored) switch
        {
            (0, var fetched) => Loc.F("{0}: {1}, downloaded again", Game, Antivirus.Count(fetched)),
            (var restored, 0) => Loc.F("{0}: {1}, taken back from the quarantine", Game, Antivirus.Count(restored)),
            var (restored, fetched) => Loc.F("{0}: {1} taken back from the quarantine, {2} downloaded again", Game, Antivirus.Count(restored), Antivirus.Count(fetched)),
        } + " · " + Converter.RelativeDate.Format(At);
    }

    /// <summary>
    /// Microsoft Defender takes away files of games it wrongly sees as threats (cracks, emulators): the game no longer
    /// starts. With the player's consent the folder is allowed in Defender and the files come back out of its
    /// quarantine; the ones still missing are fetched again, only them.
    /// </summary>
    internal static class Antivirus
    {
        /// <summary>The script with the administrator's rights; the tests answer in place of Windows.</summary>
        internal static Func<string, Task> RunAsAdministrator = ProcessHelper.RunAsAdministratorAsync;

        /// <summary>"1 file", "3 files".</summary>
        public static string Count(int files) => files == 1 ? Loc.T("1 file") : Loc.F("{0} files", files);

        /// <summary>The tests play a Windows PC.</summary>
        internal static bool? DefenderForTests;

        /// <summary>Defender can be asked (Windows): allowing a folder, taking files out of the quarantine.</summary>
        public static bool CanAskDefender => DefenderForTests ?? PlatformInfo.IsWindows;

        private sealed class Record
        {
            public List<string> Allowed { get; set; } = new();
            public List<AntivirusRemoval> History { get; set; } = new();
        }

        private static string RecordFile => Path.Combine(PlatformInfo.LocalDataDirectory, "antivirus.json");
        private static readonly object recordLock = new();

        private static Record Read()
        {
            try { return File.Exists(RecordFile) ? JsonSerializer.Deserialize<Record>(File.ReadAllText(RecordFile)) ?? new() : new(); }
            catch (Exception ex) { Log.Ignored(ex); return new(); }
        }

        private static void Change(Action<Record> change)
        {
            lock (recordLock)
            {
                Record record = Read();
                change(record);
                try
                {
                    Directory.CreateDirectory(PlatformInfo.LocalDataDirectory);
                    File.WriteAllText(RecordFile + ".part", JsonSerializer.Serialize(record));
                    File.Move(RecordFile + ".part", RecordFile, true);
                }
                catch (Exception ex) { Log.Ignored(ex); }
            }
        }

        /// <summary>The folders SanctuaryVault allowed in Defender (it can not read the others without the administrator's rights).</summary>
        public static IReadOnlyList<string> Allowed => Read().Allowed;
        /// <summary>The latest removals, newest first.</summary>
        public static IReadOnlyList<AntivirusRemoval> History => Read().History;

        public static bool IsAllowed(string folder) => Allowed.Any(allowed => SameOrInside(folder, allowed));

        private static bool SameOrInside(string folder, string allowed)
        {
            string a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(allowed));
            string f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            return f.Equals(a, StringComparison.OrdinalIgnoreCase) || f.StartsWith(a + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The "GameVault" folder of a game's library root: its downloads and its installations.</summary>
        public static string LibraryFolderOf(string installationDirectory) =>
            // <root>/GameVault/Installations/(id)Title
            Directory.GetParent(installationDirectory)?.Parent?.FullName ?? installationDirectory;

        /// <summary>The "GameVault" folders of every library root of the settings.</summary>
        public static List<string> LibraryFolders() =>
            (SettingsViewModel.Instance.RootDirectories ?? new()).Select(root => Path.Combine(root.Uri, "GameVault")).ToList();

        /// <summary>The emulators, RetroArch and the tools SanctuaryVault downloads.</summary>
        public static string EmulatorsFolder => PlatformInfo.LocalDataDirectory;

        /// <summary>
        /// One prompt of Windows: the folders allowed in Defender, then the files taken out of its quarantine.
        /// Refused: an InvalidOperationException.
        /// </summary>
        public static async Task AllowAndRestoreAsync(IEnumerable<string> folders, IEnumerable<string> files)
        {
            // Allowed again even when it was: the player or a policy may have taken the exclusion away since
            List<string> allowed = folders.ToList();
            await RunAsAdministrator(RemovedFiles.DefenderScript(allowed, files));
            List<string> added = allowed.Where(folder => !IsAllowed(folder)).ToList();
            if (added.Count > 0)
                Change(record => record.Allowed.AddRange(added));
            Log.Info($"Defender: {allowed.Count} folder(s) allowed, files asked back from the quarantine");
        }

        /// <summary>
        /// "Play anyway": the files the player removed on purpose (intro videos, a patcher's) are no longer the game's,
        /// so they are not asked for at every launch. An update lists them again.
        /// </summary>
        public static void Accept(string installationDirectory, IEnumerable<string> removed)
        {
            try
            {
                if (InstallManifest.Read(installationDirectory) is not List<string> manifest)
                    return;
                var gone = new HashSet<string>(removed, StringComparer.Ordinal);
                InstallManifest.Write(installationDirectory, manifest.Where(file => !gone.Contains(file)).ToList());
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        public static void Remember(AntivirusRemoval removal) => Change(record =>
        {
            record.History.Insert(0, removal);
            if (record.History.Count > 20)
                record.History.RemoveRange(20, record.History.Count - 20);
        });

        /// <summary>
        /// The installed game's files that are gone, read off the disk (a few thousand checks: off the window's thread):
        /// its own (relative to "Files" for a portable game) and its crack's.
        /// </summary>
        public static Task<List<string>> MissingAsync(string installationDirectory) => Task.Run(() =>
            RemovedFiles.OfInstallation(installationDirectory)
                .Concat(CrackFolder.Missing(installationDirectory).Select(path => path.StartsWith("Files/", StringComparison.Ordinal) ? path["Files/".Length..] : path))
                .Distinct().ToList());

        /// <summary>
        /// Gives an installed game its missing files back: out of Defender's quarantine when <paramref name="allow"/>
        /// (the library folder allowed first, else Defender takes them again), the crack's from the copy kept in the
        /// installation, then the ones still missing are fetched again by pieces (with the ones taken back, which are
        /// checked). Nothing is fetched by a game whose files all came back but whose archive can not be read by pieces.
        /// </summary>
        /// <returns>False when nothing was done (refused prompt, offline...): the reason is in the app bar.</returns>
        public static async Task<bool> RepairAsync(Game game, string installationDirectory, bool allow, bool play)
        {
            List<string> missing = await Task.Run(() => RemovedFiles.OfInstallation(installationDirectory));
            List<string> crack = await Task.Run(() => CrackFolder.Missing(installationDirectory));
            if (missing.Count == 0 && crack.Count == 0)
                return true;
            string files = Path.Combine(installationDirectory, "Files");
            int restored = 0;
            if (allow && CanAskDefender)
            {
                try
                {
                    MainWindowViewModel.Instance.AppBarText = Loc.T("Windows asks for your consent...");
                    await AllowAndRestoreAsync(new[] { LibraryFolderOf(installationDirectory) },
                        missing.Select(path => Path.Combine(files, path.Replace('/', Path.DirectorySeparatorChar)))
                            .Concat(crack.Select(path => Path.Combine(installationDirectory, path.Replace('/', Path.DirectorySeparatorChar)))));
                }
                catch (AdministratorRefusedException ex)
                {
                    MainWindowViewModel.Instance.AppBarText = ex.Message;
                    return false;
                }
                // Defender off or managed (another antivirus, a policy): the files are fetched again all the same
                catch (InvalidOperationException ex) { Log.Ignored(ex); }
            }
            // The crack's files again from its kept copy (the game's files it replaced need no fetching then)
            string? crackLeft = null;
            try { await Task.Run(() => CrackFolder.Reapply(installationDirectory)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Ignored(ex);
                crackLeft = Loc.F("The crack of '{0}' was taken away by your antivirus: allow the games' folder, or download the game again", game.Title);
            }
            int count = missing.Count + crack.Count;
            List<string> left = RemovedFiles.Missing(files, missing);
            restored = count - left.Count - (crackLeft == null ? 0 : crack.Count);
            Remember(new AntivirusRemoval(game.Title ?? "", count, restored, DateTime.UtcNow));
            if (left.Count == 0 && missing.Count == 0)
            {
                MainWindowViewModel.Instance.AppBarText = crackLeft ?? Loc.F("The files of '{0}' are back", game.Title);
                if (play && crackLeft == null)
                    await InstallUserControl.PlayGame(game.ID);
                return crackLeft == null;
            }

            bool byPieces = DownloadsUserControl.IsByPieces(game);
            if (left.Count == 0 && !byPieces)
            {
                MainWindowViewModel.Instance.AppBarText = crackLeft ?? Loc.F("The files of '{0}' are back", game.Title);
                if (play && crackLeft == null)
                    await InstallUserControl.PlayGame(game.ID);
                return crackLeft == null;
            }
            // A newer build on the server: an update, which reads every file; else only the missing ones
            bool newer = InstalledGameState.HasUpdate(game, installationDirectory);
            return await MainWindowViewModel.Instance.Downloads.UpdateGame(game, newer ? null : missing.ToHashSet(StringComparer.Ordinal), play);
        }
    }
}
