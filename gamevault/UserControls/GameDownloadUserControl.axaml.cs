using gamevault.Localization;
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
using gamevault.Helper.Platform;
using GameVault.Core;
using GameVault.Core.Storage;
using gamevault.Converter;
using gamevault.Helper;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HatchZip = GameVault.Core.Downloads.HatchZip;

namespace gamevault.UserControls
{
    public partial class GameDownloadUserControl : UserControl, IQueuedDownload
    {
        private DownloadSpeedCalculator downloadSpeedCalc { get; set; }
        internal GameDownloadViewModel ViewModel { get; private set; }
        private bool IsDownloadActive = false;

        private string m_DownloadPath { get; set; }
        private bool extractionCancelled = false;
        private HttpClientDownloadWithProgress client { get; set; }
        private DateTime startTime;

        private SevenZipHelper sevenZipHelper { get; set; }

        private InputTimer downloadRetryTimer { get; set; }
        private bool isGameTypeForced = false;
        private bool downloadedAgainAfterDamage;
        private double downloadRetryTimerTickValue = 10;
        private string mountedDrive = "";

        /// <param name="installPath">The existing installation an update goes to (its folder keeps its name if the title changed).</param>
        /// <param name="isUpdate">Known before the download starts: an update may fetch only the files that changed.</param>
        public GameDownloadUserControl(Game game, string rootDirectory, bool download, string? installPath = null, bool isUpdate = false)
        {
            IsUpdate = isUpdate;
            InitializeComponent();
            ViewModel = new GameDownloadViewModel();
            this.DataContext = ViewModel;
            ViewModel.Game = game;
            ViewModel.DownloadUIVisibility = false;
            ViewModel.ExtractionUIVisibility = false;
            ViewModel.DownloadFailedVisibility = false;

            string folderName = GameFolderName(ViewModel.Game);
            m_DownloadPath = Path.Combine(rootDirectory, "GameVault", "Downloads", folderName);
            ViewModel.Game = WithChosenVersion(m_DownloadPath, game, download);
            ViewModel.InstallPath = installPath ?? Path.Combine(rootDirectory, "GameVault", "Installations", folderName);
            sevenZipHelper = new SevenZipHelper();
            InitRetryTimer();
            if (download)
            {
                DownloadQueue.Enqueue(this);
            }
            else
            {
                UpdateDataSizeUI();
                if (File.Exists(Path.Combine(m_DownloadPath, "Extract", "gamevault-metadata")) && Preferences.Get(AppConfigKey.ExtractionFinished, Path.Combine(m_DownloadPath, "Extract", "gamevault-metadata")) == "1")
                {
                    ViewModel.State = "Extracted";
                    uiBtnExtract.IsEnabled = ArchiveStillThere();
                    uiBtnInstall.IsEnabled = true;
                    uiBtnExtract.Text = Loc.T("Re-Extract");
                    ViewModel.InstallationStepperProgress = 1;
                }
                else if (InPlaceExtractionStopped())
                {
                    ViewModel.State = "Extraction paused";
                    uiBtnExtract.IsEnabled = true;
                    uiBtnExtract.Text = Loc.T("Continue extraction");
                    ViewModel.InstallationStepperProgress = 0;
                }
                else
                {
                    //Try resume paused UI
                    if (TryRecreatePausedUI())
                        return;
                    //If no valid pause data, its downloaded
                    ViewModel.State = "Downloaded";
                    uiBtnExtract.IsEnabled = true;
                    ViewModel.InstallationStepperProgress = 0;
                }
            }
        }
        /// <summary>
        /// "(42)Title" with the characters the file system refuses replaced: only "/" on Linux, also ":*?" etc. on
        /// Windows (server titles come from file names on a Linux server, which may contain them).
        /// </summary>
        internal static string GameFolderName(Game game)
        {
            var name = new System.Text.StringBuilder($"({game.ID}){game.Title}");
            foreach (char c in Path.GetInvalidFileNameChars().Append('/').Append('\\'))
                name.Replace(c, '_');
            // Windows drops trailing dots and spaces, the folder would not be found again
            return OperatingSystem.IsWindows() ? name.ToString().TrimEnd('.', ' ') : name.ToString();
        }
        public void Refresh(Game game)
        {
            ViewModel.Game = WithChosenVersion(m_DownloadPath, game, starting: false);
        }
        private void UpdateDataSizeUI()
        {
            Task.Run(() =>
            {
                try
                {
                    double size = 0;
                    foreach (FileInfo file in new DirectoryInfo(m_DownloadPath).GetFiles("*", SearchOption.AllDirectories))
                    {
                        file.Refresh();
                        size += file.Length;
                    }
                    ViewModel.TotalDataSize = size;
                }
                catch (Exception ignored) { Log.Ignored(ignored); }
            });

        }
        private bool TryRecreatePausedUI()
        {
            try
            {
                string resumeData = Preferences.Get(AppConfigKey.DownloadProgress, Path.Combine(m_DownloadPath, "gamevault-metadata"));
                if (!string.IsNullOrEmpty(resumeData))
                {
                    string[] resumeDataToProcess = resumeData.Split(";");
                    var resumePos = long.Parse(resumeDataToProcess[0]);
                    var preResumeSize = long.Parse(resumeDataToProcess[1]);
                    double progressPercentage = Math.Round((double)resumePos / preResumeSize * 100, 0);
                    DownloadProgress(preResumeSize, 0, resumePos, progressPercentage, resumePos);
                    ViewModel.IsDownloadPaused = true;
                    ViewModel.DownloadUIVisibility = true;
                    ViewModel.State = "Download Paused";
                    return true;
                }
            }
            catch (Exception ignored) { Log.Ignored(ignored); }

            return false;
        }
        public bool IsPaused() => ViewModel.IsDownloadPaused;
        /// <summary>Downloaded (and extracted) but not installed yet, nothing running.</summary>
        public bool IsReadyToInstall() => !IsBusy() && !DownloadQueue.IsWaiting(this) && !ViewModel.DownloadUIVisibility && !ViewModel.DownloadFailedVisibility
            && ViewModel.InstallationStepperProgress is 0 or 1;
        /// <summary>The state shown in the download list (problem reports).</summary>
        public string StateText => ViewModel.State ?? "";
        /// <summary>The download's numbers, for the living-room mode's screen of the downloads.</summary>
        internal DownloadBytes Bytes { get; private set; }
        public string GameTitle => ViewModel.Game?.Title ?? "";
        /// <summary>Downloading, extracting or installing: its files must not be touched.</summary>
        public bool IsBusy() => IsDownloadActive || ViewModel.ExtractionUIVisibility || uiProgressRingInstall.IsActive;

        #region Install and play
        /// <summary>"Install &amp; Play": extraction, installation and the first start follow the download by themselves.</summary>
        public bool PlayWhenInstalled { get; set; }

        /// <summary>The archive is downloaded completely, or already extracted.</summary>
        public bool HasDownloadedFiles()
        {
            if (Directory.Exists(Path.Combine(m_DownloadPath, "Extract")))
                return true;
            string archive = Path.Combine(m_DownloadPath, Path.GetFileName(ViewModel.Game?.Path ?? ""));
            // An unfinished download still has its resume data
            return File.Exists(archive) && !File.Exists(Path.Combine(m_DownloadPath, "gamevault-metadata"));
        }

        /// <summary>
        /// A repair out of the archive still downloaded for this installation (a .7z, a .rar: no update by pieces):
        /// extracted again and put over the installation as an update, nothing downloaded. False when it can not.
        /// </summary>
        internal bool RepairFromArchive(string installationDirectory, IReadOnlySet<string> repair, bool play)
        {
            if (IsBusy() || DownloadQueue.IsWaiting(this) || !HasDownloadedFiles() || !ArchiveStillThere()
                || !string.Equals(Path.GetFullPath(ViewModel.InstallPath ?? ""), Path.GetFullPath(installationDirectory), StringComparison.OrdinalIgnoreCase))
                return false;
            (IsUpdate, RepairOnly, PlayWhenInstalled) = (true, repair, play);
            _ = Extract();
            return true;
        }

        /// <summary>Continues a finished download (or extraction) up to the start of the game.</summary>
        public async Task ContinueToPlay()
        {
            PlayWhenInstalled = true;
            bool extracted = File.Exists(Path.Combine(m_DownloadPath, "Extract", "gamevault-metadata"))
                && Preferences.Get(AppConfigKey.ExtractionFinished, Path.Combine(m_DownloadPath, "Extract", "gamevault-metadata")) == "1";
            if (!extracted)
            {
                await Extract();// continues with the installation when it is done
                return;
            }
            await OpenExtractedDiscImages();
            if (ViewModel.Game?.Type == GameType.WINDOWS_SETUP)
                await InstallSetupForPlay();
            else
                await Install();
        }

        /// <summary>
        /// An archive of disc images only (a .rar of an .iso): their files instead, so the setup inside them is
        /// found. 0 when done, else 7-Zip's code.
        /// </summary>
        private async Task<int> OpenDiscImages(string directory)
        {
            foreach (string image in GameVault.Core.Library.DiscImages.ToOpen(Directory.GetFiles(directory, "*", SearchOption.AllDirectories)))
            {
                ViewModel.ExtractionInfo = Loc.F("Extracting the disc image {0}...", Path.GetFileName(image));
                int code = await sevenZipHelper.ExtractArchive(image, Path.GetDirectoryName(image)!);
                if (code != 0)
                {
                    Log.Info($"{ViewModel.Game?.Title}: the disc image {image} could not be extracted ({code}) {sevenZipHelper.LastError}");
                    return code;
                }
                try { File.Delete(image); }
                catch (Exception ex) { Log.Ignored(ex); }
            }
            return 0;
        }

        /// <summary>The passwords to try on an encrypted archive: the game's (set on its page), then the settings' one.</summary>
        private async Task<List<string>> KnownPasswordsAsync()
        {
            var passwords = new List<string>();
            try
            {
                if (ViewModel.Game?.ID is int id && await ArchivePasswordService.GetAsync(id) is { Length: > 0 } own)
                    passwords.Add(own);
            }
            catch (Exception ex) { Log.Ignored(ex); }
            string settings = Preferences.Get(AppConfigKey.ExtractionPassword, LoginManager.Instance.GetUserProfile().UserConfigFile, true);
            if (!string.IsNullOrEmpty(settings) && !passwords.Contains(settings))
                passwords.Add(settings);
            return passwords;
        }

