using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.ViewModels;

namespace GameVault.UiTests
{
    /// <summary>The same game is played on two computers: their saves must not overwrite each other silently.</summary>
    public class CloudSaveScenarios : IDisposable
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);
        /// <summary>The setting as it was before the test turned cloud saves on: the other test classes find it so.</summary>
        private bool? cloudSavesBefore;

        public void Dispose()
        {
            if (cloudSavesBefore is not bool before)
                return;
            // Its change is shown by the settings page: on the window's thread
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                SettingsViewModel.Instance.CloudSaves = before;
            else
                Avalonia.Threading.Dispatcher.UIThread.Post(() => SettingsViewModel.Instance.CloudSaves = before);
        }
        private const string OtherComputer = "0b6c7f6e-5f0a-4c55-9a62-6d1f2b8e0001";

        private async Task<(TestSession Session, Game Game, string Started)> InstalledGameWithLocalSave(int id, string title, string localSave)
        {
            var session = await TestSession.GetAsync();
            FakeLudusavi.Install();
            cloudSavesBefore ??= SettingsViewModel.Instance.CloudSaves;
            SettingsViewModel.Instance.CloudSaves = true;
            Game game = session.Server.AddGame(id, title, GameType.LINUX_PORTABLE, TestSession.LinuxGameArchive(1000), $"{title} (L_P).tar.gz");
            await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
            string started = Path.Combine(session.InstallFolder(game), "Files", "started");
            await TestSession.WaitUntil(() => File.Exists(Path.Combine(session.InstallFolder(game), "Files", "start.sh"))
                && InstallViewModel.Instance.InstalledGames.Any(g => g.Key.ID == id), Timeout, $"{title} to be installed");
            Directory.CreateDirectory(Path.GetDirectoryName(FakeLudusavi.SaveFile(title))!);
            File.WriteAllText(FakeLudusavi.SaveFile(title), localSave);
            return (session, game, started);
        }

        private static void ServerSaveFromOtherComputer(TestSession session, int gameId, string title, string content, DateTime uploadedAt) =>
            session.Server.Saves[gameId] = ($"{new DateTimeOffset(uploadedAt).ToUnixTimeMilliseconds()}_{OtherComputer}.zip", FakeLudusavi.ServerSaveArchive(title, content));

        private static IconButton? DialogButton(TestSession session, string text) =>
            session.Window.GetVisualDescendants().OfType<IconButton>().FirstOrDefault(b => b.IsVisible && b.Text == text);

        private static async Task Choose(TestSession session, string text)
        {
            await TestSession.WaitUntil(() => DialogButton(session, text) != null, Timeout, $"the '{text}' button of the conflict dialog");
            DialogButton(session, text)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        [AvaloniaFact]
        public async Task BothComputersPlayed_KeepingThisComputersSave_UploadsItAndStartsTheGame()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var (session, game, started) = await InstalledGameWithLocalSave(401, "Saved Game A", "this computer: level 9");
            ServerSaveFromOtherComputer(session, game.ID, "Saved Game A", "other computer: level 5", DateTime.UtcNow.AddHours(-1));

            Task play = InstallUserControl.PlayGame(game.ID);
            await Choose(session, "Keep this computer's save");
            await play.WaitAsync(Timeout);

            await TestSession.WaitUntil(() => File.Exists(started), Timeout, "the game to start");
            Assert.Equal("this computer: level 9", File.ReadAllText(FakeLudusavi.SaveFile("Saved Game A")));
            // The server now has this computer's save
            Assert.DoesNotContain(OtherComputer, session.Server.Saves[game.ID].FileName);
        }

        [AvaloniaFact]
        public async Task BothComputersPlayed_UsingTheCloudSave_KeepsACopyOfTheLocalOne()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var (session, game, started) = await InstalledGameWithLocalSave(402, "Saved Game B", "this computer: level 9");
            ServerSaveFromOtherComputer(session, game.ID, "Saved Game B", "other computer: level 12", DateTime.UtcNow.AddHours(-1));

            Task play = InstallUserControl.PlayGame(game.ID);
            await Choose(session, "Use the cloud save");
            await play.WaitAsync(Timeout);

            await TestSession.WaitUntil(() => File.Exists(started), Timeout, "the game to start");
            Assert.Equal("other computer: level 12", File.ReadAllText(FakeLudusavi.SaveFile("Saved Game B")));
            string history = Path.Combine(gamevault.Helper.LoginManager.Instance.GetUserProfile().RootDir, "SaveHistory", game.ID.ToString());
            string copy = Directory.GetFiles(history, "save.dat", SearchOption.AllDirectories).Single();
            Assert.Equal("this computer: level 9", File.ReadAllText(copy));
        }

        [AvaloniaFact]
        public async Task OnlyTheOtherComputerPlayed_TheCloudSaveIsRestoredWithoutAsking()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var (session, game, started) = await InstalledGameWithLocalSave(403, "Saved Game C", "old local save");
            // The local save is older than the server's
            File.SetLastWriteTimeUtc(FakeLudusavi.SaveFile("Saved Game C"), DateTime.UtcNow.AddDays(-2));
            ServerSaveFromOtherComputer(session, game.ID, "Saved Game C", "newer save from the other computer", DateTime.UtcNow.AddHours(-1));

            await InstallUserControl.PlayGame(game.ID).WaitAsync(Timeout);

            await TestSession.WaitUntil(() => File.Exists(started), Timeout, "the game to start");
            Assert.Null(DialogButton(session, "Use the cloud save"));
            Assert.Equal("newer save from the other computer", File.ReadAllText(FakeLudusavi.SaveFile("Saved Game C")));
        }
    
        [AvaloniaFact]
        public async Task AnotherComputerUploadedWhileThisOnePlayed_TheUploadAsksFirst()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var (session, game, _) = await InstalledGameWithLocalSave(404, "Saved Game D", "this computer");
            // In sync once: this computer uploaded
            Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.BackupSuccess, await gamevault.Helper.Integrations.SaveGameHelper.Instance.BackupSaveGame(game.ID, force: true));
            // Then the other computer uploads, while this one plays on
            ServerSaveFromOtherComputer(session, game.ID, "Saved Game D", "other computer", DateTime.UtcNow.AddSeconds(30));

            Task<string> upload = gamevault.Helper.Integrations.SaveGameHelper.Instance.BackupSaveGame(game.ID);
            await Choose(session, "Keep the cloud save");

            Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.KeptCloud, await upload);
            Assert.Contains(OtherComputer, session.Server.Saves[game.ID].FileName);
        }

        [AvaloniaFact]
        public async Task TheRestoreFails_TheOldLocalSaveDoesNotSilentlyReplaceTheCloudOne()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var (session, game, _) = await InstalledGameWithLocalSave(405, "Saved Game E", "old local save");
            File.SetLastWriteTimeUtc(FakeLudusavi.SaveFile("Saved Game E"), DateTime.UtcNow.AddDays(-2));
            ServerSaveFromOtherComputer(session, game.ID, "Saved Game E", "newer save from the other computer", DateTime.UtcNow.AddHours(-1));
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(FakeLudusavi.SaveFile("Saved Game E"))!, "restore-fails"), "");

            Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.RestoreFailed, await gamevault.Helper.Integrations.SaveGameHelper.Instance.RestoreBackup(game.ID, session.InstallFolder(game)));

            // Not counted as in sync: uploading the old save asks first
            Task<string> upload = gamevault.Helper.Integrations.SaveGameHelper.Instance.BackupSaveGame(game.ID);
            await Choose(session, "Keep the cloud save");
            Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.KeptCloud, await upload);
            Assert.Contains(OtherComputer, session.Server.Saves[game.ID].FileName);
        }

        [AvaloniaFact]
        public async Task LudusaviCanNotLookAtTheLocalSave_TheCloudSaveIsNotRestoredWithoutAsking()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var (session, game, _) = await InstalledGameWithLocalSave(419, "Saved Game S", "this computer: maybe newer");
            File.SetLastWriteTimeUtc(FakeLudusavi.SaveFile("Saved Game S"), DateTime.UtcNow.AddDays(-2));
            ServerSaveFromOtherComputer(session, game.ID, "Saved Game S", "other computer", DateTime.UtcNow.AddHours(-1));
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(FakeLudusavi.SaveFile("Saved Game S"))!, "preview-fails"), "");

            Task<string> restore = gamevault.Helper.Integrations.SaveGameHelper.Instance.RestoreBackup(game.ID, session.InstallFolder(game));
            await Choose(session, "Don't start");

            Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.Cancelled, await restore.WaitAsync(Timeout));
            Assert.Equal("this computer: maybe newer", File.ReadAllText(FakeLudusavi.SaveFile("Saved Game S")));
        }

        [AvaloniaFact]
        public async Task TheLocalSaveCanNotBeCopied_ItIsNotReplaced()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var (session, game, _) = await InstalledGameWithLocalSave(420, "Saved Game T", "old local save");
            File.SetLastWriteTimeUtc(FakeLudusavi.SaveFile("Saved Game T"), DateTime.UtcNow.AddDays(-2));
            ServerSaveFromOtherComputer(session, game.ID, "Saved Game T", "newer save from the other computer", DateTime.UtcNow.AddHours(-1));
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(FakeLudusavi.SaveFile("Saved Game T"))!, "backup-fails"), "");

            Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.RestoreFailed, await gamevault.Helper.Integrations.SaveGameHelper.Instance.RestoreBackup(game.ID, session.InstallFolder(game)));
            Assert.Equal("old local save", File.ReadAllText(FakeLudusavi.SaveFile("Saved Game T")));
        }

        [AvaloniaFact]
        public async Task OpeningAGamePage_DuringABackup_DoesNotChangeTheConfigurationOfTheBackup()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var (session, game, _) = await InstalledGameWithLocalSave(406, "Saved Game F", "this computer");
            string folder = Path.GetDirectoryName(FakeLudusavi.SaveFile("Saved Game F"))!;
            File.Delete(Path.Combine(folder, "backup-started"));
            File.WriteAllText(Path.Combine(folder, "backup-slow"), "");

            Task<string> upload = gamevault.Helper.Integrations.SaveGameHelper.Instance.BackupSaveGame(game.ID, force: true);
            // The backup runs (with its configuration) when the page opens
            await TestSession.WaitUntil(() => File.Exists(Path.Combine(folder, "backup-started")), Timeout, "the backup to start");
            // A game page opens: it searches the game in Ludusavi, with the configuration of no installation
            await gamevault.Helper.Integrations.SaveGameHelper.Instance.SearchForLudusaviGameTitle("Other Game");

            Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.BackupSuccess, await upload);
            Assert.Contains(Path.GetFileName(session.InstallFolder(game).TrimEnd('/')), File.ReadAllText(Path.Combine(folder, "used-config.yaml")));
        }

        [AvaloniaFact]
        public async Task WithALinkedRommAccount_TheSavesOfAGameRommHasGoToRommOnly_WithItsHistory()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var (session, game, _) = await InstalledGameWithLocalSave(407, "Saved Game G", "this computer: level 3");
            var (_, notInRomm, _) = await InstalledGameWithLocalSave(408, "Saved Game H", "this computer: level 1");
            // RomM reads the library's folder: the game is its Windows game of the same file (a NES game of that name is another)
            session.Server.RommRoms.Enqueue((7001, "nes", "Saved Game G (L_P).tar.gz"));
            session.Server.RommRoms.Enqueue((7002, "win", "Saved Game G (L_P).tar.gz"));
            session.Server.RommLinkable = true;
            gamevault.Helper.SanctuaryService.Current = session.Server.Url;
            gamevault.Helper.RommAccount.ForgetUrl();
            var saves = gamevault.Helper.Integrations.SaveGameHelper.Instance;
            try
            {
                Assert.Null(await gamevault.Helper.RommAccount.LinkAsync((_, _) => { }, CancellationToken.None));

                // Sent to RomM only
                Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.BackupSuccess, await saves.BackupSaveGame(game.ID, force: true));
                var sent = session.Server.RommSaves.Single();
                Assert.Equal((7002, "sanctuaryvault", "ludusavi"), (sent.RomId, sent.Slot!, sent.Emulator!));
                Assert.False(session.Server.Saves.ContainsKey(game.ID));
                // This PC's own save: nothing to take before the next game
                Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.UpToDate, await saves.RestoreBackup(game.ID, session.InstallFolder(game)));

                // Another PC sent a newer one; this one did not play since: it is taken from RomM
                session.Server.RommSaves.Enqueue(new FakeGameVaultServer.RommSave(900, 7002, "Saved Game G (L_P).tar.zip", "sanctuaryvault", "ludusavi", DateTime.UtcNow.AddMinutes(5),
                    FakeLudusavi.ServerSaveArchive("Saved Game G", "other computer: level 4"), "pc-2"));
                File.SetLastWriteTimeUtc(FakeLudusavi.SaveFile("Saved Game G"), DateTime.UtcNow.AddDays(-1));
                Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.RestoreSuccess, await saves.RestoreBackup(game.ID, session.InstallFolder(game)));
                Assert.Equal("other computer: level 4", File.ReadAllText(FakeLudusavi.SaveFile("Saved Game G")));

                // The history is RomM's: both versions, the older one restored and sent again as the newest
                var history = new SaveHistoryUserControl(game, session.InstallFolder(game));
                await history.LoadAsync();
                Assert.Equal(2, history.Rows.Count);
                Assert.Contains("RomM", history.FindControl<TextBlock>("uiGame")!.Text);
                Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.RestoreSuccess, await saves.RestoreVersion(game.ID, session.InstallFolder(game), history.Rows[1].Version.Name));
                Assert.Equal("this computer: level 3", File.ReadAllText(FakeLudusavi.SaveFile("Saved Game G")));
                Assert.Equal(3, session.Server.RommSaves.Count);

                // A game RomM has not: the GameVault server only
                Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.BackupSuccess, await saves.BackupSaveGame(notInRomm.ID, force: true));
                Assert.True(session.Server.Saves.ContainsKey(notInRomm.ID));
                Assert.Equal(3, session.Server.RommSaves.Count);
            }
            finally
            {
                gamevault.Helper.RommAccount.Unlink();
                gamevault.Helper.RommAccount.ForgetUrl();
                gamevault.Helper.SanctuaryService.Current = gamevault.Helper.SanctuaryService.Url;
                session.Server.RommLinkable = false;
                session.Server.RommSaves.Clear();
                session.Server.RommRoms.Clear();
                session.Server.RommSyncs.Clear();
            }
        }

        #region Saves of cracks' Steam emulators
        // The game's Windows folders: its Wine prefix's on Linux
        private static string Prefix => System.IO.Path.Combine(gamevault.Helper.Platform.PlatformInfo.LocalDataDirectory, "prefix");
        private static string RuneSaves => System.IO.Path.Combine(Prefix, "drive_c", "users", "Public", "Documents", "Steam", "RUNE", "1202200", "remote");
        private static string GoldbergSaves => System.IO.Path.Combine(Prefix, "drive_c", "users", "steamuser", "AppData", "Roaming", "GSE Saves", "1202200", "remote");

        private static void Put(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }

        /// <summary>The installed version's crack: RUNE (steam_emu.ini and .rne files) or gbe_fork (steam_settings).</summary>
        private static void Crack(string installation, bool rune)
        {
            string plugins = Path.Combine(installation, "Files", "Plugins");
            if (Directory.Exists(plugins))
                Directory.Delete(plugins, true);
            if (rune)
            {
                Put(Path.Combine(plugins, "steam_api64.rne"), "");
                Put(Path.Combine(plugins, "steam_emu.ini"), "[Settings]\nAppId=1202200\n");
            }
            else
            {
                Put(Path.Combine(plugins, "steam_settings", "steam_appid.txt"), "1202200");
                Put(Path.Combine(plugins, "steam_settings", "configs.main.ini"), "[main::general]\n");
            }
        }

        private static async Task WithPrefix(Func<Task> scenario)
        {
            bool made = !Directory.Exists(Prefix);
            Directory.CreateDirectory(Path.Combine(Prefix, "drive_c", "users", "steamuser"));
            try { await scenario(); }
            finally
            {
                if (made)
                    try { Directory.Delete(Prefix, true); } catch { }
            }
        }

        [AvaloniaFact]
        public async Task ARuneSave_GoesThroughTheCloud_ToTheGoldbergVersionOfAnotherComputer()
        {
            if (!OperatingSystem.IsLinux())
                return;
            await WithPrefix(async () =>
            {
                var (session, game, started) = await InstalledGameWithLocalSave(409, "Saved Game I", "ludusavi's part");
                string installation = session.InstallFolder(game);
                Crack(installation, rune: true);
                Put(Path.Combine(RuneSaves, "slot1.sav"), "rune: level 7");
                Assert.Equal(gamevault.Helper.Integrations.CloudSaveStatus.BackupSuccess, await gamevault.Helper.Integrations.SaveGameHelper.Instance.BackupSaveGame(game.ID, force: true));

                // The same cloud save, as if uploaded by another computer that has the RUNE version
                var (_, archive) = session.Server.Saves[game.ID];
                using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(archive)))
                    Assert.Contains(zip.Entries, e => e.FullName.Replace('\\', '/').EndsWith("gamevault-steam/remote/slot1.sav"));
                session.Server.Saves[game.ID] = ($"{DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeMilliseconds()}_{OtherComputer}.zip", archive);
                // This computer has the Goldberg version, never played
                Directory.Delete(Path.Combine(Prefix, "drive_c", "users", "Public"), true);
                File.SetLastWriteTimeUtc(FakeLudusavi.SaveFile("Saved Game I"), DateTime.UtcNow.AddDays(-2));
                Crack(installation, rune: false);

                await InstallUserControl.PlayGame(game.ID);

                await TestSession.WaitUntil(() => File.Exists(started), Timeout, "the game to start");
                Assert.Equal("rune: level 7", File.ReadAllText(Path.Combine(GoldbergSaves, "slot1.sav")));
            });
        }

        [AvaloniaFact]
        public async Task WithoutTheCloud_ANewVersionWithAnotherCrack_GetsTheSaveOfThePreviousOne()
        {
            if (!OperatingSystem.IsLinux())
                return;
            await WithPrefix(async () =>
            {
                var (session, game, started) = await InstalledGameWithLocalSave(410, "Saved Game J", "ludusavi's part");
                SettingsViewModel.Instance.CloudSaves = false;
                try
                {
                    Put(Path.Combine(RuneSaves, "slot1.sav"), "rune: level 3");
                    Crack(session.InstallFolder(game), rune: false);

                    await InstallUserControl.PlayGame(game.ID);

                    await TestSession.WaitUntil(() => File.Exists(started), Timeout, "the game to start");
                    Assert.Equal("rune: level 3", File.ReadAllText(Path.Combine(GoldbergSaves, "slot1.sav")));
                    Assert.True(File.Exists(Path.Combine(RuneSaves, "slot1.sav")));
                    Assert.Contains("RUNE", MainWindowViewModel.Instance.AppBarText);

                    // The game's settings tell where this version's crack keeps them
                    var settings = new GameSettingsUserControl(game);
                    await TestSession.WaitUntil(() => settings.FindControl<StackPanel>("uiEmulatorSaves")!.IsVisible, Timeout, "the crack's saves in the game's settings");
                    string state = settings.FindControl<TextBlock>("uiEmulatorSavesState")!.Text!;
                    Assert.Contains("Goldberg", state);
                    Assert.Contains("1202200", state);
                    Assert.Contains(GoldbergSaves, settings.FindControl<TextBlock>("uiEmulatorSavesInfo")!.Text);
                }
                finally { SettingsViewModel.Instance.CloudSaves = true; }
            });
        }

        [AvaloniaFact]
        public async Task ACrackWhoseFolderIsNotKnown_StartsANewGame_AndThePlayerTakesTheirSaveBackWhenItCloses()
        {
            if (!OperatingSystem.IsLinux())
                return;
            await WithPrefix(async () =>
            {
                var (session, game, started) = await InstalledGameWithLocalSave(411, "Saved Game K", "ludusavi's part");
                string tenoke = Path.Combine(Prefix, "drive_c", "users", "steamuser", "AppData", "Roaming", "TENOKE", "1202200");
                Put(Path.Combine(RuneSaves, "slot1.sav"), "rune: level 30");
                File.SetLastWriteTimeUtc(Path.Combine(RuneSaves, "slot1.sav"), DateTime.UtcNow.AddDays(-3));
                Put(Path.Combine(session.InstallFolder(game), "Files", "tenoke.ini"), "[TENOKE]\nid = 1202200\n");

                await InstallUserControl.PlayGame(game.ID);
                await TestSession.WaitUntil(() => File.Exists(started), Timeout, "the game to start");
                var saves = gamevault.Helper.Integrations.SaveGameHelper.Instance;
                await saves.BackupSaveGamesFromIds(new List<int> { game.ID });
                // TENOKE starts its own save, in a folder nobody told SanctuaryVault of
                Put(Path.Combine(tenoke, "slot1.sav"), "tenoke: level 1");

                Task closed = saves.BackupSaveGamesFromIds(new List<int>());
                await Choose(session, "Take my save back");
                await closed;

                Assert.Equal("rune: level 30", File.ReadAllText(Path.Combine(tenoke, "slot1.sav")));
                string history = Path.Combine(gamevault.Helper.LoginManager.Instance.GetUserProfile().RootDir, "SaveHistory", game.ID.ToString());
                Assert.Equal("tenoke: level 1", File.ReadAllText(Directory.GetFiles(history, "slot1.sav", SearchOption.AllDirectories).Single()));
            });
        }

        [AvaloniaFact]
        public async Task ASaveInAnotherSteamAccountsFolder_IsCarriedOverToThePlayers_WhoseAccountTheCrackPlaysAs()
        {
            if (!OperatingSystem.IsLinux())
                return;
            await WithPrefix(async () =>
            {
                var (session, game, started) = await InstalledGameWithLocalSave(412, "Saved Game L", "ludusavi's part");
                // The game keeps its saves in a folder named by the Steam account: CODEX's made-up one so far
                string saves = Path.GetDirectoryName(FakeLudusavi.SaveFile("Saved Game L"))!;
                string codexSave = Path.Combine(saves, "76561197960287930", "slot1.sav");
                Put(codexSave, "codex account: level 12");
                File.WriteAllText(Path.Combine(saves, "preview-files"), codexSave + "\n");
                Crack(session.InstallFolder(game), rune: false);

                await InstallUserControl.PlayGame(game.ID);
                await TestSession.WaitUntil(() => File.Exists(started), Timeout, "the game to start");

                ulong player = gamevault.Helper.Integrations.SaveGameHelper.PlayerSteamId()!.Value;
                Assert.Equal("codex account: level 12", File.ReadAllText(Path.Combine(saves, player.ToString(), "slot1.sav")));
                Assert.True(File.Exists(codexSave));
                // Goldberg plays as the player's account from now on
                Assert.Contains($"account_steamid={player}", File.ReadAllText(Path.Combine(session.InstallFolder(game), "Files", "Plugins", "steam_settings", "configs.user.ini")));
                Assert.Contains("Steam", MainWindowViewModel.Instance.AppBarText);
            });
        }
        #endregion
    }
}
