using gamevault.Localization;
using GameVault.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using gamevault.Helper;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.ViewModels;
using gamevault.Windows;
using System.Globalization;
using GameVault.Core.CloudSaves;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using gamevault.Helper.Platform;
using YamlDotNet.Serialization.NamingConventions;
using YamlDotNet.Serialization;

namespace gamevault.Helper.Integrations
{
    internal class SaveGameHelper
    {
        #region Singleton
        private static SaveGameHelper instance = null;
        private static readonly object padlock = new object();

        public static SaveGameHelper Instance
        {
            get
            {
                lock (padlock)
                {
                    if (instance == null)
                    {
                        instance = new SaveGameHelper();
                    }
                    return instance;
                }
            }
        }
        #endregion

        private class SaveGameEntry
        {
            [JsonPropertyName("score")]
            public double Score { get; set; }
        }
        private List<int> runningGameIds = new List<int>();
        private SevenZipHelper zipHelper;
        internal SaveGameHelper()
        {
            zipHelper = new SevenZipHelper();
        }
        private readonly System.Threading.SemaphoreSlim ludusaviConfig = new(1, 1);
        private static string ConfigFile => Path.Combine(LoginManager.Instance.GetUserProfile().CloudSaveConfigDir, "config.yaml");
        /// <summary>
        /// Runs Ludusavi with the configuration of one installation. All games share config.yaml (Ludusavi keeps its
        /// manifest next to it), so a game closing while another game's page opens must not swap it in between.
        /// </summary>
        private async Task<T> WithConfig<T>(string installationDir, Func<Task<T>> steps)
        {
            await ludusaviConfig.WaitAsync();
            try
            {
                PrepareConfigFile(installationDir, ConfigFile);
                return await steps();
            }
            finally
            {
                ludusaviConfig.Release();
            }
        }
        /// <param name="force">The user asked for the cloud save: no conflict check (a local copy is still kept).</param>
        internal async Task<string> RestoreBackup(int gameId, string installationDir, bool force = false)
        {
            if (!LoginManager.Instance.IsLoggedIn())
                return CloudSaveStatus.RestoreFailed;

            if (!SettingsViewModel.Instance.CloudSaves)
                return CloudSaveStatus.SettingDisabled;

            try
            {

                string installationId = GetGameInstallationId(installationDir);
                // Decided before the save is downloaded: the question may stay open for a while
                // In the player's RomM when it has the game; while it has no save of it yet, the server's (of before) are taken
                RommSave? romm = await RommPcSaves.RomAsync(gameId) is int rom ? await RommPcSaves.LatestAsync(rom) : null;
                ServerSave? serverSave = romm != null ? RommPcSaves.AsServerSave(romm, installationId) : await GetServerSave(gameId);
                string ludusaviTitle = "";
                DateTime? localChange = null;
                bool known = true;
                if (serverSave != null && !serverSave.InstallationId.Equals(installationId, StringComparison.OrdinalIgnoreCase))
                {
                    ludusaviTitle = await LudusaviTitleOf(gameId);
                    (known, localChange) = await LocalSaveState(ludusaviTitle, installationDir);
                    // Saves Ludusavi could not look at may be newer than the cloud one: they are not replaced without asking
                    if (!force && (!known || SaveSync.BeforePlaying(serverSave, installationId, ReadLastSync(installationDir), localChange) == SaveSyncAction.Conflict))
                    {
                        string choice = await AskConflict(gameId, serverSave, known ? localChange : null);
                        if (choice == CloudSaveStatus.Cancelled)
                            return CloudSaveStatus.Cancelled;
                        if (choice == CloudSaveStatus.KeptLocal)
                        {
                            string uploaded = await BackupSaveGame(gameId, force: true);
                            return uploaded == CloudSaveStatus.BackupSuccess ? CloudSaveStatus.KeptLocal : uploaded;
                        }
                    }
                }

                if (romm != null)
                {
                    // Asked by the player (force): even this PC's own save, which is what a broken local save needs
                    if (!force && serverSave!.InstallationId.Equals(installationId, StringComparison.OrdinalIgnoreCase))
                        return CloudSaveStatus.UpToDate;
                    if (ludusaviTitle == "")
                    {
                        ludusaviTitle = await LudusaviTitleOf(gameId);
                        localChange = await LocalSaveLastChange(ludusaviTitle, installationDir);
                    }
                    if (localChange != null || !known)
                        await KeepLocalCopy(gameId, ludusaviTitle, installationDir);
                    await RestoreArchiveAsync(archive => RommPcSaves.DownloadAsync(romm.Id, archive), installationDir, serverSave?.UploadedAt);
                    return CloudSaveStatus.RestoreSuccess;
                }
                using (HttpResponseMessage response = await WebHelper.GetAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/savefiles/user/{LoginManager.Instance.GetCurrentUser()!.ID}/game/{gameId}", null, HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    string serverFileName = response.Content.Headers.ContentDisposition?.FileName ?? "";
                    string fileName = ServerSave.FromFileName(serverFileName)?.InstallationId ?? serverFileName.Split('_')[1].Split('.')[0];
                    if (force || fileName != installationId)
                    {
                        if (ludusaviTitle == "")
                        {
                            ludusaviTitle = await LudusaviTitleOf(gameId);
                            localChange = await LocalSaveLastChange(ludusaviTitle, installationDir);
                        }
                        // Whatever happens, the save that is replaced can be taken back
                        // Not seen by Ludusavi: kept all the same, they may be there
                        if (localChange != null || !known)
                            await KeepLocalCopy(gameId, ludusaviTitle, installationDir);
                        await RestoreArchiveAsync(async archive =>
                        {
                            using Stream contentStream = await response.Content.ReadAsStreamAsync();
                            using var fileStream = new FileStream(archive, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true);
                            await contentStream.CopyToAsync(fileStream);
                        }, installationDir, serverSave?.UploadedAt);
                        return CloudSaveStatus.RestoreSuccess;
                    }
                    else
                    {
                        return CloudSaveStatus.UpToDate;
                    }
                }
            }
            catch (Exception ex)
            {
                string statusCode = WebExceptionHelper.GetServerStatusCode(ex);
                if (statusCode == "405")
                {
                    MainWindowViewModel.Instance.AppBarText = CloudSaveStatus.ServerSettingDisabled;
                }
                else if (statusCode != "404")
                {
                    MainWindowViewModel.Instance.AppBarText = CloudSaveStatus.RestoreFailed;
                }
            }

            return CloudSaveStatus.RestoreFailed;
        }
        #region Conflicts
        private static string SettingsFile(string installationDir) => Path.Combine(installationDir, "gamevault-exec");

