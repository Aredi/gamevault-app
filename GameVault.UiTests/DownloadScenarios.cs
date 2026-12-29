using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using gamevault.Helper;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.ViewModels;

namespace GameVault.UiTests
{
    /// <summary>What a user does with downloads, from the click to the running game.</summary>
    public class DownloadScenarios
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

        private static GameDownloadUserControl Download(int gameId) =>
            DownloadsViewModel.Instance.DownloadedGames.First(d => d.GetGameId() == gameId);

        [AvaloniaFact]
        public async Task InstallAndPlay_DownloadsExtractsInstallsAndStartsTheGame()
        {
            if (!OperatingSystem.IsLinux())
                return;// the game is a shell script
            var session = await TestSession.GetAsync();
            Game game = session.Server.AddGame(101, "Tiny Game", GameType.LINUX_PORTABLE, TestSession.LinuxGameArchive(200_000), "Tiny Game (L_P).tar.gz");

            await MainWindowViewModel.Instance.Downloads.InstallAndPlay(game);

            string started = Path.Combine(session.InstallFolder(game), "Files", "started");
            await TestSession.WaitUntil(() => File.Exists(started), Timeout, "the game to start");
            Assert.Contains(InstallViewModel.Instance.InstalledGames, g => g.Key.ID == game.ID);
        }

        [AvaloniaFact]
        public async Task AGameInstalledAgain_AfterItsDownloadWasDeleted_IsPlayable_NotDownloadedOnceMore()
        {
            if (!OperatingSystem.IsLinux())
                return;// the game is a shell script
            var session = await TestSession.GetAsync();
            Game game = session.Server.AddGame(118, "Survivors Again", GameType.LINUX_PORTABLE, TestSession.LinuxGameArchive(200_000), "Survivors Again (L_P).tar.gz");
            // A first download, deleted: its empty installation folder went, its watcher stayed and sees nothing any more
            string folder = session.InstallFolder(game);
            Directory.CreateDirectory(folder);
            MainWindowViewModel.Instance.Library.GetGameInstalls().AddSystemFileWatcher(folder);
            Directory.Delete(folder);

            await MainWindowViewModel.Instance.Downloads.InstallAndPlay(game);

            string started = Path.Combine(folder, "Files", "started");
            await TestSession.WaitUntil(() => File.Exists(started), Timeout, "the game to start");
            Assert.Contains(InstallViewModel.Instance.InstalledGames, g => g.Key.ID == game.ID);
        }