        /// <summary>Extracted before the disc images were opened: opened now, before the installation.</summary>
        private async Task OpenExtractedDiscImages()
        {
            string directory = Path.Combine(m_DownloadPath, "Extract");
            if (await Task.Run(() => Directory.Exists(directory) && GameVault.Core.Library.DiscImages.ToOpen(Directory.GetFiles(directory, "*", SearchOption.AllDirectories)).Count > 0))
            {
                string state = ViewModel.State;
                ViewModel.State = "Extracting...";
                ViewModel.ExtractionUIVisibility = true;
                int code = await OpenDiscImages(directory);
                ViewModel.ExtractionUIVisibility = false;
                ViewModel.State = code == 0 ? state : "Extraction Failed";
            }
            GuessUndetectedType();
        }

        /// <summary>
        /// A game the server could not type (its setup was inside a disc image): a setup when one is found among
        /// its extracted files, as if the player had forced it.
        /// </summary>
        private void GuessUndetectedType()
        {
            string directory = Path.Combine(m_DownloadPath, "Extract");
            if (ViewModel.Game?.Type != GameType.UNDETECTABLE || !Directory.Exists(directory))
                return;
            if (GameVault.Core.Library.DiscImages.Setup(Directory.GetFiles(directory, "*", SearchOption.AllDirectories)) is not string setup)
                return;
            Log.Info($"{ViewModel.Game.Title}: undetectable on the server, installed with its setup {setup}");
            var game = ViewModel.Game;
            game.Type = GameType.WINDOWS_SETUP;
            ViewModel.Game = null;
            ViewModel.Game = game;
            isGameTypeForced = true;
        }

        /// <summary>
        /// Setups install silently when the game has installer parameters (Custom Metadata); otherwise the
        /// installation options open so the user picks the installer, and the game starts afterwards.
        /// </summary>
        private async Task InstallSetupForPlay()
        {
            LoadSetupExecutables();
            if (!string.IsNullOrWhiteSpace(ViewModel.Game?.Metadata?.InstallerParameters) && uiCbSetupExecutable.SelectedItem != null)
            {
                MainWindowViewModel.Instance.AppBarText = Loc.F("Installing {0}...", ViewModel.Game?.Title);
                await Install();
                return;
            }
            uiInstallOptions.IsVisible = true;
            MainWindowViewModel.Instance.AppBarText = Loc.F("Choose the installer of {0}: the game starts after the installation.", ViewModel.Game?.Title);
        }

        private async Task StartGameIfRequested()
        {
            if (!PlayWhenInstalled || ViewModel.State != "Installed")
                return;
            PlayWhenInstalled = false;
            // The installation is registered by a file watcher
            for (int i = 0; i < 30 && !InstallViewModel.Instance.InstalledGames.Any(g => g.Key.ID == ViewModel.Game.ID); i++)
                await Task.Delay(500);
            if (InstallViewModel.Instance.InstalledGames.Any(g => g.Key.ID == ViewModel.Game.ID))
                await InstallUserControl.PlayGame(ViewModel.Game.ID);
        }
        #endregion
        public bool IsDownloading()
        {
            return IsDownloadActive;
        }
        public bool IsGameIdDownloading(int id)
        {
            if (IsDownloadActive == true && ViewModel.Game.ID == id)
            {
                return true;
            }
            return false;
        }
        public int GetGameId()
        {
            return ViewModel.Game.ID;
        }
        public int GetDownloadProgress()
        {
            return ViewModel.GameDownloadProgress;
        }
        #region Download queue
        /// <summary>Started with "Start now" or resumed by the user: not limited by the queue and the schedule.</summary>
        public bool BypassesQueue { get; private set; }
        private bool pausedBySchedule;

        public void SetQueuedState(string state)
        {
            ViewModel.IsQueued = true;
            ViewModel.State = state;
        }

        public void StartFromQueue()
        {
            ViewModel.IsQueued = false;
            if (CanUpdateByPieces)
            {
                pausedBySchedule = false;
                ViewModel.IsDownloadResumed = false;
                ViewModel.IsDownloadPaused = false;
                _ = UpdateByPieces();
                return;
            }
            if (ViewModel.IsDownloadPaused || pausedBySchedule)
            {
                pausedBySchedule = false;
                ViewModel.IsDownloadResumed = false;
                ViewModel.IsDownloadPaused = false;
                _ = DownloadGame(true);
            }
            else
            {
                // A partial download (e.g. after a failed attempt) is continued
                _ = DownloadGame(File.Exists(Path.Combine(m_DownloadPath, "gamevault-metadata")));
            }
        }

        public void PauseForSchedule()
        {
            if (!IsDownloadActive)
                return;
            PauseDownload();
            pausedBySchedule = true;
        }

        private void StartQueuedNow_Click(object sender, RoutedEventArgs e) => StartNow();

        /// <summary>Waiting in the queue: started now, past the limits (the button, the living-room mode).</summary>
        internal void StartNow()
        {
            DownloadQueue.Remove(this);
            BypassesQueue = true;
            StartFromQueue();
        }

        private void QueueUp_Click(object? sender, RoutedEventArgs e) => DownloadQueue.Move(this, -1);
        private void QueueDown_Click(object? sender, RoutedEventArgs e) => DownloadQueue.Move(this, 1);
        private void RemoveFromQueue_Click(object sender, RoutedEventArgs e)
        {
            CancelDownload();
        }
        #endregion

        public void CancelDownload()
        {
            if (DownloadQueue.IsWaiting(this))
            {
                DownloadQueue.Remove(this);
                ViewModel.IsQueued = false;
                pausedBySchedule = false;
            }
            StopPieces();
            DeletePieces();
            if (client == null)
            {
                try
                {
                    File.Delete(Path.Combine(m_DownloadPath, "gamevault-metadata"));
                    File.Delete(Path.Combine(m_DownloadPath, Path.GetFileName(ViewModel.Game.Path)));
                }
                catch (Exception ignored) { Log.Ignored(ignored); }
            }
            else
            {
                client.Cancel();
            }
            //client.Dispose();
            IsDownloadActive = false;
            ViewModel.IsDownloadPaused = false;
            ViewModel.State = "Download Cancelled";
            ViewModel.DownloadUIVisibility = false;
            ViewModel.DownloadFailedVisibility = true;
            DownloadQueue.Advance();
        }
        private async Task DownloadGame(bool tryResume = false)
        {
            IsDownloadActive = true;
            // The completion is detected when the progress reaches 100
            if (!tryResume)
                ViewModel.GameDownloadProgress = 0;
            ViewModel.State = "Downloading...";
            ViewModel.DownloadUIVisibility = true;
            ViewModel.DownloadFailedVisibility = false;

            if (!Directory.Exists(m_DownloadPath)) { Directory.CreateDirectory(m_DownloadPath); }
            Dictionary<string,string> additionalRequestHeaders = new Dictionary<string,string>();
            if (SettingsViewModel.Instance.DownloadLimit > 0)
            {
                additionalRequestHeaders.Add("X-Download-Speed-Limit", SettingsViewModel.Instance.DownloadLimit.ToString());
            }
            client = new HttpClientDownloadWithProgress(DownloadUrl(ViewModel.Game), m_DownloadPath, Path.GetFileName(ViewModel.Game.Path), additionalRequestHeaders);
            client.Connections = SettingsViewModel.Instance.DownloadConnections;
            client.ProgressChanged += DownloadProgress;
            startTime = DateTime.Now;
            downloadSpeedCalc = new DownloadSpeedCalculator();
            try
            {
                await client.StartDownload(tryResume);
                await CacheHelper.CreateOfflineCacheAsync(ViewModel.Game);
            }
            catch (Exception ex)
            {
                IsDownloadActive = false;
                ViewModel.State = $"Error: '{ex.Message}'";
                ViewModel.DownloadUIVisibility = false;
                ViewModel.DownloadFailedVisibility = true;

                if (downloadRetryTimer.Data != "error")
                {
                    if (!App.Instance.IsWindowActiveAndControlInFocus(MainControl.Downloads))
                        ToastMessageHelper.CreateToastMessage(Loc.T("Download Failed"), ViewModel.Game.Title, Path.Combine(LoginManager.Instance.GetUserProfile().ImageCacheDir, "gbox", $"{ViewModel.Game.ID}.{ViewModel.Game.Metadata?.Cover?.ID}"));
                }
                StartRetryTimer();
                DownloadQueue.Advance();
            }
        }
        private void StartRetryTimer()
        {
            downloadRetryTimer.Interval = TimeSpan.FromSeconds(downloadRetryTimerTickValue);
            downloadRetryTimerTickValue *= 2;
            downloadRetryTimer.Start();
        }
        private void InitRetryTimer()
        {
            downloadRetryTimer = new InputTimer();
            downloadRetryTimer.Tick += AutoRetryDownload_Tick;
        }
        private void AutoRetryDownload_Tick(object? sender, EventArgs e)
        {
            downloadRetryTimer?.Stop();
            downloadRetryTimer.Data = "error";
            RetryDownload();
        }
        private void RetryDownload_Click(object sender, RoutedEventArgs e) => Retry();

        /// <summary>Failed: tried again (the button, the living-room mode).</summary>
        internal void Retry()
        {
            downloadRetryTimer?.Stop();
            downloadRetryTimer.Data = "";
            RetryDownload();
        }
        private void RetryDownload()
        {
            if (IsDownloading())
                return;

            ViewModel.DownloadInfo = string.Empty;
            ViewModel.GameDownloadProgress = 0;
            ViewModel.DownloadFailedVisibility = false;
            // Through the queue, so a retry does not exceed the limits
            DownloadQueue.Enqueue(this, atFront: true);
        }
        private void PauseResume_Click(object sender, RoutedEventArgs e) => TogglePause();