        private static DateTime? ReadLastSync(string installationDir) =>
            DateTime.TryParse(Preferences.Get(AppConfigKey.LastCloudSync, SettingsFile(installationDir)), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime time) ? time.ToUniversalTime() : null;

        /// <param name="uploadedAt">The restored save's upload time, by the server's clock: "uploaded meanwhile" is told by it.</param>
        private static void WriteLastSync(string installationDir, DateTime? uploadedAt = null)
        {
            try
            {
                Preferences.Set(AppConfigKey.LastCloudSync, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), SettingsFile(installationDir));
                if (uploadedAt is DateTime seen)
                    Preferences.Set(AppConfigKey.LastCloudSeen, seen.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture), SettingsFile(installationDir));
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <summary>Compared with the server's upload times: the server's clock when known, else this PC's.</summary>
        private static DateTime? ReadLastSeen(string installationDir) =>
            DateTime.TryParse(Preferences.Get(AppConfigKey.LastCloudSeen, SettingsFile(installationDir)), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime time)
                ? new[] { time.ToUniversalTime(), ReadLastSync(installationDir) ?? DateTime.MinValue }.Max()
                : ReadLastSync(installationDir);

        /// <summary>Restores a cloud save archive (written by <paramref name="writeArchive"/>) with Ludusavi.</summary>
        private async Task RestoreArchiveAsync(Func<string, Task> writeArchive, string installationDir, DateTime? uploadedAt = null)
        {
            string tempFolder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
            Directory.CreateDirectory(tempFolder);
            try
            {
                string archive = Path.Combine(tempFolder, "backup.zip");
                await writeArchive(archive);
                await zipHelper.ExtractArchive(archive, tempFolder);
                // The saves of the crack's Steam emulator go where this version's reads them; taken out for Ludusavi
                bool emulatorSaves = await RestoreEmulatorSaves(tempFolder, installationDir);
                var mappingFile = Directory.GetFiles(tempFolder, "mapping.yaml", SearchOption.AllDirectories);
                if (mappingFile.Length < 1)
                {
                    if (!emulatorSaves)
                        throw new Exception(Loc.T("no savegame extracted"));
                    WriteLastSync(installationDir, uploadedAt);
                    return;
                }

                string extractFolder = Path.GetDirectoryName(Path.GetDirectoryName(mappingFile[0]))!;
                int exitCode = await WithConfig(installationDir, async () =>
                {
                    using Process process = new Process();
                    ProcessShepherd.Instance.AddProcess(process);
                    process.StartInfo = CreateProcessHeader();
                    process.StartInfo.ArgumentList.Add("--config");
                    process.StartInfo.ArgumentList.Add(LoginManager.Instance.GetUserProfile().CloudSaveConfigDir);
                    process.StartInfo.ArgumentList.Add("restore");
                    process.StartInfo.ArgumentList.Add("--force");
                    process.StartInfo.ArgumentList.Add("--path");
                    process.StartInfo.ArgumentList.Add(extractFolder);
                    process.Start();
                    // Awaited: the restore runs while the UI waits to start the game
                    await process.WaitForExitAsync();
                    ProcessShepherd.Instance.RemoveProcess(process);
                    return process.ExitCode;
                });
                // A failed restore must not count as a sync: the old local save would then replace the cloud one without asking
                if (exitCode != 0)
                    throw new Exception(Loc.F("Ludusavi could not restore the save (exit code {0})", exitCode));
                WriteLastSync(installationDir, uploadedAt);
            }
            finally
            {
                try { Directory.Delete(tempFolder, true); }
                catch (Exception ex) { Log.Ignored(ex); }
            }
        }

        /// <summary>
        /// Restores an older cloud save (from the save history of the SanctuaryVault service), after keeping a local copy of
        /// the current one, then makes it the current cloud save: the next start does not bring the newer one back.
        /// </summary>
        internal async Task<string> RestoreVersion(int gameId, string installationDir, string versionName)
        {
            if (!LoginManager.Instance.IsLoggedIn())
                return CloudSaveStatus.RestoreFailed;
            if (!SettingsViewModel.Instance.CloudSaves)
                return CloudSaveStatus.SettingDisabled;
            try
            {
                string ludusaviTitle = await LudusaviTitleOf(gameId);
                if (await LocalSaveLastChange(ludusaviTitle, installationDir) != null)
                    await KeepLocalCopy(gameId, ludusaviTitle, installationDir);
                // A version of RomM's history is named by its id
                await RestoreArchiveAsync(archive => RommAccount.IsLinked && int.TryParse(versionName, out int rommSave)
                    ? RommPcSaves.DownloadAsync(rommSave, archive) : SaveHistoryService.DownloadAsync(gameId, versionName, archive), installationDir);
                await BackupSaveGame(gameId, force: true);
                return CloudSaveStatus.RestoreSuccess;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Restoring an older cloud save");
                return CloudSaveStatus.RestoreFailed;
            }
        }