        [AvaloniaFact]
        public async Task AnArchiveOfADiscImage_IsOpened_AndItsSetupOffered_ThoughTheServerCouldNotTypeIt()
        {
            if (!OperatingSystem.IsLinux())
                return;// extracted with tar, then 7-Zip
            var session = await TestSession.GetAsync();
            // As Queens Domain: a .tar.gz of "Disc Game/Disc Game.iso", the iso holding setup.exe, autorun.inf and data
            byte[] archive = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "disc-game.tar.gz"));
            Game game = session.Server.AddGame(9150, "Disc Game", GameType.UNDETECTABLE, archive, "Disc Game.tar.gz");

            await MainWindowViewModel.Instance.Downloads.InstallAndPlay(game);

            string extracted = Path.Combine(session.DownloadFolder(game), "Extract", "Disc Game");
            await TestSession.WaitUntil(() => File.Exists(Path.Combine(extracted, "setup.exe")), Timeout, "the disc image to be opened");
            // Deleted once all of it is out, a moment after its first files
            await TestSession.WaitUntil(() => !File.Exists(Path.Combine(extracted, "Disc Game.iso")), Timeout, "the disc image to be deleted");
            GameDownloadUserControl download = Download(game.ID);
            await TestSession.WaitUntil(() => download.ViewModel.Game.Type == GameType.WINDOWS_SETUP && download.uiInstallOptions.IsVisible, Timeout, "the setup to be offered");
            var chosen = (KeyValuePair<string, string>)download.uiCbSetupExecutable.SelectedItem!;
            Assert.Equal("setup.exe", Path.GetFileName(chosen.Value));
        }

        [AvaloniaFact]
        public async Task AnArchiveWithAPassword_IsExtractedWithTheOneSetOnTheGamesPage_WithoutAsking()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            // A zip of game.exe, ciphered with "elamigos"
            byte[] archive = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "locked.zip"));
            Game game = session.Server.AddGame(9151, "Locked Game", GameType.WINDOWS_SETUP, archive, "Locked Game (W_S).zip");
            bool autoExtract = SettingsViewModel.Instance.AutoExtract;
            try
            {
                SettingsViewModel.Instance.AutoExtract = true;
                // Set by an administrator, as the game's page does
                await ArchivePasswordService.SetAsync(game.ID, "elamigos");
                Assert.Equal("elamigos", await ArchivePasswordService.GetAsync(game.ID));

                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
                string exe = Path.Combine(session.DownloadFolder(game), "Extract", "game.exe");
                await TestSession.WaitUntil(() => File.Exists(exe), Timeout, "the archive to be extracted with the game's password");
                Assert.Null(DialogService.Current);
            }
            finally
            {
                session.Server.ArchivePasswords.Clear();
                SettingsViewModel.Instance.AutoExtract = autoExtract;
            }
        }

        [AvaloniaFact]
        public async Task ThePasswordOtherGamesShare_OpensTheArchive_ButIsNotShownAsTheGamesOwn()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            byte[] archive = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "locked.zip"));
            Game game = session.Server.AddGame(9152, "Locked Too", GameType.WINDOWS_SETUP, archive, "Locked Too (W_S).zip");
            bool autoExtract = SettingsViewModel.Instance.AutoExtract;
            try
            {
                SettingsViewModel.Instance.AutoExtract = true;
                session.Server.UsualArchivePassword = "elamigos";
                // What an administrator reads on the game's page
                Assert.Equal("", await ArchivePasswordService.GetAsync(game.ID, ownOnly: true));

                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
                string exe = Path.Combine(session.DownloadFolder(game), "Extract", "game.exe");
                await TestSession.WaitUntil(() => File.Exists(exe), Timeout, "the archive to be extracted with the usual password");
                Assert.Null(DialogService.Current);

                await ArchivePasswordService.SetAsync(game.ID, "its own");
                Assert.Equal("its own", await ArchivePasswordService.GetAsync(game.ID, ownOnly: true));
            }
            finally
            {
                session.Server.UsualArchivePassword = null;
                session.Server.ArchivePasswords.Clear();
                SettingsViewModel.Instance.AutoExtract = autoExtract;
            }
        }

        [AvaloniaFact]
        public async Task AnArchiveThatWontFitOnTheDisk_IsNotExtracted_AndKept()
        {
            var session = await TestSession.GetAsync();
            using var stream = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, true))
            using (Stream entry = zip.CreateEntry("data.bin").Open())
                entry.Write(new byte[1_000_000]);
            Game game = session.Server.AddGame(9141, "Huge Game", GameType.LINUX_PORTABLE, stream.ToArray(), "Huge Game (L_P).zip");
            string file = Path.Combine(session.DownloadFolder(game), "Huge Game (L_P).zip");
            var freeSpace = GameDownloadUserControl.FreeSpace;
            try
            {
                // Room for the small archive twice, not for what is in it
                GameDownloadUserControl.FreeSpace = _ => 100_000;
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
                var model = (GameDownloadViewModel)Download(game.ID).DataContext!;
                string expected = gamevault.Localization.Loc.F("Not enough space to extract: {0} needed, {1} free. Free some space, then extract again.", gamevault.Converter.GameSizeConverter.Text(1_000_000), gamevault.Converter.GameSizeConverter.Text(100_000));
                await TestSession.WaitUntil(() => model.State == expected, Timeout, "the missing space to be told");
                Assert.False(Directory.Exists(Path.Combine(session.DownloadFolder(game), "Extract")));
                Assert.True(File.Exists(file));
            }
            finally { GameDownloadUserControl.FreeSpace = freeSpace; }
        }

        [AvaloniaFact]
        public async Task AGame_IsNotDownloaded_WithoutRoomForItsExtraction()
        {
            var session = await TestSession.GetAsync();
            Game game = session.Server.AddGame(9142, "Tight Game", GameType.LINUX_PORTABLE, new byte[100_000], "Tight Game (L_P).zip");
            var freeSpace = GameDownloadUserControl.FreeSpace;
            try
            {
                GameDownloadUserControl.FreeSpace = _ => 150_000;// the archive alone would fit
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
                Assert.DoesNotContain(DownloadsViewModel.Instance.DownloadedGames, d => d.GetGameId() == game.ID);
            }
            finally { GameDownloadUserControl.FreeSpace = freeSpace; }
        }

        [AvaloniaFact]
        public async Task AGameUsingAHypervisor_ShowsTheAdminsText_OnItsFirstDownload_Once()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            Game game = session.Server.AddGame(9143, "Hyper Game", GameType.LINUX_PORTABLE, TestSession.LinuxGameArchive(100_000), "Hyper Game (L_P).tar.gz");
            Game other = session.Server.AddGame(9144, "Plain Game", GameType.LINUX_PORTABLE, TestSession.LinuxGameArchive(100_000), "Plain Game (L_P).tar.gz");
            var model = MainWindowViewModel.Instance;
            try
            {
                await HypervisorService.SetGameAsync(game.ID, true);
                await HypervisorService.SetTextAsync("Read this first");

                // Kept unchecked: shown again
                var first = HypervisorNoticePopup.ShowOnceAsync(game);
                await TestSession.WaitUntil(() => model.Popup is HypervisorNoticePopup, TimeSpan.FromSeconds(10), "the notice");
                var popup = (HypervisorNoticePopup)model.Popup!;
                Assert.Equal("Read this first", popup.FindControl<SelectableTextBlock>("uiText")!.Text);
                popup.FindControl<CheckBox>("uiDontShow")!.IsChecked = false;
                popup.FindControl<Button>("uiUnderstood")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await first;

                // The download waits for the answer
                var download = model.Downloads.TryStartDownload(game);
                await TestSession.WaitUntil(() => model.Popup is HypervisorNoticePopup, TimeSpan.FromSeconds(10), "the notice again");
                Assert.False(download.IsCompleted);
                ((HypervisorNoticePopup)model.Popup!).FindControl<Button>("uiUnderstood")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Null(await download);
                await TestSession.WaitUntil(() => File.Exists(Path.Combine(session.DownloadFolder(game), "Extract", "start.sh")), Timeout, "the game to be extracted");

                await HypervisorNoticePopup.ShowOnceAsync(game);// seen
                await HypervisorNoticePopup.ShowOnceAsync(other);// not marked
                Assert.Null(model.Popup);
            }
            finally
            {
                model.ClosePopup();
                session.Server.HypervisorGames.Clear();
                session.Server.HypervisorText = "";
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [Fact]
        public void TheSizeOfAnArchive_AddsUpItsFiles_NotTheArchiveItself()
        {
            string listing = "Path = game.zip\r\nType = zip\r\nPhysical Size = 999\r\n\r\n----------\r\nPath = a\r\nSize = 100\r\nPacked Size = 100\r\n\r\nPath = b\r\nSize = 150884680048\r\n";
            Assert.Equal(150884680148, SevenZipHelper.SumSizes(listing));
        }

        [AvaloniaFact]
        public async Task ADownloadCutByTheServer_ResumesWhereItStopped()
        {
            var session = await TestSession.GetAsync();
            byte[] archive = TestSession.LinuxGameArchive(3_000_000);
            Game game = session.Server.AddGame(102, "Cut Game", GameType.LINUX_PORTABLE, archive, "Cut Game (L_P).tar.gz");
            session.Server.CutNextDownloadAfter[game.ID] = 1_000_000;

            await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);

            string file = Path.Combine(session.DownloadFolder(game), "Cut Game (L_P).tar.gz");
            await TestSession.WaitUntil(() => File.Exists(Path.Combine(session.DownloadFolder(game), "Extract", "start.sh")), Timeout, "the resumed download to be extracted");
            Assert.Equal(archive, File.ReadAllBytes(file));
            // The retry asked for the rest only
            Assert.Contains(session.Server.RangeHeaders, r => r.StartsWith("bytes=") && !r.StartsWith("bytes=0-"));
        }

        [AvaloniaFact]
        public async Task AServerWithoutResumeSupport_RestartsTheDownloadInsteadOfCorruptingIt()
        {
            var session = await TestSession.GetAsync();
            byte[] archive = TestSession.LinuxGameArchive(3_000_000);
            Game game = session.Server.AddGame(103, "No Range Game", GameType.LINUX_PORTABLE, archive, "No Range Game (L_P).tar.gz");
            session.Server.CutNextDownloadAfter[game.ID] = 1_000_000;
            session.Server.IgnoreRange = true;
            try
            {
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);

                await TestSession.WaitUntil(() => File.Exists(Path.Combine(session.DownloadFolder(game), "Extract", "start.sh")), Timeout, "the restarted download to be extracted");
                Assert.Equal(archive, File.ReadAllBytes(Path.Combine(session.DownloadFolder(game), "No Range Game (L_P).tar.gz")));
            }
            finally
            {
                session.Server.IgnoreRange = false;
            }
        }

        [AvaloniaFact]
        public async Task WithOneDownloadAtATime_TheSecondGameWaitsInTheQueue()
        {
            var session = await TestSession.GetAsync();
            Game first = session.Server.AddGame(104, "Queue First", GameType.LINUX_PORTABLE, TestSession.LinuxGameArchive(1_500_000), "Queue First (L_P).tar.gz");
            Game second = session.Server.AddGame(105, "Queue Second", GameType.LINUX_PORTABLE, TestSession.LinuxGameArchive(100_000), "Queue Second (L_P).tar.gz");
            SettingsViewModel.Instance.MaxConcurrentDownloadsIndex = 1;
            session.Server.ChunkDelay = TimeSpan.FromMilliseconds(50);
            try
            {
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(first);
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(second);

                Assert.True(Download(first.ID).IsDownloading());
                Assert.True(DownloadQueue.IsWaiting(Download(second.ID)));

                session.Server.ChunkDelay = TimeSpan.Zero;
                await TestSession.WaitUntil(() => File.Exists(Path.Combine(session.DownloadFolder(second), "Extract", "start.sh")), Timeout, "the queued game to be downloaded after the first one");
                Assert.True(File.Exists(Path.Combine(session.DownloadFolder(first), "Extract", "start.sh")));
            }
            finally
            {
                session.Server.ChunkDelay = TimeSpan.Zero;
                SettingsViewModel.Instance.MaxConcurrentDownloadsIndex = 0;
            }
        }
    }
}