        /// <summary>Paused: resumed now (the button, the living-room mode); downloading: paused.</summary>
        internal void TogglePause()
        {
            if (ViewModel.IsDownloadPaused)
            {
                // Resumed by the user: runs now, even outside of the schedule
                DownloadQueue.Remove(this);
                BypassesQueue = true;
                ViewModel.IsQueued = false;
                pausedBySchedule = false;
                ViewModel.IsDownloadResumed = false;
                ViewModel.IsDownloadPaused = false;
                _ = CanUpdateByPieces ? UpdateByPieces() : DownloadGame(true);
            }
            else
            {
                if (StopPieces())
                {
                    ViewModel.IsDownloadPaused = true;
                    IsDownloadActive = false;
                    ViewModel.State = "Download Paused";
                    DownloadQueue.Advance();
                    return;
                }
                if (client == null)
                    return;

                ViewModel.IsDownloadPaused = true;
                client.Pause();
                IsDownloadActive = false;
                ViewModel.State = "Download Paused";
                DownloadQueue.Advance();
            }
        }
        public void PauseDownload()
        {
            if (IsDownloadActive && !ViewModel.IsDownloadPaused && StopPieces())
            {
                ViewModel.IsDownloadPaused = true;
                IsDownloadActive = false;
                ViewModel.State = "Download Paused";
                return;
            }
            if (client == null || ViewModel.IsDownloadPaused || !IsDownloadActive)
                return;

            ViewModel.IsDownloadPaused = true;
            client.Pause();
            IsDownloadActive = false;
            ViewModel.State = "Download Paused";
        }
        private void DownloadProgress(long totalFileSize, long currentBytesDownloaded, long totalBytesDownloaded, double? progressPercentage, long resumePosition)
        {
            Dispatcher.UIThread.Invoke(delegate
            {
                bool isResume = resumePosition != -1;
                if (isResume)
                {
                    ViewModel.IsDownloadResumed = true;
                }
                if (currentBytesDownloaded == 0)
                {
                    ViewModel.DownloadInfo = DownloadText.Line(totalBytesDownloaded, totalFileSize, 0);
                }
                else
                {
                    downloadSpeedCalc.UpdateSpeed(currentBytesDownloaded);
                    ViewModel.DownloadInfo = DownloadText.Line(totalBytesDownloaded, totalFileSize, downloadSpeedCalc.GetCurrentSpeed());
                }
                Bytes = new DownloadBytes(totalBytesDownloaded, totalFileSize, currentBytesDownloaded == 0 ? 0 : downloadSpeedCalc.GetCurrentSpeed());

                if (ViewModel.GameDownloadProgress == (int)progressPercentage)
                {
                    return;
                }
                ViewModel.GameDownloadProgress = (int)progressPercentage;
                if (ViewModel.GameDownloadProgress == 100)
                {
                    DownloadCompleted();
                }
                });
        }