        private readonly Dictionary<int, string> ludusaviTitles = new();

        private async Task<string> LudusaviTitleOf(int gameId)
        {
            lock (ludusaviTitles)
                if (ludusaviTitles.TryGetValue(gameId, out string? known))
                    return known;
            Game? game = InstallViewModel.Instance.InstalledGames.FirstOrDefault(g => g.Key?.ID == gameId).Key;
            string title = game?.Metadata?.Title ?? "";
            if (title == "")
                title = game?.Title ?? "";
            if (title == "")
                return "";
            try
            {
                string found = await SearchForLudusaviGameTitle(title);
                if (found != "")
                    lock (ludusaviTitles)
                        ludusaviTitles[gameId] = found;
                return found;
            }
            catch (Exception ex) { Log.Ignored(ex); return ""; }
        }

        /// <summary>When the save files of the game on this computer last changed (Ludusavi knows where they are).</summary>
        private async Task<(bool Known, DateTime? Change)> GetLocalSaveLastChange(string ludusaviTitle, string installationDir) =>
            await LocalSaveFiles(ludusaviTitle, installationDir) is List<string> files ? (true, SaveSync.LastChange(files)) : (false, null);

        /// <summary>The save files of the game on this computer, as Ludusavi finds them; null when it could not tell (they may exist all the same).</summary>
        private async Task<List<string>?> LocalSaveFiles(string ludusaviTitle, string installationDir)
        {
            try
            {
                return await WithConfig(installationDir, async () =>
                {
                    var info = CreateProcessHeader(true);
                    foreach (string arg in new[] { "--config", LoginManager.Instance.GetUserProfile().CloudSaveConfigDir, "backup", "--preview", "--api", ludusaviTitle })
                        info.ArgumentList.Add(arg);
                    using Process process = Process.Start(info)!;
                    Task<string> output = process.StandardOutput.ReadToEndAsync();
                    Task<string> errors = process.StandardError.ReadToEndAsync();
                    await process.WaitForExitAsync();
                    await errors;
                    return process.ExitCode != 0 ? null : SaveSync.SaveFilesFromLudusaviPreview(await output);
                });
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return null;
            }
        }

        /// <summary>The newest save on the server, without downloading it.</summary>
        private static async Task<ServerSave?> GetServerSave(int gameId)
        {
            try
            {
                using HttpResponseMessage response = await WebHelper.GetAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/savefiles/user/{LoginManager.Instance.GetCurrentUser()!.ID}/game/{gameId}", null, HttpCompletionOption.ResponseHeadersRead);
                return ServerSave.FromFileName(response.Content.Headers.ContentDisposition?.FileName);
            }
            catch (Exception ex)
            {
                // 404: no save on the server yet
                Log.Ignored(ex);
                return null;
            }
        }

        private static async Task<MessageDialogResult> Ask(string message, string title, MessageDialogStyle style, MetroDialogSettings settings)
        {
            var window = App.Instance.MainWindow;
            if (window == null)
                return MessageDialogResult.Affirmative;
            return await Dispatcher.UIThread.InvokeAsync(() => window.ShowMessageAsync(title, message, style, settings));
        }

        private static string GameTitle(int gameId) => InstallViewModel.Instance.InstalledGames.FirstOrDefault(g => g.Key?.ID == gameId).Key?.Title ?? "this game";

        /// <summary>Both this computer and another one changed the save: the user decides which one wins.</summary>
        /// <param name="localChange">Null: Ludusavi could not look at this computer's saves.</param>
        private static async Task<string> AskConflict(int gameId, ServerSave server, DateTime? localChange)
        {
            object local = localChange is DateTime change ? change.ToLocalTime() : Loc.T("unknown");
            MessageDialogResult result = await Ask(
                Loc.F("The saves of '{0}' differ.\n\nCloud save (from another computer): {1:g}\nSave on this computer: {2:g}\n\nThe save that is replaced is kept in the save history.", GameTitle(gameId), server.UploadedAt.ToLocalTime(), local),
                Loc.T("Cloud save conflict"), MessageDialogStyle.AffirmativeAndNegativeAndSingleAuxiliary,
                new MetroDialogSettings { AffirmativeButtonText = Loc.T("Use the cloud save"), FirstAuxiliaryButtonText = Loc.T("Keep this computer's save"), NegativeButtonText = Loc.T("Don't start") });
            return result switch
            {
                MessageDialogResult.Affirmative => CloudSaveStatus.RestoreSuccess,
                MessageDialogResult.FirstAuxiliary => CloudSaveStatus.KeptLocal,
                _ => CloudSaveStatus.Cancelled,
            };
        }

        /// <summary>Another computer uploaded while this one played: asked before its save is replaced.</summary>
        private async Task<bool> MayReplaceServerSave(int gameId, string installationDir, int? rom)
        {
            ServerSave? server = rom is int romId
                ? await RommPcSaves.LatestAsync(romId) is RommSave romm ? RommPcSaves.AsServerSave(romm, GetGameInstallationId(installationDir)) : null
                : await GetServerSave(gameId);
            if (!SaveSync.ServerChangedMeanwhile(server, GetGameInstallationId(installationDir), ReadLastSeen(installationDir)))
                return true;
            MessageDialogResult result = await Ask(
                Loc.F("Another computer uploaded a save of '{0}' on {1:g}, after this computer last synchronized.\n\nReplace it with the save of this computer?", GameTitle(gameId), server!.UploadedAt.ToLocalTime()),
                Loc.T("Cloud save conflict"), MessageDialogStyle.AffirmativeAndNegative,
                new MetroDialogSettings { AffirmativeButtonText = Loc.T("Upload this computer's save"), NegativeButtonText = Loc.T("Keep the cloud save") });
            return result == MessageDialogResult.Affirmative;
        }