namespace GameVault.UiTests
{
    /// <summary>Big archives come in several parts at once; damaged ones are downloaded again.</summary>
    public class ParallelDownloadScenarios
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

        [AvaloniaFact]
        public async Task ABigArchive_IsDownloadedInSeveralRangesAtOnce()
        {
            var session = await TestSession.GetAsync();
            byte[] archive = TestSession.LinuxGameArchive(70 * 1024 * 1024);
            Game game = session.Server.AddGame(301, "Big Game", GameType.LINUX_PORTABLE, archive, "Big Game (L_P).tar.gz");
            int rangesBefore = session.Server.RangeHeaders.Count;

            await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);

            await TestSession.WaitUntil(() => File.Exists(Path.Combine(session.DownloadFolder(game), "Extract", "start.sh")), Timeout, "the parallel download to be extracted");
            Assert.Equal(archive, File.ReadAllBytes(Path.Combine(session.DownloadFolder(game), "Big Game (L_P).tar.gz")));
            var ranges = session.Server.RangeHeaders.Skip(rangesBefore).ToList();
            Assert.Contains("bytes=0-", ranges);
            Assert.Contains(ranges, r => System.Text.RegularExpressions.Regex.IsMatch(r, @"^bytes=[1-9]\d*-\d+$"));
        }

        [AvaloniaFact]
        public async Task ABigArchive_FromAStandardHttpServer_IsAlsoDownloadedInRanges()
        {
            var session = await TestSession.GetAsync();
            byte[] archive = TestSession.LinuxGameArchive(70 * 1024 * 1024);
            Game game = session.Server.AddGame(304, "Big Standard Game", GameType.LINUX_PORTABLE, archive, "Big Standard Game (L_P).tar.gz");
            session.Server.StandardRanges = true;
            int rangesBefore = session.Server.RangeHeaders.Count;
            try
            {
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);

                await TestSession.WaitUntil(() => File.Exists(Path.Combine(session.DownloadFolder(game), "Extract", "start.sh")), Timeout, "the parallel download to be extracted");
                Assert.Equal(archive, File.ReadAllBytes(Path.Combine(session.DownloadFolder(game), "Big Standard Game (L_P).tar.gz")));
                Assert.Contains(session.Server.RangeHeaders.Skip(rangesBefore), r => System.Text.RegularExpressions.Regex.IsMatch(r, @"^bytes=[1-9]\d*-\d+$"));
            }
            finally
            {
                session.Server.StandardRanges = false;
            }
        }

        [AvaloniaFact]
        public async Task AnInterruptedParallelDownload_ContinuesEachRange()
        {
            var session = await TestSession.GetAsync();
            byte[] archive = TestSession.LinuxGameArchive(70 * 1024 * 1024);
            Game game = session.Server.AddGame(302, "Big Cut Game", GameType.LINUX_PORTABLE, archive, "Big Cut Game (L_P).tar.gz");
            // The first connection (first range) breaks after 5 MB
            session.Server.CutNextDownloadAfter[game.ID] = 5 * 1024 * 1024;
            int rangesBefore = session.Server.RangeHeaders.Count;

            await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);

            await TestSession.WaitUntil(() => File.Exists(Path.Combine(session.DownloadFolder(game), "Extract", "start.sh")), Timeout, "the resumed parallel download to be extracted");
            Assert.Equal(archive, File.ReadAllBytes(Path.Combine(session.DownloadFolder(game), "Big Cut Game (L_P).tar.gz")));
            // The first range was continued, not started again
            var ranges = session.Server.RangeHeaders.Skip(rangesBefore).ToList();
            Assert.Contains(ranges, r => System.Text.RegularExpressions.Regex.IsMatch(r, @"^bytes=[1-9]\d*-\d+$") && long.Parse(r[6..r.IndexOf('-')]) < archive.Length / 2);
        }

        [AvaloniaFact]
        public async Task ADamagedArchive_IsDownloadedAgainAndInstalled()
        {
            var session = await TestSession.GetAsync();
            byte[] archive = TestSession.LinuxGameArchive(2 * 1024 * 1024);
            Game game = session.Server.AddGame(303, "Damaged Game", GameType.LINUX_PORTABLE, archive, "Damaged Game (L_P).tar.gz");
            session.Server.DamageNextDownload[game.ID] = true;
            int downloadsBefore = session.Server.Requests.Count(r => r.StartsWith($"GET /api/games/{game.ID}/download"));

            await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);

            await TestSession.WaitUntil(() => File.Exists(Path.Combine(session.InstallFolder(game), "Files", "start.sh")), Timeout, "the game to be installed from a good archive");
            Assert.Equal(archive, File.ReadAllBytes(Path.Combine(session.DownloadFolder(game), "Damaged Game (L_P).tar.gz")));
            Assert.Equal(2, session.Server.Requests.Count(r => r.StartsWith($"GET /api/games/{game.ID}/download")) - downloadsBefore);
        }
    }
}