        private void DownloadCompleted()
        {
            if (client == null)
                return;

            UpdateDataSizeUI();
            ViewModel.DownloadUIVisibility = false;
            IsDownloadActive = false;
            BypassesQueue = false;
            ViewModel.State = "Downloaded";
            DownloadQueue.Advance();
            uiBtnExtract.IsEnabled = true;
            ViewModel.InstallationStepperProgress = 0;
            try
            {
                if (File.Exists(Path.Combine(m_DownloadPath, "gamevault-metadata")))
                    File.Delete(Path.Combine(m_DownloadPath, "gamevault-metadata"));
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
            if (!Directory.Exists(ViewModel.InstallPath))
            {
                Directory.CreateDirectory(ViewModel.InstallPath);
            }
            MainWindowViewModel.Instance.Library.GetGameInstalls().AddSystemFileWatcher(ViewModel.InstallPath);

            if (!App.Instance.IsWindowActiveAndControlInFocus(MainControl.Downloads))
                ToastMessageHelper.CreateToastMessage(Loc.T("Download Complete"), ViewModel.Game.Title, Path.Combine(LoginManager.Instance.GetUserProfile().ImageCacheDir, "gbox", $"{ViewModel.Game.ID}.{ViewModel.Game.Metadata?.Cover?.ID}"));

            if (SettingsViewModel.Instance.AutoExtract || PlayWhenInstalled || IsUpdate)
            {
                Dispatcher.UIThread.Invoke((Action)async delegate
                {
                    uiBtnExtract.IsEnabled = false;
                    await Task.Delay(3000);
                    await Extract();
                    // Emptied by an extraction in place: nothing to extract again
                    uiBtnExtract.IsEnabled = ArchiveStillThere();
                });
            }
        }

        private void CancelDownload_Click(object sender, RoutedEventArgs e)
        {
            CancelDownload();
        }
        private void CancelExtraction_Click(object sender, RoutedEventArgs e)
        {
            extractionCancelled = true;
            sevenZipHelper.Cancel();
            try { inPlaceCancel?.Cancel(); }
            catch (ObjectDisposedException) { }// it just finished
        }

        /// <summary>A speed near zero once gave seconds no TimeSpan holds: the download failed on it.</summary>
        private async void DeleteFile_Click(object sender, RoutedEventArgs e)
        {
            await DeleteFile(confirm: true);
        }

        /// <summary>Waiting in the queue: "Delete all" (canceled and completed downloads) leaves it.</summary>
        public bool IsQueued() => ViewModel.IsQueued || DownloadQueue.IsWaiting(this);

        public async Task DeleteFile(bool confirm = true)
        {
            // Extracting or installing too: its folder is in use
            if (IsBusy())
            {
                MainWindowViewModel.Instance.AppBarText = Loc.T("Can not delete during the download, extraction, installing process");
                return;
            }

            bool doDelete = true;

            if (confirm)
            {
                MessageDialogResult result = await App.Instance.MainWindow.ShowMessageAsync(Loc.F("Are you sure you want to delete '{0}' ?", (ViewModel.Game == null ? Loc.T("this Game") : ViewModel.Game.Title)), "", MessageDialogStyle.AffirmativeAndNegative, new MetroDialogSettings() { AffirmativeButtonText = Loc.T("Yes"), NegativeButtonText = Loc.T("No") });

                doDelete = result == MessageDialogResult.Affirmative;
            }

            if (doDelete)
            {
                try
                {
                    downloadRetryTimer?.Stop();

                    // A big game takes a while to delete: not on the window's thread
                    string folder = m_DownloadPath;
                    await Task.Run(() =>
                    {
                        if (Directory.Exists(folder))
                            Directory.Delete(folder, true);
                    });

                    DownloadsViewModel.Instance.DownloadedGames.Remove(this);

                    //Delete Installation Directory if it is empty (Because GV should not create a filewatcher for it anymore)
                    if (Directory.Exists(ViewModel.InstallPath) && !Directory.EnumerateFileSystemEntries(ViewModel.InstallPath).Any())
                    {
                        Directory.Delete(ViewModel.InstallPath);
                    }
                }
                catch
                {
                    MainWindowViewModel.Instance.AppBarText = Loc.T("Can not delete during the download, extraction, installing process");
                }
            }
        }
        private void OpenDirectory_Click(object sender, RoutedEventArgs e)
        {
            if (Directory.Exists(m_DownloadPath))
                PlatformInfo.OpenFolder(m_DownloadPath);
        }

        private void GoToGame_Click(object sender, RoutedEventArgs e)
        {
            MainWindowViewModel.Instance.SetActiveControl(new GameViewUserControl(ViewModel.Game, LoginManager.Instance.IsLoggedIn()));
        }

        private void ExtractionProgress(object sender, SevenZipProgressEventArgs e)
        {
            try
            {
                ViewModel.GameExtractionProgress = e.PercentageDone;
                long totalBytesDownloaded = (Convert.ToInt64(ViewModel.Game.Size) / 100) * e.PercentageDone;
                downloadSpeedCalc.UpdateSpeed(totalBytesDownloaded);
                ViewModel.ExtractionInfo = DownloadText.Line(totalBytesDownloaded, Convert.ToInt64(ViewModel.Game.Size), downloadSpeedCalc.GetCurrentSpeed());
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private async void Extract_Click(object sender, RoutedEventArgs e)
        {
            await Extract();
        }
        private async Task<string> MountISO(string ISOPath)
        {
            if (OperatingSystem.IsLinux())
                return await MountISOLinux(ISOPath);

            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-ExecutionPolicy Bypass -NoProfile -Command \"$diskImage = Mount-DiskImage -ImagePath {PowerShellQuote(ISOPath)} -PassThru; ($diskImage | Get-Volume).DriveLetter\"",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            try
            {
                using (Process process = Process.Start(psi))
                {
                    await process.WaitForExitAsync();
                    string output = process.StandardOutput.ReadToEnd().Trim();
                    return string.IsNullOrEmpty(output) ? string.Empty : output + @":\";
                }
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return string.Empty;
            }
        }

        /// <summary>
        /// A PowerShell string of the path: a quote in a title ("Assassin's Creed") would end it, and the rest would run as
        /// commands. PowerShell also takes the typographic quotes (’) as quotes. Double quotes would end the -Command
        /// argument, they can not be in a Windows path.
        /// </summary>
        internal static string PowerShellQuote(string text)
        {
            var quoted = new System.Text.StringBuilder("'");
            foreach (char c in text)
            {
                quoted.Append(c);
                if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
                    quoted.Append(c);
            }
            return quoted.Append('\'').ToString();
        }

        /// <summary>
        /// Loop-mounts an ISO with udisks (no root needed on desktop systems) and returns the mount point.
        /// </summary>
        private static async Task<string> MountISOLinux(string isoPath)
        {
            try
            {
                string? udisksctl = PlatformInfo.FindInPath("udisksctl");
                if (udisksctl == null)
                    return string.Empty;

                string setup = await RunAndRead(udisksctl, "loop-setup", "--no-user-interaction", "-r", "-f", isoPath);
                // "Mapped file /path/game.iso as /dev/loop12."
                var loop = System.Text.RegularExpressions.Regex.Match(setup, @"/dev/loop\d+");
                if (!loop.Success)
                    return string.Empty;

                // udisks usually auto-mounts the loop device; mount it explicitly if it did not.
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    string? mountPoint = FindMountPoint(loop.Value);
                    if (mountPoint != null)
                        return mountPoint;
                    if (attempt == 2)
                    {
                        string mount = await RunAndRead(udisksctl, "mount", "--no-user-interaction", "-b", loop.Value);
                        var path = System.Text.RegularExpressions.Regex.Match(mount, @" at (.+?)\.?$", System.Text.RegularExpressions.RegexOptions.Multiline);
                        if (path.Success && Directory.Exists(path.Groups[1].Value.Trim()))
                            return path.Groups[1].Value.Trim();
                    }
                    await Task.Delay(300);
                }
            }
            catch (Exception ex) { Log.Ignored(ex); }
            return string.Empty;
        }

        private static string? FindMountPoint(string device)
        {
            foreach (string line in File.ReadAllLines("/proc/mounts"))
            {
                string[] parts = line.Split(' ');
                if (parts.Length > 1 && parts[0] == device)
                    return parts[1].Replace("\\040", " ");
            }
            return null;
        }

        private static async Task<string> RunAndRead(string program, params string[] args)
        {
            var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string arg in args)
                info.ArgumentList.Add(arg);
            using Process process = Process.Start(info)!;
            string output = await process.StandardOutput.ReadToEndAsync();
            output += await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return output;
        }

        private static bool IsTarArchive(string fileName)
        {
            string name = fileName.ToLowerInvariant();
            return name.EndsWith(".tar") || name.EndsWith(".tar.gz") || name.EndsWith(".tgz") || name.EndsWith(".tar.xz") || name.EndsWith(".txz")
                || name.EndsWith(".tar.bz2") || name.EndsWith(".tbz2") || name.EndsWith(".tar.zst");
        }

        /// <summary>
        /// Linux games usually come as tarballs; tar keeps the executable bits that 7-Zip would drop.
        /// </summary>
        private static async Task<(int ExitCode, string Error)> ExtractTar(string archive, string outputDir)
        {
            Directory.CreateDirectory(outputDir);
            var info = new ProcessStartInfo("tar") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (string arg in new[] { "-xf", archive, "-C", outputDir })
                info.ArgumentList.Add(arg);
            using Process process = Process.Start(info)!;
            ProcessShepherd.Instance.AddProcess(process);
            string error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            ProcessShepherd.Instance.RemoveProcess(process);
            return (process.ExitCode, error);
        }

        /// <summary>Free bytes on the disk of a folder, null when unknown.</summary>
        internal static Func<string, long?> FreeSpace = directory => PlatformInfo.GetDriveForPath(directory)?.AvailableFreeSpace;

        private async Task Extract()
        {
            if (!Directory.Exists(m_DownloadPath))
            {
                ViewModel.State = "Download path not found";
                MainWindowViewModel.Instance.AppBarText = Loc.T("Please report this issue on our Discord server or create a GitHub issue.");
                return;
            }
            DirectoryInfo dirInf = new DirectoryInfo(m_DownloadPath);
            FileInfo[] files = dirInf.GetFiles().Where(f => ViewModel.SupportedArchives.Contains(f.Extension.ToLower())).ToArray();
            if (files.Length <= 0)
            {
                ViewModel.State = "No archive found";
                return;
            }
            uiBtnInstall.IsEnabled = false;

            //Mount ISO if possible
            if (SettingsViewModel.Instance.MountIso && Path.GetExtension(Path.Combine(m_DownloadPath, files[0].Name)).Equals(".iso", StringComparison.OrdinalIgnoreCase))
            {
                uiBtnExtract.IsEnabled = false;
                mountedDrive = await MountISO(Path.Combine(m_DownloadPath, files[0].Name));
                if (Directory.Exists(mountedDrive))
                {
                    ViewModel.State = Loc.F("ISO mounted at {0}", mountedDrive);
                    ViewModel.InstallationStepperProgress = 1;
                    uiBtnExtract.IsEnabled = true;
                    uiBtnInstall.IsEnabled = true;
                    return;
                }
                ViewModel.State = "Failed to Mount ISO";
                uiBtnExtract.IsEnabled = true;
                return;
            }
            //

            ViewModel.ExtractionUIVisibility = false;
            ViewModel.State = "Extracting...";
            ViewModel.ExtractionUIVisibility = true;
            downloadSpeedCalc = new DownloadSpeedCalculator();//Reuse download speed calculator as extraction speed calculator and set new instance to reset it
            sevenZipHelper.Process -= ExtractionProgress;// once, also after a re-extraction
            sevenZipHelper.Process += ExtractionProgress;
            startTime = DateTime.Now;
            int result;
            string extractionError = "";
            string archive = Path.Combine(m_DownloadPath, files[0].Name);
            string extractDirectory = Path.Combine(m_DownloadPath, "Extract");
            string? hatchZip = ToolLocator.HatchZip();
            // Partly emptied already by an extraction in place that stopped: only HatchZip finishes it
            bool resumeInPlace = HatchZip.IsStarted(archive);
            if (resumeInPlace && hatchZip == null)
            {
                ViewModel.State = "HatchZip, which continues this extraction, is missing: download the game again";
                Log.Info($"{ViewModel.Game?.Title}: {ViewModel.State}");
                ViewModel.ExtractionUIVisibility = false;
                return;
            }
            bool useTar = !resumeInPlace && !OperatingSystem.IsWindows() && IsTarArchive(files[0].Name) && PlatformInfo.FindInPath("tar") != null;
            bool isEncrypted = !useTar && !resumeInPlace && await sevenZipHelper.IsArchiveEncrypted(archive);
            // Told now rather than when the disk is full, after a long extraction which is thrown away
            long needed = sevenZipHelper.ExtractedSize - (Directory.Exists(extractDirectory) ? StorageCleanup.DirectorySize(extractDirectory) : 0);
            long? freeSpace = FreeSpace(m_DownloadPath);
            bool sevenZipFits = !(freeSpace is long room && room < needed);
            // A locked archive that hides its list of files gives 7-Zip no size: HatchZip, given the password, tells
            bool sizeUnknown = !useTar && !resumeInPlace && sevenZipHelper.ExtractedSize == 0;
            // What a tar holds is known once it is read: its archive at least
            bool mayBeShort = !sevenZipFits || sizeUnknown || (useTar && freeSpace is long tarRoom && tarRoom < files[0].Length);
            bool extractedInPlace = false;
            string? inPlacePassword = null;
            if (hatchZip != null && (resumeInPlace || (HatchZip.CanExtract(files[0].Name) && (SettingsViewModel.Instance.ExtractInPlace || mayBeShort))))
            {
                InPlacePlan plan = await PlanInPlaceAsync(hatchZip, archive, extractDirectory, resumeInPlace, sizeUnknown ? null : sevenZipFits);
                inPlacePassword = plan.Password;
                switch (plan.Choice)
                {
                    case InPlaceChoice.Use:
                        if (!await ExtractInPlaceAsync(hatchZip, archive, extractDirectory, plan.Password, resumeInPlace, files))
                            return;
                        extractedInPlace = true;
                        break;
                    case InPlaceChoice.WrongPassword:
                        ViewModel.State = "Error: Wrong password";
                        ViewModel.ExtractionUIVisibility = false;
                        return;
                    case InPlaceChoice.Damaged:
                        if (DownloadAgainAfterDamage(files, plan.Reason ?? ""))
                            return;
                        break;// 7-Zip tells what it finds
                    case InPlaceChoice.NoSpace:
                        (needed, freeSpace, sevenZipFits) = (plan.Needed, plan.Free, false);
                        break;
                }
            }
            if (!extractedInPlace && !sevenZipFits && freeSpace is long free)
            {
                ViewModel.State = Loc.F("Not enough space to extract: {0} needed, {1} free. Free some space, then extract again.", gamevault.Converter.GameSizeConverter.Text(needed), gamevault.Converter.GameSizeConverter.Text(free));
                Log.Info($"{ViewModel.Game?.Title}: {ViewModel.State}");
                ViewModel.ExtractionUIVisibility = false;
                if (!App.Instance.IsWindowActiveAndControlInFocus(MainControl.Downloads))
                    ToastMessageHelper.CreateToastMessage(Loc.T("Extraction Failed"), ViewModel.Game.Title, Path.Combine(LoginManager.Instance.GetUserProfile().ImageCacheDir, "gbox", $"{ViewModel.Game?.ID}.{ViewModel.Game?.Metadata?.Cover?.ID}"));
                return;
            }
            if (extractedInPlace)
            {
                result = 0;
            }
            else if (useTar)
            {
                ViewModel.ExtractionInfo = Loc.T("Extracting archive...");
                (result, extractionError) = await ExtractTar(Path.Combine(m_DownloadPath, files[0].Name), Path.Combine(m_DownloadPath, "Extract"));
                ViewModel.GameExtractionProgress = 100;
            }
            else if (isEncrypted)
            {
                // The game's own password (its page), then the one of the settings; asked only when none opens it
                const int WrongPassword = 69;
                result = WrongPassword;
                // The one HatchZip found first (the archive was too big for it to empty): not asked twice
                List<string> passwords = await KnownPasswordsAsync();
                if (inPlacePassword != null)
                    passwords.Insert(0, inPlacePassword);
                foreach (string known in passwords.Distinct())
                {
                    result = await sevenZipHelper.ExtractArchive(Path.Combine(m_DownloadPath, files[0].Name), Path.Combine(m_DownloadPath, "Extract"), known);
                    if (result != WrongPassword)
                        break;
                }
                if (result == WrongPassword)
                {
                    string extractionPassword = await App.Instance.MainWindow.ShowInputAsync("Extraction", Loc.T("This archive requires a password to extract"));
                    result = await sevenZipHelper.ExtractArchive(Path.Combine(m_DownloadPath, files[0].Name), Path.Combine(m_DownloadPath, "Extract"), extractionPassword);
                }
            }
            else
            {
                result = await sevenZipHelper.ExtractArchive(Path.Combine(m_DownloadPath, files[0].Name), Path.Combine(m_DownloadPath, "Extract"));
            }
            // Before the disc images are opened: they change what the folder holds
            if (result == 0 && !useTar && !await KeepsTheFilesTheAntivirusTookAsync(extractDirectory))
                return;
            if (result == 0)
                result = await OpenDiscImages(extractDirectory);
            if (result == 0)
            {
                GuessUndetectedType();
                if (!File.Exists(Path.Combine(m_DownloadPath, "Extract", "gamevault-metadata")))
                {
                    File.Create(Path.Combine(m_DownloadPath, "Extract", "gamevault-metadata")).Close();
                }
                Preferences.Set(AppConfigKey.ExtractionFinished, "1", Path.Combine(m_DownloadPath, "Extract", "gamevault-metadata"));
                ViewModel.State = "Extracted";
                uiBtnExtract.Text = Loc.T("Re-Extract");
                // Emptied by the extraction: nothing to extract again
                uiBtnExtract.IsEnabled = ArchiveStillThere();

                ViewModel.InstallationStepperProgress = 1;
                ViewModel.ExtractionUIVisibility = false;

                if (!App.Instance.IsWindowActiveAndControlInFocus(MainControl.Downloads))
                    ToastMessageHelper.CreateToastMessage(Loc.T("Extraction Complete"), ViewModel.Game.Title, Path.Combine(LoginManager.Instance.GetUserProfile().ImageCacheDir, "gbox", $"{ViewModel.Game?.ID}.{ViewModel.Game?.Metadata?.Cover?.ID}"));

                bool portable = ViewModel.Game?.Type == GameType.WINDOWS_PORTABLE || ViewModel.Game?.Type == GameType.LINUX_PORTABLE;
                if (IsUpdate)
                {
                    await Task.Delay(1000);//the extraction stream is closed
                    await ApplyUpdate();
                }
                else if (portable && (SettingsViewModel.Instance.AutoInstallPortable || PlayWhenInstalled))
                {
                    await Task.Delay(1000);//Just to be sure the extraction stream is closed and the files are ready to copy
                    await Install();
                }
                else if (PlayWhenInstalled && ViewModel.Game?.Type == GameType.WINDOWS_SETUP)
                {
                    uiBtnInstall.IsEnabled = true;
                    await InstallSetupForPlay();
                }
                else
                {
                    uiBtnInstall.IsEnabled = true;
                }

                UpdateDataSizeUI();
            }
            else
            {
                if (Directory.Exists(Path.Combine(m_DownloadPath, "Extract")))
                {
                    try
                    {
                        Directory.Delete(Path.Combine(m_DownloadPath, "Extract"), true);
                    }
                    catch (Exception ignored) { Log.Ignored(ignored); }
                }
                if (extractionCancelled)
                {
                    extractionCancelled = false;
                    ViewModel.State = "Extraction cancelled";
                }
                else if (result == 69)
                {
                    ViewModel.State = "Error: Wrong password";
                }
                else if (GameVault.Core.Downloads.ArchiveErrors.IsDamaged(useTar ? extractionError : sevenZipHelper.LastError)
                    && DownloadAgainAfterDamage(files, useTar ? extractionError : sevenZipHelper.LastError))
                {
                    return;
                }
                else
                {
                    string failure = useTar ? extractionError : sevenZipHelper.LastError;
                    Log.Info($"The extraction of {ViewModel.Game?.Title} failed ({result}): {failure.Trim()}");
                    ViewModel.State = GameVault.Core.Downloads.ArchiveErrors.IsDiskFull(failure)
                        ? "The disk is full: free some space, then extract again."
                        : "Something went wrong during extraction";
                    if (!App.Instance.IsWindowActiveAndControlInFocus(MainControl.Downloads))
                        ToastMessageHelper.CreateToastMessage(Loc.T("Extraction Failed"), ViewModel.Game.Title, Path.Combine(LoginManager.Instance.GetUserProfile().ImageCacheDir, "gbox", $"{ViewModel.Game?.ID}.{ViewModel.Game?.Metadata?.Cover?.ID}"));
                }
                ViewModel.ExtractionUIVisibility = false;
            }
        }
        /// <summary>Damaged on the way or on the disk: one new download, then extraction, installation... as before.</summary>
        private bool DownloadAgainAfterDamage(FileInfo[] files, string reason)
        {
            if (downloadedAgainAfterDamage)
                return false;
            downloadedAgainAfterDamage = true;
            Log.Info($"The archive of {ViewModel.Game?.Title} is damaged, downloading it again: {reason.Trim()}");
            ViewModel.ExtractionUIVisibility = false;
            MainWindowViewModel.Instance.AppBarText = Loc.F("The archive of '{0}' is damaged, it is downloaded again", ViewModel.Game?.Title);
            try
            {
                foreach (FileInfo damaged in files)
                {
                    damaged.Delete();
                    HatchZip.ForgetProgress(damaged.FullName);
                }
                File.Delete(Path.Combine(m_DownloadPath, "gamevault-metadata"));
                if (Directory.Exists(Path.Combine(m_DownloadPath, "Extract")))
                    Directory.Delete(Path.Combine(m_DownloadPath, "Extract"), true);
            }
            catch (Exception ex) { Log.Ignored(ex); }
            DownloadQueue.Enqueue(this, atFront: true);
            return true;
        }

        /// <summary>The downloaded archive is still in the download folder (an extraction in place empties it).</summary>
        private bool ArchiveStillThere() => Directory.Exists(m_DownloadPath)
            && new DirectoryInfo(m_DownloadPath).GetFiles().Any(f => ViewModel.SupportedArchives.Contains(f.Extension.ToLower()));

        /// <summary>An extraction in place stopped halfway: its archive is partly emptied, only it can finish.</summary>
        private bool InPlaceExtractionStopped() => Directory.Exists(m_DownloadPath) && Directory.GetFiles(m_DownloadPath, "*.hatchzip").Length > 0;

        private enum InPlaceChoice { Use, SevenZip, WrongPassword, Damaged, NoSpace }
        private sealed record InPlacePlan(InPlaceChoice Choice, string? Password, long Needed = 0, long Free = 0, string? Reason = null);

        /// <summary>
        /// Whether the archive is emptied as it is extracted (HatchZip): when it fits that way and 7-Zip would not, or
        /// always if the settings say so. The password is found first (HatchZip needs it to read a locked archive).
        /// <paramref name="sevenZipFits"/> null: 7-Zip could not tell the size, HatchZip's plan says if both copies fit.
        /// </summary>
        private async Task<InPlacePlan> PlanInPlaceAsync(string hatchZip, string archive, string output, bool resuming, bool? sevenZipFits)
        {
            HatchZip.Check check;
            string? password = null;
            try
            {
                check = await HatchZip.CheckAsync(hatchZip, archive, output, null);
                if (check.ExitCode == HatchZip.WrongPassword)
                {
                    foreach (string known in await KnownPasswordsAsync())
                    {
                        check = await HatchZip.CheckAsync(hatchZip, archive, output, known);
                        if (check.ExitCode != HatchZip.WrongPassword)
                        {
                            password = known;
                            break;
                        }
                    }
                    if (check.ExitCode == HatchZip.WrongPassword
                        && await App.Instance.MainWindow.ShowInputAsync("Extraction", Loc.T("This archive requires a password to extract")) is { Length: > 0 } asked)
                    {
                        check = await HatchZip.CheckAsync(hatchZip, archive, output, asked);
                        password = asked;
                    }
                    if (check.ExitCode == HatchZip.WrongPassword)
                        return new InPlacePlan(InPlaceChoice.WrongPassword, null);
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                Log.Info($"HatchZip could not read the archive of {ViewModel.Game?.Title}: {ex.Message}");
                // Started: it says what is wrong when it continues
                return new InPlacePlan(resuming ? InPlaceChoice.Use : InPlaceChoice.SevenZip, null);
            }
            if (resuming)
                return new InPlacePlan(InPlaceChoice.Use, password);
            if (check.ExitCode == HatchZip.Damaged)
                return new InPlacePlan(InPlaceChoice.Damaged, password, Reason: check.Error);
            if (check.Plan is not HatchZip.SpacePlan plan)
            {
                Log.Info($"HatchZip can not empty the archive of {ViewModel.Game?.Title} ({check.ExitCode}): {check.Error}");
                return new InPlacePlan(InPlaceChoice.SevenZip, password);
            }
            bool roomForBoth = sevenZipFits ?? plan.FitsWithArchiveKept;
            // Room for the archive and the game: 7-Zip as before, unless the settings ask for this
            if (roomForBoth && !SettingsViewModel.Instance.ExtractInPlace)
                return new InPlacePlan(InPlaceChoice.SevenZip, password);
            if (plan.FitsInPlace)
                return new InPlacePlan(InPlaceChoice.Use, password);
            if (plan.InPlaceRefusal != null || roomForBoth)
            {
                if (plan.InPlaceRefusal != null)
                    Log.Info($"The archive of {ViewModel.Game?.Title} can not be emptied as it is extracted: {plan.InPlaceRefusal}");
                return new InPlacePlan(InPlaceChoice.SevenZip, password);
            }
            return new InPlacePlan(InPlaceChoice.NoSpace, password, (plan.InPlaceNeededBytes ?? plan.NeededBytes) + plan.ReservedBytes, plan.AvailableBytes);
        }

        private CancellationTokenSource? inPlaceCancel;

        /// <summary>
        /// HatchZip extracts the archive while it empties it. Stopped (cancelled, the client closed, the PC turned off),
        /// what is done stays done and Extract continues from there. False: it did not finish, the state says why.
        /// </summary>
        private async Task<bool> ExtractInPlaceAsync(string hatchZip, string archive, string extractDirectory, string? password, bool resuming, FileInfo[] files)
        {
            // Cancel pressed while the archive was read
            if (extractionCancelled)
            {
                extractionCancelled = false;
                ViewModel.State = resuming ? "Extraction paused" : "Extraction cancelled";
                ViewModel.ExtractionUIVisibility = false;
                return false;
            }
            // A new extraction: what an older one left is replaced anyway (--replace moves what can not be deleted)
            if (!resuming && Directory.Exists(extractDirectory))
            {
                try { Directory.Delete(extractDirectory, true); }
                catch (Exception ex) { Log.Ignored(ex); }
            }
            ViewModel.ExtractionInfo = Loc.T(resuming ? "Continuing the extraction..." : "Extracting archive...");
            Log.Info($"{ViewModel.Game?.Title}: {(resuming ? "the extraction in place continues" : "extracted in place, the archive is emptied as it goes")}");
            HatchZip.Result outcome;
            using (var cancel = new CancellationTokenSource())
            {
                inPlaceCancel = cancel;
                try
                {
                    outcome = await HatchZip.ExtractAsync(hatchZip, archive, extractDirectory, password, InPlaceProgress,
                        ProcessShepherd.Instance.AddProcess, ProcessShepherd.Instance.RemoveProcess, cancel.Token);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
                {
                    outcome = new HatchZip.Result(HatchZip.Failed, null, ex.Message, HatchZip.IsStarted(archive), false, null, null, "");
                }
                finally { inPlaceCancel = null; }
            }
            extractionCancelled = false;
            if (outcome.Succeeded)
            {
                ViewModel.GameExtractionProgress = 100;
                return true;
            }
            bool saved = outcome.ProgressSaved || HatchZip.IsStarted(archive);
            Log.Info($"The extraction in place of {ViewModel.Game?.Title} stopped ({outcome.ExitCode} {outcome.Kind}{(outcome.Cancelled ? ", cancelled" : "")}, "
                + $"{(saved ? "what is done is kept" : "nothing done")}): {outcome.Message} {outcome.Errors.Trim()}");
            if (outcome.ExitCode == HatchZip.Damaged && !outcome.Cancelled && DownloadAgainAfterDamage(files, outcome.Message ?? outcome.Errors))
                return false;
            if (!saved && Directory.Exists(extractDirectory))
            {
                try { Directory.Delete(extractDirectory, true); }
                catch (Exception ex) { Log.Ignored(ex); }
            }
            ViewModel.State = outcome.Cancelled ? (saved ? "Extraction paused" : "Extraction cancelled")
                : outcome.ExitCode == HatchZip.NoSpace
                    ? Loc.F("Not enough space to extract: {0} needed, {1} free. Free some space, then extract again.",
                        gamevault.Converter.GameSizeConverter.Text((outcome.NeededBytes ?? 0) + HatchZip.Reserve), gamevault.Converter.GameSizeConverter.Text(outcome.AvailableBytes ?? 0))
                : outcome.ExitCode == HatchZip.WrongPassword ? "Error: Wrong password"
                : "Something went wrong during extraction";
            if (saved)
                uiBtnExtract.Text = Loc.T("Continue extraction");
            ViewModel.ExtractionUIVisibility = false;
            if (!outcome.Cancelled && !App.Instance.IsWindowActiveAndControlInFocus(MainControl.Downloads))
                ToastMessageHelper.CreateToastMessage(Loc.T("Extraction Failed"), ViewModel.Game.Title, Path.Combine(LoginManager.Instance.GetUserProfile().ImageCacheDir, "gbox", $"{ViewModel.Game?.ID}.{ViewModel.Game?.Metadata?.Cover?.ID}"));
            return false;
        }

        private void InPlaceProgress(long done, long total)
        {
            ViewModel.GameExtractionProgress = (int)Math.Clamp(done * 100 / total, 0, 100);
            downloadSpeedCalc.UpdateSpeed(done);
            ViewModel.ExtractionInfo = DownloadText.Line(done, total, downloadSpeedCalc.GetCurrentSpeed());
        }

        private async void OpenInstallOptions_Click(object? sender, RoutedEventArgs e)
        {
            await OpenExtractedDiscImages();
            uiInstallOptions.IsVisible = true;
            LoadSetupExecutables();
            FindCrack();
        }
        private void InstallOptionCancel_Click(object sender, RoutedEventArgs e)
        {
            uiInstallOptions.IsVisible = false;
        }
        /// <summary>
        /// Removes the installation folder when the setup left nothing in it but GameVault's own settings file.
        /// </summary>
        private async Task<bool> RemoveEmptyInstallationAsync()
        {
            // Some installers hand over to a child process and exit at once
            await Task.Delay(2000);
            try
            {
                if (!Directory.Exists(ViewModel.InstallPath))
                    return false;
                bool empty = Directory.EnumerateFileSystemEntries(ViewModel.InstallPath)
                    .All(entry => Path.GetFileName(entry) == "gamevault-exec" && File.Exists(entry));
                if (empty)
                    Directory.Delete(ViewModel.InstallPath, true);
                return empty;
            }
            catch (Exception ex) { Log.Ignored(ex); return false; }
        }

        private void LoadSetupExecutables()
        {
            string targedDir = (SettingsViewModel.Instance.MountIso && Directory.Exists(mountedDrive)) ? mountedDrive : Path.Combine(m_DownloadPath, "Extract");
            if (Directory.Exists(targedDir))
            {
                Dictionary<string, string> allExecutables = new Dictionary<string, string>();
                // One walk of the folder, not one per type (a game of 30k files froze the window): grouped by type as before
                var types = Globals.SupportedExecutables.Select((type, index) => (type, index)).ToDictionary(t => "." + t.type, t => t.index, StringComparer.OrdinalIgnoreCase);
                var found = Directory.EnumerateFiles(targedDir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                    .Where(f => types.ContainsKey(Path.GetExtension(f)))
                    .OrderBy(f => types[Path.GetExtension(f)]);
                {
                    foreach (string entry in found)
                    {
                        string keyToAdd = Path.GetFileName(entry);
                        if (!allExecutables.ContainsKey(keyToAdd))
                        {
                            allExecutables.Add(keyToAdd, entry);
                        }
                        else
                        {
                            allExecutables.Add(entry.Replace(targedDir, ""), entry); ;
                        }
                    }
                }
                uiCbSetupExecutable.ItemsSource = allExecutables;
                if (!string.IsNullOrWhiteSpace(ViewModel.Game?.Metadata?.InstallerExecutable))
                {
                    string wanted = ViewModel.Game?.Metadata?.InstallerExecutable.Replace('\\', '/') ?? "";
                    var candidates = allExecutables.Select((kv, index) => new { kv.Key, kv.Value, Index = index }).ToList();
                    var entry = candidates.FirstOrDefault(kv => kv.Value.Replace('\\', '/').EndsWith("/" + wanted.TrimStart('/'), StringComparison.OrdinalIgnoreCase))
                        ?? candidates.FirstOrDefault(kv => kv.Value.Replace('\\', '/').Contains(wanted, StringComparison.OrdinalIgnoreCase));
                    if (entry != null)
                        uiCbSetupExecutable.SelectedIndex = entry.Index;
                }
                // The one that looks like the installer ("setup.exe"), else the only one
                else if (GameVault.Core.Library.DiscImages.Setup(allExecutables.Values) is string setup)
                {
                    uiCbSetupExecutable.SelectedIndex = allExecutables.Values.ToList().IndexOf(setup);
                }
                else if (allExecutables.Count == 1)
                {
                    uiCbSetupExecutable.SelectedIndex = 0;
                }
            }
            else
            {
                uiCbSetupExecutable.ItemsSource = null;
            }
        }
        private async void Install_Click(object s, RoutedEventArgs e)
        {
            await Install();
        }
        private async Task Install()
        {
            if (!IsUpdate && InstallViewModel.Instance.InstalledGames.Any(game => game.Key.ID == ViewModel.Game.ID))
            {
                MessageDialogResult result = await App.Instance.MainWindow.ShowMessageAsync(Loc.F("The Game {0} is already installed at \n'{1}'", ViewModel.Game.Title, InstallViewModel.Instance.InstalledGames.First(game => game.Key.ID == ViewModel.Game.ID).Value) +
                       Loc.T("\nWarning: Overwriting an existing installation with a new one may cause data corruption."), "",
                       MessageDialogStyle.AffirmativeAndNegative, new MetroDialogSettings() { AffirmativeButtonText = Loc.T("Continue"), NegativeButtonText = Loc.T("Cancel") });

                if (result == MessageDialogResult.Negative)
                    return;
            }
            string targedDir = (SettingsViewModel.Instance.MountIso && Directory.Exists(mountedDrive)) ? mountedDrive : Path.Combine(m_DownloadPath, "Extract");
            bool crack = CrackWanted();
            // Its original files put back by the player: an update does not apply the crack again
            bool crackRemoved = GameVault.Core.Library.CrackFolder.Read(ViewModel.InstallPath) is { Applied: false };
            uiCrackManual.IsVisible = false;

            uiBtnInstallPortable.IsEnabled = false;
            uiBtnInstallSetup.IsEnabled = false;
            uiBtnExtract.IsEnabled = false;
            try
            {
                if (!Directory.Exists(ViewModel.InstallPath))//make sure install path exists with file watcher attached
                {
                    Directory.CreateDirectory(ViewModel.InstallPath);
                }
                MainWindowViewModel.Instance.Library.GetGameInstalls().AddSystemFileWatcher(ViewModel.InstallPath);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
            if (ViewModel.Game.Type == GameType.WINDOWS_PORTABLE || ViewModel.Game.Type == GameType.LINUX_PORTABLE)
            {
                bool error = false;
                uiProgressRingInstall.IsActive = true;
                await Task.Run(() =>
                {
                    try
                    {
                        if (!Directory.Exists(ViewModel.InstallPath))
                        {
                            Directory.CreateDirectory(ViewModel.InstallPath);
                        }
                        else if (Directory.Exists(Path.Combine(ViewModel.InstallPath, "Files")))
                        {
                            Directory.Delete(Path.Combine(ViewModel.InstallPath, "Files"), true);
                        }
                        if (Path.GetPathRoot(targedDir) == targedDir)
                        {
                            MoveFromRootPath(targedDir, Path.Combine(ViewModel.InstallPath, "Files"));
                        }
                        else
                        {
                            Directory.Move(targedDir, Path.Combine(ViewModel.InstallPath, "Files"));
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, $"Installing {ViewModel.Game?.Title} into {ViewModel.InstallPath}");
                        error = true;
                    }
                });
                uiBtnInstall.IsEnabled = false;
                uiProgressRingInstall.IsActive = false;

                uiBtnInstallPortable.IsEnabled = true;
                uiBtnInstallSetup.IsEnabled = true;

                ViewModel.State = "Downloaded";
                uiBtnExtract.Text = Loc.T("Extract");
                if (error)
                {
                    MainWindowViewModel.Instance.AppBarText = Loc.T("Something wen't wrong during installation");
                    // Not recorded as installed: an update stays offered, and the cause is in the log
                    PlayWhenInstalled = false;
                    uiBtnExtract.IsEnabled = true;
                    return;
                }
                else
                {
                    MainWindowViewModel.Instance.AppBarText = Loc.F("Successfully installed '{0}'", ViewModel.Game.Title);
                    ViewModel.InstallationStepperProgress = 2;
                    ViewModel.State = "Installed";
                    // Registered now, not only when the folder's watcher sees it (it may never)
                    await MainWindowViewModel.Instance.Library.GetGameInstalls().RegisterInstallationAsync(ViewModel.InstallPath, ViewModel.Game);
                    // The crack moved with the files: kept apart, not one of the game's files
                    crack = crack && await KeepCrackAsync(Path.Combine(ViewModel.InstallPath, "Files", crackFolder!), takeOut: true);
                    // The files of this version: an update replaces them and keeps everything else (saves)
                    try { GameVault.Core.Library.InstallManifest.Write(ViewModel.InstallPath, GameVault.Core.Library.InstallManifest.List(Path.Combine(ViewModel.InstallPath, "Files"))); }
                    catch (Exception ex) { Log.Ignored(ex); }
                    if (crack)
                        await ApplyCrackAsync(fresh: true);
                    else
                        DropCrack();

                    //Auto delete files of portable games after successful installation
                    if (SettingsViewModel.Instance.AutoDeletePortableGameFiles)
                    {
                        await DeleteFile(false);
                    }
                }
            }
            else if (ViewModel.Game.Type == GameType.WINDOWS_SETUP)
            {
                string setupEexecutable = string.Empty;
                if (!Directory.Exists(targedDir))
                    return;
                uiProgressRingInstall.IsActive = true;
                setupEexecutable = ((KeyValuePair<string, string>)uiCbSetupExecutable.SelectedItem!).Value;
                if (File.Exists(setupEexecutable))
                {
                    if (OperatingSystem.IsLinux())
                    {
                        Directory.CreateDirectory(ViewModel.InstallPath);
                        try { await GameFixes.PrepareAsync(ViewModel.InstallPath, ViewModel.Game?.Metadata?.Title ?? ViewModel.Game?.Title, status => MainWindowViewModel.Instance.AppBarText = status); }
                        catch (Exception ex) { MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex); }
                    }
                    Process setupProcess = null;
                    try
                    {
                        setupProcess = ProcessHelper.StartApp(setupEexecutable, ViewModel.Game?.Metadata?.InstallerParameters?.Replace("%INSTALLDIR%", ViewModel.InstallerInstallPath), installationDirectory: ViewModel.InstallPath);
                    }
                    catch (Exception ex) when (!OperatingSystem.IsWindows())
                    {
                        MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex);
                        uiProgressRingInstall.IsActive = false;
                        return;
                    }
                    catch
                    {
                        try
                        {
                            setupProcess = ProcessHelper.StartApp(setupEexecutable, ViewModel.Game?.Metadata?.InstallerParameters?.Replace("%INSTALLDIR%", ViewModel.InstallerInstallPath), true, ViewModel.InstallPath);
                        }
                        catch
                        {
                            MainWindowViewModel.Instance.AppBarText = Loc.F("Can not execute '{0}'", setupEexecutable);
                        }
                    }
                    if (setupProcess != null)
                    {
                        await setupProcess.WaitForExitAsync();
                        if (IsUpdate && setupProcess.ExitCode != 0)
                        {
                            // The previous version stays installed and recorded
                            MainWindowViewModel.Instance.AppBarText = Loc.F("The installer of '{0}' failed (exit code {1}), the game was not updated", ViewModel.Game?.Title, setupProcess.ExitCode);
                            uiBtnInstallPortable.IsEnabled = true;
                            uiBtnInstallSetup.IsEnabled = true;
                            uiProgressRingInstall.IsActive = false;
                            uiBtnExtract.IsEnabled = true;
                            return;
                        }
                        if (await RemoveEmptyInstallationAsync())
                        {
                            // Cancelled, failed, or installed somewhere else: an empty folder must not count as installed
                            PlayWhenInstalled = false;
                            MainWindowViewModel.Instance.AppBarText = Loc.F("The installer of '{0}' finished without installing anything into '{1}'", ViewModel.Game?.Title, ViewModel.InstallerInstallPath);
                            uiBtnInstallPortable.IsEnabled = true;
                            uiBtnInstallSetup.IsEnabled = true;
                            uiProgressRingInstall.IsActive = false;
                            uiBtnExtract.IsEnabled = true;
                            return;
                        }
                        ViewModel.InstallationStepperProgress = 2;
                        await MainWindowViewModel.Instance.Library.GetGameInstalls().RegisterInstallationAsync(ViewModel.InstallPath, ViewModel.Game);
                        if (InstallViewModel.Instance.InstalledGames.Any(g => g.Key.ID == ViewModel.Game.ID))
                        {
                            ViewModel.InstallationStepperProgress = 2;
                            ViewModel.State = "Installed";
                        }
                        // The release's crack, else the one applied before when this installed an update over the game
                        // The release's crack unchecked: the one applied before goes too (the installer put the game's files back)
                        if (crack)
                        {
                            if (await KeepCrackAsync(Path.Combine(targedDir, crackFolder!), takeOut: false))
                                await ApplyCrackAsync(fresh: !IsUpdate || !crackRemoved);
                        }
                        else if (crackFolder == null)
                            await ApplyCrackAsync(fresh: false);
                        else
                            await RestoreCrackAsync();
                    }
                }
                else
                {
                    MainWindowViewModel.Instance.AppBarText = Loc.F("Could not find executable '{0}'", setupEexecutable);
                }
                uiBtnInstallPortable.IsEnabled = true;
                uiBtnInstallSetup.IsEnabled = true;
            }
            uiInstallOptions.IsVisible = false;
            uiProgressRingInstall.IsActive = false;
            uiBtnExtract.IsEnabled = true;
            try
            {
                if (Directory.Exists(ViewModel.InstallPath))
                    InstalledGameState.Record(ViewModel.InstallPath, ViewModel.Game);
                if (IsUpdate && Directory.Exists(ViewModel.InstallPath))
                {
                    // A setup update installed over the existing installation
                    IsUpdate = false;
                    InstallViewModel.Instance.ReplaceInstalledGame(ViewModel.Game);
                }
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
            //Save forced install type for uninstallation
            if (isGameTypeForced && Directory.Exists(ViewModel.InstallPath) && ViewModel?.Game?.Type != null)
            {
                try
                {
                    Preferences.Set(AppConfigKey.ForcedInstallationType, ViewModel?.Game?.Type, Path.Combine(ViewModel.InstallPath, "gamevault-exec"));
                }
                catch (Exception ignored) { Log.Ignored(ignored); }
            }
            //Set default launch parameter if available
            if (!string.IsNullOrWhiteSpace(ViewModel.Game?.Metadata?.LaunchParameters) && Directory.Exists(ViewModel.InstallPath))
            {
                try
                {
                    Preferences.Set(AppConfigKey.LaunchParameter, ViewModel.Game?.Metadata?.LaunchParameters, Path.Combine(ViewModel.InstallPath, "gamevault-exec"));
                }
                catch (Exception ignored) { Log.Ignored(ignored); }
            }
            ApplyLaunchExecutableFromMetadata();

            await StartGameIfRequested();
            if (ViewModel.CreateShortcut == true)
            {
                await Task.Delay(1000);
                var game = InstallViewModel.Instance.InstalledGames.Where(g => g.Key.ID == ViewModel.Game.ID).FirstOrDefault();
                if (game.Key == null || !Directory.Exists(game.Value))
                    return;

                if (!File.Exists(Preferences.Get(AppConfigKey.Executable, Path.Combine(game.Value, "gamevault-exec"))))
                {
                    if (!GameSettingsUserControl.TryPrepareLaunchExecutable(game.Value, game.Key.Metadata?.Title ?? game.Key.Title))
                    {
                        MainWindowViewModel.Instance.AppBarText = Loc.T("Can not create shortcut. No valid Executable found");
                        return;
                    }
                }
                await DesktopHelper.CreateShortcut(game.Key, Preferences.Get(AppConfigKey.Executable, Path.Combine(game.Value, "gamevault-exec")), false);
            }
        }
        /// <summary>The executable named in the game's metadata becomes the one Play starts.</summary>
        private bool antivirusExtractedAgain;

        /// <summary>
        /// Windows: files of the archive that are not in the extraction (Defender took them away as they were
        /// written). The player allows the folder (the files come out of the quarantine, else the archive is
        /// extracted again), goes on without them, or stops. False: the installation stops here.
        /// </summary>
        private async Task<bool> KeepsTheFilesTheAntivirusTookAsync(string extractDirectory)
        {
            if (!Helper.Platform.Antivirus.CanAskDefender || sevenZipHelper.ArchiveFiles.Count == 0
                || Preferences.Get(AppConfigKey.CheckRemovedFiles, LoginManager.Instance.GetUserProfile().UserConfigFile) == "0")
                return true;
            // Defender acts once a file is closed
            await Task.Delay(1500);
            List<string> gone = await Task.Run(() => GameVault.Core.Library.RemovedFiles.Missing(extractDirectory, sevenZipHelper.ArchiveFiles));
            if (gone.Count == 0)
                return true;
            Log.Info($"{gone.Count} file(s) of {ViewModel.Game?.Title} are gone after the extraction (antivirus): {string.Join(", ", gone.Take(5))}");
            string folder = Helper.Platform.Antivirus.LibraryFolderOf(m_DownloadPath);
            AntivirusChoice choice = antivirusExtractedAgain ? AntivirusChoice.Without
                : await AntivirusPopup.AskAsync(ViewModel.Game?.Title ?? "", gone, true, folder);
            if (choice == AntivirusChoice.Without)
                return true;
            if (choice == AntivirusChoice.Cancel)
            {
                ViewModel.State = "Installation stopped: your antivirus took files of the game away";
                ViewModel.ExtractionUIVisibility = false;
                uiBtnExtract.IsEnabled = true;
                PlayWhenInstalled = false;
                return false;
            }
            try
            {
                await Helper.Platform.Antivirus.AllowAndRestoreAsync(new[] { folder }, gone.Select(path => Path.Combine(extractDirectory, path.Replace('/', Path.DirectorySeparatorChar))));
            }
            // Defender off or managed (another antivirus, a policy): the archive is extracted again below
            catch (InvalidOperationException ex) when (ex is not AdministratorRefusedException) { Log.Ignored(ex); }
            catch (InvalidOperationException ex)
            {
                MainWindowViewModel.Instance.AppBarText = ex.Message;
                ViewModel.State = "Installation stopped: your antivirus took files of the game away";
                ViewModel.ExtractionUIVisibility = false;
                uiBtnExtract.IsEnabled = true;
                PlayWhenInstalled = false;
                return false;
            }
            int still = GameVault.Core.Library.RemovedFiles.Missing(extractDirectory, gone).Count;
            Helper.Platform.Antivirus.Remember(new Helper.Platform.AntivirusRemoval(ViewModel.Game?.Title ?? "", gone.Count, gone.Count - still, DateTime.UtcNow));
            if (still == 0)
                return true;
            // Emptied by its extraction: only a new download brings these files back
            if (!ArchiveStillThere())
            {
                MainWindowViewModel.Instance.AppBarText = Loc.F("Files of '{0}' are missing: download it again to get them back", ViewModel.Game?.Title);
                return true;
            }
            // The folder is allowed now: an extraction keeps every file
            antivirusExtractedAgain = true;
            try { await Extract(); }
            finally { antivirusExtractedAgain = false; }
            return false;
        }

        private void ApplyLaunchExecutableFromMetadata()
        {
            if (!string.IsNullOrWhiteSpace(ViewModel.Game?.Metadata?.LaunchExecutable) && Directory.Exists(ViewModel.InstallPath))
            {
                try
                {
                    string extension = Path.GetExtension(ViewModel.Game?.Metadata?.LaunchExecutable);
                    var files = Directory.GetFiles(ViewModel.InstallPath, $"*{extension}", new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive });
                    string wantedExecutable = ViewModel.Game?.Metadata?.LaunchExecutable.Replace('\\', '/').TrimStart('/') ?? "";
                    // "Game.exe" must not pick "MyGame.exe": a whole path end wins over a partial match
                    var targetFile = files.FirstOrDefault(file => file.Replace('\\', '/').EndsWith("/" + wantedExecutable, StringComparison.OrdinalIgnoreCase))
                        ?? files.FirstOrDefault(file => file.Replace('\\', '/').Contains(wantedExecutable, StringComparison.OrdinalIgnoreCase));
                    if (targetFile != null)
                    {
                        Preferences.Set(AppConfigKey.Executable, targetFile, Path.Combine(ViewModel.InstallPath, "gamevault-exec"));
                    }
                }
                catch (Exception ignored) { Log.Ignored(ignored); }
            }
        }

        #region Update
        /// <summary>Downloads the newer build of an installed game and replaces the installed one with it.</summary>
        public bool IsUpdate { get; set; }
        /// <summary>A repair of the installed version (an antivirus took files away): only these files are read and fetched.</summary>
        public IReadOnlySet<string>? RepairOnly { get; set; }

        /// <param name="arrived">Where the new files are; the extracted archive when null.</param>
        /// <param name="pieces">An update by pieces: <paramref name="arrived"/> only has the files that changed.</param>
        private async Task ApplyUpdate(string? arrived = null, GameVault.Core.Downloads.DeltaPlan? pieces = null)
        {
            bool portable = ViewModel.Game?.Type == GameType.WINDOWS_PORTABLE || ViewModel.Game?.Type == GameType.LINUX_PORTABLE;
            if (!portable)
            {
                // Setups install over the existing installation
                LoadSetupExecutables();
                if (!string.IsNullOrWhiteSpace(ViewModel.Game?.Metadata?.InstallerParameters) && uiCbSetupExecutable.SelectedItem != null)
                {
                    MainWindowViewModel.Instance.AppBarText = Loc.F("Updating {0}...", ViewModel.Game?.Title);
                    await Install();
                }
                else
                {
                    uiInstallOptions.IsVisible = true;
                    MainWindowViewModel.Instance.AppBarText = Loc.F("Choose the installer of {0} to update it. Install it into the same folder.", ViewModel.Game?.Title);
                }
                return;
            }
            string extracted = arrived ?? Path.Combine(m_DownloadPath, "Extract");
            string files = Path.Combine(ViewModel.InstallPath, "Files");
            uiProgressRingInstall.IsActive = true;
            uiBtnExtract.IsEnabled = false;
            try
            {
                var oldFiles = GameVault.Core.Library.InstallManifest.Read(ViewModel.InstallPath);
                var newFiles = await Task.Run(() => GameVault.Core.Library.InstallManifest.ApplyUpdate(extracted, files, oldFiles, pieces?.Files.Select(file => file.Path).ToList(),
                    // A repair out of a whole archive: only the files it was asked for, or gone; the others may be the player's
                    take: RepairOnly is IReadOnlySet<string> repair ? file => repair.Contains(file) : null));
                // A crack folder of the new version: kept apart (applied below), not one of the game's files. Only for a
                // game installed with its crack: one the player did not want stays where it is, unapplied
                var crackBefore = GameVault.Core.Library.CrackFolder.Read(ViewModel.InstallPath);
                bool crackRemoved = crackBefore is { Applied: false };
                string? newCrack = crackBefore != null && GameVault.Core.Library.CrackFolder.Find(files) is string found && newFiles.Any(file => file.StartsWith(found + "/", StringComparison.Ordinal)) ? found : null;
                if (newCrack != null && await KeepCrackAsync(Path.Combine(files, newCrack), takeOut: true))
                    newFiles = newFiles.Where(file => !file.StartsWith(newCrack + "/", StringComparison.Ordinal)).ToList();
                else
                    newCrack = null;
                GameVault.Core.Library.InstallManifest.Write(ViewModel.InstallPath, newFiles);
                // The checksums spare the next update by pieces the reading of every file; after a whole archive they are not known
                // The files a repair took as they were keep their known checksum (unchanged since), else none: nothing says it is the zip's
                if (pieces != null)
                    await Task.Run(() => GameVault.Core.Downloads.FileSums.Write(ViewModel.InstallPath, files, pieces.Files.Where(file => !pieces.Unchecked.Contains(file.Path)), kept: pieces.Unchecked));
                else
                    File.Delete(Path.Combine(ViewModel.InstallPath, GameVault.Core.Downloads.FileSums.FileName));
                try { Directory.Delete(extracted, true); }
                catch (Exception ex) { Log.Ignored(ex); }
                InstalledGameState.Record(ViewModel.InstallPath, ViewModel.Game);
                // The update put the game's original files back over the crack
                await ApplyCrackAsync(fresh: newCrack != null && !crackRemoved);

                // The executable may have been renamed or moved by the new version
                string settings = Path.Combine(ViewModel.InstallPath, "gamevault-exec");
                if (!File.Exists(Preferences.Get(AppConfigKey.Executable, settings)))
                    Preferences.DeleteKey(AppConfigKey.Executable, settings);
                else if (RepairOnly == null)
                {
                    // Or the one of before is still there, but the old version's (a setup's, replaced by a portable game)
                    string? moved = await Task.Run(() => GameVault.Core.Library.UpdatedExecutable.Choose(files, Preferences.Get(AppConfigKey.Executable, settings), oldFiles, newFiles,
                        () => GameVault.Core.Publishing.ExecutableFinder.Rank(files, ViewModel.Game?.Metadata?.Title ?? ViewModel.Game?.Title ?? "", SettingsViewModel.Instance.IgnoreList ?? Array.Empty<string>())
                            .FirstOrDefault(candidate => candidate.IsLikely)?.RelativePath));
                    if (moved != null)
                        Preferences.Set(AppConfigKey.Executable, moved, settings);
                }
                ApplyLaunchExecutableFromMetadata();

                IsUpdate = false;
                ViewModel.State = "Updated";
                ViewModel.InstallationStepperProgress = 2;
                MainWindowViewModel.Instance.AppBarText = RepairOnly != null
                    ? Loc.F("The files of '{0}' are back", ViewModel.Game?.Title)
                    : Loc.F("'{0}' is up to date{1}", ViewModel.Game?.Title, (string.IsNullOrEmpty(ViewModel.Game?.Version) ? "" : $" ({ViewModel.Game.Version})"));
                InstallViewModel.Instance.ReplaceInstalledGame(ViewModel.Game!);
                if (SettingsViewModel.Instance.AutoDeletePortableGameFiles)
                    await DeleteFile(false);
                // "Repair and play"
                if (PlayWhenInstalled && ViewModel.Game != null)
                {
                    PlayWhenInstalled = false;
                    await InstallUserControl.PlayGame(ViewModel.Game.ID);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Updating {ViewModel.Game?.Title} failed");
                ViewModel.State = "Update failed";
                MainWindowViewModel.Instance.AppBarText = Loc.F("Updating '{0}' failed: {1}", ViewModel.Game?.Title, WebExceptionHelper.TryGetServerMessage(ex));
            }
            finally
            {
                uiProgressRingInstall.IsActive = false;
                uiBtnExtract.IsEnabled = true;
            }
        }
        #endregion

        public void MoveFromRootPath(string sourceDir, string destinationDir)
        {
            // Create the destination directory if it doesn't exist.
            Directory.CreateDirectory(destinationDir);

            // Copy all files.
            foreach (string filePath in Directory.GetFiles(sourceDir))
            {
                string fileName = Path.GetFileName(filePath);
                string destFilePath = Path.Combine(destinationDir, fileName);
                // You can use overwrite option if necessary
                File.Copy(filePath, destFilePath, overwrite: true);
            }

            // Recursively copy subdirectories.
            foreach (string dirPath in Directory.GetDirectories(sourceDir))
            {
                string dirName = Path.GetFileName(dirPath);
                string destSubDir = Path.Combine(destinationDir, dirName);
                MoveFromRootPath(dirPath, destSubDir);
            }

            // Do not attempt to delete source since it is on a read-only ISO.
        }
        private void CopyInstallPathToClipboard_Click(object? sender, PointerReleasedEventArgs e)
        {
            try
            {
                bool setup = ViewModel.Game?.Type == GameType.WINDOWS_SETUP;
                ClipboardHelper.SetText(setup ? ViewModel.InstallerInstallPath : ViewModel.InstallPath);
                MainWindowViewModel.Instance.AppBarText = Loc.T("Copied Installation Directory to Clipboard");
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }

        private void ContinueOverwriteGameType_Click(object sender, RoutedEventArgs e)
        {
            if (uiCbOverwriteGameType.SelectedItem is KeyValuePair<GameType, string?> selected)
            {
                var temp = ViewModel.Game;
                temp.Type = selected.Key;
                ViewModel.Game = null;
                ViewModel.Game = temp;
                isGameTypeForced = true;
            }
            else
            {
                MainWindowViewModel.Instance.AppBarText = Loc.T("No gametype selected for overwriting");
            }
        }

        private void InitOverwriteGameType_Click(object sender, RoutedEventArgs e)
        {
            var temp = ViewModel.Game;
            temp.Type = GameType.UNDETECTABLE;
            ViewModel.Game = null;
            ViewModel.Game = temp;
        }
    }
}