        /// <summary>A copy of the local save before it is replaced (Save history, the last 5 per game).</summary>
        private async Task KeepLocalCopy(int gameId, string ludusaviTitle, string installationDir)
        {
            try
            {
                string history = Path.Combine(LoginManager.Instance.GetUserProfile().RootDir, "SaveHistory", gameId.ToString());
                string target = Path.Combine(history, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture));
                Directory.CreateDirectory(target);
                if (ludusaviTitle != "")
                    await WithConfig(installationDir, async () => { await CreateBackup(ludusaviTitle, target); return true; });
                await AddEmulatorSaves(installationDir, target);
                // No copy, no restore: the local save would be replaced with nothing to take it back
                if (!HasBackup(target))
                    throw new IOException(Loc.T("Failed to create a copy of your Savegame"));
                try
                {
                    foreach (string old in Directory.GetDirectories(history).OrderByDescending(d => d, StringComparer.Ordinal).Skip(5))
                        Directory.Delete(old, true);
                }
                catch (Exception ex) { Log.Ignored(ex); }
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Keeping a copy of the local save of game {gameId}");
                throw;
            }
        }
        #endregion
        private string GetGameInstallationId(string installationDir)
        {
            string metadataFile = Path.Combine(installationDir, "gamevault-exec");
            string installationId = Preferences.Get(AppConfigKey.InstallationId, metadataFile);
            if (string.IsNullOrWhiteSpace(installationId))
            {
                installationId = Guid.NewGuid().ToString();
                Preferences.Set(AppConfigKey.InstallationId, installationId, metadataFile);
            }
            return installationId;
        }
        internal async Task BackupSaveGamesFromIds(List<int> gameIds)
        {
            var removedIds = runningGameIds.Except(gameIds).ToList();

            foreach (var removedId in removedIds)
            {
                // A crack that started a new game instead of the player's: asked before the save is uploaded
                await CheckStartedOverAsync(removedId);
                if (!SettingsViewModel.Instance.CloudSaves)
                {
                    continue;
                }
                if (!LoginManager.Instance.IsLoggedIn())
                {
                    // Uploaded when the server is back (UploadPendingSaveGamesAsync)
                    AddPendingBackup(removedId);
                    MainWindowViewModel.Instance.AppBarText = Loc.F("{0} The savegame is uploaded when you are back online.", CloudSaveStatus.Offline);
                    continue;
                }
                try
                {
                    MainWindowViewModel.Instance.AppBarText = Loc.T("Uploading Savegame to the Server...");
                    string status = await BackupSaveGame(removedId);
                    // Sent again when the client next reaches the server
                    if (status == CloudSaveStatus.BackupUploadFailed)
                        AddPendingBackup(removedId);
                    MainWindowViewModel.Instance.AppBarText = status;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, $"Backing up the save of game {removedId}");
                    AddPendingBackup(removedId);
                    MainWindowViewModel.Instance.AppBarText = CloudSaveStatus.BackupFailed;
                }
            }

            // Find IDs that are new and add them to the list
            var newIds = gameIds.Except(runningGameIds).ToList();
            runningGameIds.AddRange(newIds);

            // Remove IDs that are no longer in the new list
            runningGameIds = runningGameIds.Intersect(gameIds).ToList();
        }
        #region Offline backups
        private static string PendingBackupsFile => Path.Combine(LoginManager.Instance.GetUserProfile().CacheDir, "pendingsaves");

        private static void AddPendingBackup(int gameId)
        {
            try { Preferences.Set(gameId.ToString(), DateTime.Now.ToString("o"), PendingBackupsFile); }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <summary>Backs up and uploads the saves of games that were closed while offline.</summary>
        internal async Task UploadPendingSaveGamesAsync()
        {
            if (!SettingsViewModel.Instance.CloudSaves || !LoginManager.Instance.IsLoggedIn() || !File.Exists(PendingBackupsFile))
                return;
            // Read on the UI thread, where the list changes
            HashSet<int> installedIds = await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                InstallViewModel.Instance?.InstalledGames?.Where(g => g.Key != null).Select(g => g.Key.ID).ToHashSet() ?? new HashSet<int>());
            foreach (string line in File.ReadAllLines(PendingBackupsFile))
            {
                string key = line.Split('=')[0];
                if (!int.TryParse(key, out int gameId))
                    continue;
                if (runningGameIds.Contains(gameId))
                    continue;// still running: backed up when it closes
                // Not among the installed games yet (they are still read from the disks and the server): kept for the
                // next time, its save would be dropped as failed without being sent
                if (!installedIds.Contains(gameId))
                    continue;
                try
                {
                    MainWindowViewModel.Instance.AppBarText = Loc.T("Uploading savegames made offline...");
                    string status = await BackupSaveGame(gameId);
                    Log.Info($"Offline savegame of game {gameId}: {status}");
                    MainWindowViewModel.Instance.AppBarText = status;
                    if (status != CloudSaveStatus.BackupUploadFailed)
                        Preferences.DeleteKey(key, PendingBackupsFile);
                }
                catch (Exception ex) { Log.Ignored(ex); }
            }
        }
        #endregion
        /// <param name="force">The user asked for the upload: replaces the server's save without asking.</param>
        internal async Task<string> BackupSaveGame(int gameId, bool force = false)
        {
            if (!SettingsViewModel.Instance.CloudSaves)
                return CloudSaveStatus.SettingDisabled;

            var installedGame = InstallViewModel.Instance?.InstalledGames?.FirstOrDefault(g => g.Key?.ID == gameId);
            string gameMetadataTitle = installedGame?.Key?.Metadata?.Title ?? "";
            if (gameMetadataTitle == "")
            {
                gameMetadataTitle = installedGame?.Key?.Title ?? "";
            }
            string installationDir = installedGame?.Value ?? "";
            if (gameMetadataTitle != "" && installationDir != "")
            {
                string tempFolder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
                Directory.CreateDirectory(tempFolder);
                try
                {
                    bool found = await WithConfig(installationDir, async () =>
                    {
                        string title = await FindLudusaviTitle(gameMetadataTitle);
                        if (string.IsNullOrEmpty(title))
                            return false;
                        await CreateBackup(title, tempFolder);
                        return true;
                    });
                    // The saves the crack's Steam emulator keeps (RUNE, Goldberg...): Ludusavi does not know their folders
                    bool emulatorSaves = await AddEmulatorSaves(installationDir, tempFolder);
                    if (!found && !emulatorSaves)
                        return CloudSaveStatus.BackupFailed;
                    string archive = Path.Combine(tempFolder, "backup.zip");
                    if (!HasBackup(tempFolder))
                        return CloudSaveStatus.BackupCreationFailed;
                    await zipHelper.PackArchive(tempFolder, archive);

                    // To the player's RomM only when it has the game, else to the server only
                    int? rom;
                    bool mayReplace;
                    try
                    {
                        rom = await RommPcSaves.RomAsync(gameId);
                        mayReplace = force || await MayReplaceServerSave(gameId, installationDir, rom);
                    }
                    catch (Exception ex)
                    {
                        // RomM out of reach: not sent elsewhere, the next game sends it
                        Log.Error(ex, "RomM could not be reached for the cloud save");
                        return CloudSaveStatus.BackupUploadFailed;
                    }
                    if (!mayReplace)
                        return CloudSaveStatus.KeptCloud;
                    bool success = await UploadSavegame(archive, gameId, installationDir, rom);
                    if (success)
                        WriteLastSync(installationDir);
                    return success ? CloudSaveStatus.BackupSuccess : CloudSaveStatus.BackupUploadFailed;
                }
                finally
                {
                    try { Directory.Delete(tempFolder, true); }
                    catch (Exception ex) { Log.Ignored(ex); }
                }
            }
            return CloudSaveStatus.BackupFailed;
        }
        #region Saves of cracks' Steam emulators
        /// <summary>
        /// The Windows folders the emulators keep saves in: this computer's, or the game's Wine prefix's on Linux. Null
        /// where Windows games do not run.
        /// </summary>
        internal static WindowsFolders? WindowsFoldersOf(string installationDir)
        {
            if (PlatformInfo.IsWindows)
            {
                string publicFolder = Environment.GetEnvironmentVariable("PUBLIC") is { Length: > 0 } folder
                    ? folder : Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "Users", "Public");
                return new WindowsFolders(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), publicFolder,
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            }
            var compatibility = GameCompatibility.ForInstallation(installationDir);
            if (string.IsNullOrEmpty(compatibility.PrefixPath) || !Directory.Exists(compatibility.PrefixPath))
                return null;
            string user = compatibility.PrefixUserFolder;
            return new WindowsFolders(Path.Combine(user, "AppData", "Roaming"), Path.Combine(user, "AppData", "Local"),
                Path.Combine(compatibility.PrefixPath, "drive_c", "users", "Public"), Path.Combine(user, "Documents"), Path.Combine(compatibility.PrefixPath, "drive_c", "ProgramData"));
        }

        /// <summary>
        /// The Steam account the player's cracks play as, the same on all their computers (remembered for when the
        /// server is out of reach). Null before the player ever signed in.
        /// </summary>
        internal static ulong? PlayerSteamId()
        {
            string file = Path.Combine(LoginManager.Instance.GetUserProfile().CacheDir, "steam-account");
            try
            {
                if (LoginManager.Instance.GetCurrentUser() is { } user)
                {
                    ulong id = SteamIds.ForPlayer(SettingsViewModel.Instance.ServerUrl, user.ID);
                    if (!File.Exists(file) || File.ReadAllText(file).Trim() != id.ToString())
                        File.WriteAllText(file, id.ToString());
                    return id;
                }
                return File.Exists(file) && ulong.TryParse(File.ReadAllText(file).Trim(), out ulong known) ? known : null;
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return null;
            }
        }

        /// <summary>What was looked at before the game started, told apart from what it made while playing.</summary>
        private sealed record PlayingSnapshot(string InstallationDir, IReadOnlySet<string> EmulatorFolders, IReadOnlySet<string> AccountFolders, string LudusaviTitle);
        private readonly Dictionary<int, PlayingSnapshot> playing = new();

        /// <summary>
        /// Before the cloud save is restored: the crack plays as the player's Steam account, and a save made with the
        /// crack of an earlier version (RUNE, Goldberg...) is copied where this version's reads it. Returns what to tell.
        /// </summary>
        internal async Task<string?> BeforeGameAsync(int gameId, string installationDir)
        {
            if (WindowsFoldersOf(installationDir) is not WindowsFolders folders)
                return null;
            try
            {
                ulong? steamId = PlayerSteamId();
                CarriedOverSave? carried = await Task.Run(() =>
                {
                    if (steamId is ulong id && SteamIds.Force(installationDir, id) is { Count: > 0 } changed)
                        Log.Info($"Crack of game {gameId} set to play as Steam account {id}: {string.Join(", ", changed)}");
                    return SteamEmulatorSaves.CarryOver(installationDir, folders);
                });
                if (carried == null)
                    return null;
                Log.Info($"Save of {(carried.From.Label == "" ? "the game's folder" : carried.From.Label)} ({carried.From.Path}) carried over to {carried.To.Emulator.Name} ({string.Join(", ", carried.To.Folders)})");
                return carried.From.Label != ""
                    ? Loc.F("Your {0} save was carried over to this version's crack ({1})", carried.From.Label, carried.To.Emulator.Name)
                    : Loc.F("The save in the game's folder was carried over to this version's crack ({0})", carried.To.Emulator.Name);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Preparing the saves of a crack");
                return null;
            }
        }

        /// <summary>
        /// After the cloud save is restored: saves in a folder of another Steam account (another crack's) are copied to
        /// the player's, then what the game has is noted, to tell what it makes while playing. Returns what to tell.
        /// </summary>
        internal async Task<string?> AfterRestoreAsync(int gameId, string installationDir)
        {
            if (WindowsFoldersOf(installationDir) is not WindowsFolders folders)
                return null;
            try
            {
                // Only a game with a crack: Ludusavi is asked where its saves are
                bool cracked = await Task.Run(() => SteamEmulatorSaves.Detect(installationDir) != null);
                string title = cracked ? await LudusaviTitleOf(gameId) : "";
                List<string> files = title == "" ? new List<string>() : await LocalSaveFiles(title, installationDir) ?? new List<string>();
                string? told = null;
                var accounts = new HashSet<string>(StringComparer.Ordinal);
                if (files.Count > 0)
                {
                    ulong? steamId = PlayerSteamId();
                    accounts = await Task.Run(() =>
                    {
                        var noted = SteamIds.FoldersOf(files).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
                        if (steamId is ulong id)
                        {
                            foreach (SteamIdCopy copy in SteamIds.CarryOver(files, id))
                            {
                                SteamEmulatorSaves.CopyFolder(copy.From, copy.To);
                                noted.Add(Path.GetFullPath(copy.To));
                                Log.Info($"Save of game {gameId} carried over from {copy.From} to the player's Steam account ({copy.To})");
                                told = Loc.F("Your save of '{0}' was carried over to the Steam account of this crack", GameTitle(gameId));
                            }
                        }
                        return noted;
                    });
                }
                IReadOnlySet<string> emulatorFolders = await Task.Run(() => SteamEmulatorSaves.Snapshot(installationDir, folders));
                lock (playing)
                    playing[gameId] = new PlayingSnapshot(installationDir, emulatorFolders, accounts, title);
                return told;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Carrying over the saves of other Steam accounts");
                return null;
            }
        }

        /// <summary>
        /// When the game closes: a crack whose folder or account is not known started a new game where the player's save
        /// was not. The player may take theirs back; the new one is kept in the save history.
        /// </summary>
        private async Task CheckStartedOverAsync(int gameId)
        {
            PlayingSnapshot? snapshot;
            lock (playing)
                if (!playing.Remove(gameId, out snapshot))
                    return;
            if (WindowsFoldersOf(snapshot.InstallationDir) is not WindowsFolders folders)
                return;
            try
            {
                StartedOverSave? started = await Task.Run(() => SteamEmulatorSaves.StartedOver(snapshot.InstallationDir, folders, snapshot.EmulatorFolders));
                if (started != null && await AskTakeBack(Loc.F("'{0}' started a new save with this version's crack ({1}). Your {2} save of {3:g} was not taken.\n\nTake it back? The new save is kept in the save history.",
                    GameTitle(gameId), started.Fresh.Label == "" ? Loc.T("game folder") : started.Fresh.Label, started.Older.Label, started.Older.LastChange.ToLocalTime())))
                {
                    await Task.Run(() => SteamEmulatorSaves.TakeBack(started.Fresh.Path, started.Older.Path, KeptFolder(gameId)));
                    Log.Info($"Save of game {gameId} taken back from {started.Older.Path} into {started.Fresh.Path}");
                    MainWindowViewModel.Instance.AppBarText = Loc.F("Your save of '{0}' is back", GameTitle(gameId));
                }
                if (snapshot.LudusaviTitle == "")
                    return;
                List<string> files = await LocalSaveFiles(snapshot.LudusaviTitle, snapshot.InstallationDir) ?? new List<string>();
                var account = await Task.Run(() => SteamIds.StartedOver(snapshot.AccountFolders, files));
                if (account is (SteamIdFolder fresh, SteamIdFolder older) && await AskTakeBack(Loc.F("'{0}' started a new save under another Steam account. Your save of {1:g} was not taken.\n\nTake it back? The new save is kept in the save history.",
                    GameTitle(gameId), older.LastChange.ToLocalTime())))
                {
                    await Task.Run(() => SteamEmulatorSaves.TakeBack(fresh.Path, older.Path, KeptFolder(gameId)));
                    Log.Info($"Save of game {gameId} taken back from {older.Path} into {fresh.Path}");
                    MainWindowViewModel.Instance.AppBarText = Loc.F("Your save of '{0}' is back", GameTitle(gameId));
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Checking the saves of a crack after the game");
            }
        }

        private static async Task<bool> AskTakeBack(string message) =>
            await Ask(message, Loc.T("Save of another crack"), MessageDialogStyle.AffirmativeAndNegative,
                new MetroDialogSettings { AffirmativeButtonText = Loc.T("Take my save back"), NegativeButtonText = Loc.T("Keep the new one") }) == MessageDialogResult.Affirmative;

        /// <summary>Where a save that is replaced goes: the save history of the game (the last 5 are kept).</summary>
        private static string KeptFolder(int gameId) => Path.Combine(LoginManager.Instance.GetUserProfile().RootDir, "SaveHistory", gameId.ToString(),
            DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + "-crack");

        /// <summary>Adds the saves of the crack's Steam emulator to a cloud save being made; false when there are none.</summary>
        private static async Task<bool> AddEmulatorSaves(string installationDir, string backup)
        {
            if (WindowsFoldersOf(installationDir) is not WindowsFolders folders)
                return false;
            try { return await Task.Run(() => SteamEmulatorSaves.AddToBackup(installationDir, folders, backup)) != null; }
            catch (Exception ex)
            {
                Log.Error(ex, "Adding a crack's saves to the cloud save");
                return false;
            }
        }

        /// <summary>Puts a cloud save's emulator saves where the installed version reads them; false when it has none.</summary>
        private static async Task<bool> RestoreEmulatorSaves(string extracted, string installationDir)
        {
            if (!SteamEmulatorSaves.IsIn(extracted) || WindowsFoldersOf(installationDir) is not WindowsFolders folders)
                return false;
            string? written = await Task.Run(() => SteamEmulatorSaves.RestoreFromBackup(extracted, installationDir, folders));
            if (written != null)
                Log.Info($"Crack's saves of the cloud save restored to {written}");
            return true;
        }

        /// <summary>A save was written: Ludusavi's, or the crack's emulator saves.</summary>
        private static bool HasBackup(string folder) =>
            Directory.GetFiles(folder, "mapping.yaml", SearchOption.AllDirectories).Length > 0 || SteamEmulatorSaves.IsIn(folder);

        /// <summary>When the game's saves on this computer last changed: those Ludusavi knows, and the crack's emulator's.</summary>
        /// <summary>When this computer's saves last changed; Known false when Ludusavi could not look at them.</summary>
        private async Task<(bool Known, DateTime? Change)> LocalSaveState(string ludusaviTitle, string installationDir)
        {
            var (known, ludusavi) = ludusaviTitle == "" ? (true, (DateTime?)null) : await GetLocalSaveLastChange(ludusaviTitle, installationDir);
            DateTime? emulator = null;
            if (WindowsFoldersOf(installationDir) is WindowsFolders folders)
            {
                try { emulator = await Task.Run(() => SteamEmulatorSaves.SavesOf(installationDir, folders)?.LastChange); }
                catch (Exception ex) { Log.Ignored(ex); }
            }
            return (known, ludusavi == null ? emulator : emulator == null || ludusavi > emulator ? ludusavi : emulator);
        }

        private async Task<DateTime?> LocalSaveLastChange(string ludusaviTitle, string installationDir) => (await LocalSaveState(ludusaviTitle, installationDir)).Change;
        #endregion

        private void PrepareConfigFile(string installationPath, string yamlPath)
        {
            // Backups store the user folder as G:\gamevault\currentuser so they can be restored on any machine.
            // Windows games on Linux keep their saves in the Wine prefix, so that is the "user folder" there.
            // Each game may have a prefix of its own; Proton prefixes use the "steamuser" account.
            var compatibility = GameCompatibility.ForInstallation(installationPath);
            string userFolder = PlatformInfo.IsWindows
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : compatibility.PrefixUserFolder;

            // Base configuration with redirects (always included)
            var redirects = new List<Dictionary<string, object>>
    {
        new Dictionary<string, object>
        {
            { "kind", "bidirectional" },
            { "source", userFolder },
            { "target", "G:\\gamevault\\currentuser" }
        },
        new Dictionary<string, object>
        {
            { "kind", "bidirectional" },
            { "source", installationPath },
            { "target", "G:\\gamevault\\installation" }
        }
    };



            var roots = new List<Dictionary<string, object>>();
            foreach (DirectoryEntry rootPath in SettingsViewModel.Instance.RootDirectories)
            {
                roots.Add(new Dictionary<string, object>
        {
            { "store", "other" },
            { "path", Path.Combine(rootPath.Uri,"GameVault","Installations") }
        });
            }

            if (!PlatformInfo.IsWindows && Directory.Exists(compatibility.PrefixPath))
            {
                roots.Add(new Dictionary<string, object>
        {
            { "store", "otherWine" },
            { "path", compatibility.PrefixPath }
        });
            }

            // Start with base configuration (redirects and roots always included)
            var yamlData = new Dictionary<string, object>
    {
        { "redirects", redirects },
        { "roots", roots }
    };

            // Add manifest section if custom manifests exist (optional)
            var customLudusaviManifests = SettingsViewModel.Instance.CustomCloudSaveManifests.Where(m => !string.IsNullOrWhiteSpace(m.Uri));

            if (customLudusaviManifests.Any())
            {
                var manifest = new Dictionary<string, object>
        {
            { "enable", SettingsViewModel.Instance.UsePrimaryCloudSaveManifest },
            { "secondary", new List<Dictionary<string, object>>() }
        };

                foreach (DirectoryEntry entry in customLudusaviManifests)
                {
                    ((List<Dictionary<string, object>>)manifest["secondary"]).Add(new Dictionary<string, object>
            {
                { Uri.IsWellFormedUriString(entry.Uri, UriKind.Absolute) ? "url" : "path", entry.Uri },
                { "enable", true }
            });
                }

                yamlData.Add("manifest", manifest);
            }

            var serializer = new SerializerBuilder()
                .WithNamingConvention(UnderscoredNamingConvention.Instance)
                .Build();

            string result = serializer.Serialize(yamlData);
            File.WriteAllText(yamlPath, result);
        }

        /// <summary>The Ludusavi name of a game (the configuration of no installation is enough to search).</summary>
        internal Task<string> SearchForLudusaviGameTitle(string title) => WithConfig("", () => FindLudusaviTitle(title));
        private async Task<string> FindLudusaviTitle(string title)
        {
            return await Task.Run<string>(() =>
            {
                using Process process = new Process();
                ProcessShepherd.Instance.AddProcess(process);
                process.StartInfo = CreateProcessHeader(true);
                //process.StartInfo.Arguments = $"find \"{title}\" --fuzzy --api";//--normalized
                process.StartInfo.ArgumentList.Add("--config");
                process.StartInfo.ArgumentList.Add(LoginManager.Instance.GetUserProfile().CloudSaveConfigDir);
                process.StartInfo.ArgumentList.Add("find");
                process.StartInfo.ArgumentList.Add(title);
                process.StartInfo.ArgumentList.Add("--fuzzy");
                process.StartInfo.ArgumentList.Add("--api");
                process.EnableRaisingEvents = true;

                List<string> output = new List<string>();

                process.ErrorDataReceived += (sender, e) =>
                {
                    // Debug.WriteLine("ERROR:" + e.Data);
                };
                process.OutputDataReceived += (sender, e) =>
                {
                    output.Add(e.Data);
                };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                ProcessShepherd.Instance.RemoveProcess(process);
                string jsonString = string.Join("", output).Trim();
                var entries = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, SaveGameEntry>>>(jsonString);
                if (entries?.Count > 0 && entries.Values.Count > 0 && entries.Values.First().Values.Count > 0 && entries.Values.First().Values.First().Score > 0.9d)//Make sure Score is set and over 0.9
                {
                    string lunusaviTitle = entries.Values.First().Keys.First();
                    return lunusaviTitle;

                }
                return "";
            });
        }
        private async Task CreateBackup(string lunusaviTitle, string tempFolder)
        {
            await Task.Run(() =>
           {
               using Process process = new Process();
               process.StartInfo = CreateProcessHeader();
               //process.StartInfo.Arguments = $"--config {LoginManager.Instance.GetUserProfile().CloudSaveConfigDir} backup --force --format \"zip\" --path \"{tempFolder}\" \"{lunusaviTitle}\"";
               process.StartInfo.ArgumentList.Add("--config");
               process.StartInfo.ArgumentList.Add(LoginManager.Instance.GetUserProfile().CloudSaveConfigDir);
               process.StartInfo.ArgumentList.Add("backup");
               process.StartInfo.ArgumentList.Add("--force");
               process.StartInfo.ArgumentList.Add("--format");
               process.StartInfo.ArgumentList.Add("zip");
               process.StartInfo.ArgumentList.Add("--path");
               process.StartInfo.ArgumentList.Add(tempFolder);
               process.StartInfo.ArgumentList.Add(lunusaviTitle);

               process.Start();
               ProcessShepherd.Instance.AddProcess(process);
               process.WaitForExit();
               ProcessShepherd.Instance.RemoveProcess(process);
               // Some games may fail while others are kept: the callers check that a backup was written
               if (process.ExitCode != 0)
                   Log.Info($"Ludusavi backup of '{lunusaviTitle}' ended with exit code {process.ExitCode}");
           });
        }
        private async Task<bool> UploadSavegame(string saveFilePath, int gameId, string installationDir, int? rom)
        {
            try
            {
                if (rom is int romId)
                {
                    await RommPcSaves.UploadAsync(gameId, romId, saveFilePath);
                    return true;
                }
                string installationId = GetGameInstallationId(installationDir);
                using (MemoryStream memoryStream = await FileToMemoryStreamAsync(saveFilePath))
                {
                    await WebHelper.UploadFileAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/savefiles/user/{LoginManager.Instance.GetCurrentUser()!.ID}/game/{gameId}", memoryStream, "x.zip", new List<RequestHeader> { new RequestHeader() { Name = "X-Installation-Id", Value = installationId } });
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Uploading the savegame of game {gameId} failed");
                return false;
            }
            return true;
        }
        private async Task<MemoryStream> FileToMemoryStreamAsync(string filePath)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException(Loc.T("File not found"), filePath);

            MemoryStream memoryStream = new MemoryStream();
            using (FileStream fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read))
            {
                await fileStream.CopyToAsync(memoryStream);
            }
            memoryStream.Position = 0; // Reset position to beginning
            return memoryStream;
        }
        private ProcessStartInfo CreateProcessHeader(bool redirectConsole = false)
        {
            ProcessStartInfo info = new ProcessStartInfo();
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = redirectConsole;
            info.RedirectStandardError = redirectConsole;
            info.UseShellExecute = false;
            var ludusavi = ToolLocator.Ludusavi() ?? throw new FileNotFoundException(ToolLocator.MissingToolMessage("ludusavi"));
            info.FileName = ludusavi.FileName;
            foreach (string arg in ludusavi.PrefixArguments)
                info.ArgumentList.Add(arg);
            return info;
        }
    }
    public struct CloudSaveStatus
    {
        public static string BackupSuccess = "Successfully synchronized the cloud saves";
        public static string BackupFailed = "Something went wrong during the Backup";
        public static string BackupCreationFailed = "Failed to create a copy of your Savegame";
        public static string BackupUploadFailed = "Failed to upload your Savegame to the Server";

        public static string RestoreSuccess = "Successfully synchronized the cloud save";
        public static string RestoreFailed = "Failed to restore the Savegame";
        public static string UpToDate = "Your Savegame is up to date";

        public static string SettingDisabled = "Activate Cloud Saves under Settings -> Integrations -> Cloud Saves";
        public static string ServerSettingDisabled = "Cloud Saves are not enabled on this Server";
        public static string Offline = "Can not synchronize the cloud saves, because you are offline";
        public static string Cancelled = "The game was not started";
        public static string KeptLocal = "This computer's save was kept and uploaded";
        public static string KeptCloud = "The cloud save was kept, this computer's save was not uploaded";
    }
    public class DirectoryEntry
    {
        public string Uri { get; set; }
    }
}
