using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Headless.XUnit;
using GameVault.Core.Retro;
using GameVault.Core;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.UserControls.SettingsComponents;
using gamevault.ViewModels;

namespace GameVault.UiTests
{
    /// <summary>The retro games where the library's games are: downloads, time played, favorites, collections, search,
    /// storage, activity, offline, keyboard, new games, saves history.</summary>
    public class RetroConsistencyScenarios
    {
        /// <summary>RetroArch as if downloaded (the tests do not fetch 200 MB), then Zelda installed from the Retro page.</summary>
        private static async Task<(TestSession Session, RetroUserControl Page, RetroGame Zelda)> InstallZeldaAsync()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            RetroArchLayout layout = RetroArchManager.Layout;
            Directory.CreateDirectory(layout.AppDirectory);
            Directory.CreateDirectory(layout.CoresDirectory);
            File.WriteAllText(layout.Executable, "retroarch");
            File.WriteAllText(layout.VersionFile, RetroArchLayout.Version);
            File.WriteAllText(layout.CoreFile("mesen"), "core");
            var page = new RetroUserControl();
            await page.LoadPlatformsAsync();
            await page.SelectPlatformAsync(page.ViewModel.Platforms.Single(p => p.Slug == "nes"));
            await TestSession.WaitUntil(() => page.Shown.Any(), TimeSpan.FromSeconds(10), "the NES games");
            RetroGame zelda = page.Shown.Single(g => g.Name == "Zelda");
            await RetroPlay.InstallAsync(zelda);
            RetroDownload download = DownloadsViewModel.Instance.RetroDownloads.Single(d => d.Game.Id == zelda.Id);
            await TestSession.WaitUntil(() => download.IsDone || download.IsFailed, TimeSpan.FromSeconds(20), "the NES download");
            Assert.True(zelda.Installed, download.State);
            return (session, page, zelda);
        }

        private static void CleanUp(TestSession session)
        {
            SanctuaryService.Current = SanctuaryService.Url;
            DownloadsViewModel.Instance.RetroDownloads.Clear();
            session.Server.RetroMinutes.Clear();
            session.Server.RetroFavorites = "[]";
            session.Server.RetroSaves.Clear();
            session.Server.RetroSavesHistory.Clear();
            session.Server.RetroAchievements.Clear();
            File.Delete(Path.Combine(Path.GetDirectoryName(LoginManager.Instance.GetUserProfile().CollectionsFile)!, "retro-collections.json"));
            try { Directory.Delete(RetroArchManager.Layout.Directory, true); } catch { }
            try { Directory.Delete(Path.Combine(session.LibraryRoot, "GameVault", "Retro"), true); } catch { }
        }

        [AvaloniaFact]
        public async Task APlayersAchievements_AndTheirTimeOnEveryPlatform_ShowOnTheirProfile_AndInTheActivity()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            try
            {
                session.Server.RetroMinutes["nes:40"] = 90;
                var zelda = new RetroGame { Id = 40, Name = "Zelda", FileName = "Zelda (E).nes", Platform = new RetroPlatform { Slug = "nes", Name = "NES" } };
                DateTime earned = DateTime.UtcNow.AddHours(-2);
                await RetroLibrary.ShareAchievementsAsync(zelda, new[]
                {
                    new RommProgress.Achievement("1", "First Sword", "", 5, null, null, true, earned),
                    new RommProgress.Achievement("2", "Triforce", "", 10, null, null, true, earned.AddMinutes(5)),
                    new RommProgress.Achievement("3", "Ganon", "", 25, null, null, false),
                });
                // None earned: nothing is sent
                await RetroLibrary.ShareAchievementsAsync(new RetroGame { Id = 41, Name = "Other", Platform = zelda.Platform }, new[] { new RommProgress.Achievement("9", "x", "", 1, null, null, false) });
                Assert.Equal(new[] { "nes:40" }, session.Server.RetroAchievements.Keys);

                // The activity: the achievements of a game on one day are one line
                var activity = new ActivityUserControl();
                await activity.LoadAsync();
                Assert.Contains(activity.Items, i => i.Text == gamevault.Localization.Loc.F("{0} earned {1} achievements in {2}", "Mario", 2, "Zelda (NES)") && i.Retro?.Id == 40);

                // The profile: the time on the PC games and on the NES, the achievements earned last (opened again: loaded again)
                MainWindowViewModel.Instance.SetActiveControl(MainControl.Library);
                MainWindowViewModel.Instance.Community.Reset();
                MainWindowViewModel.Instance.SetActiveControl(MainControl.Community);
                var model = (CommunityViewModel)MainWindowViewModel.Instance.Community.DataContext!;
                await TestSession.WaitUntil(() => model.HasAchievements && model.Playtime.Any(p => p.Name == "NES"), TimeSpan.FromSeconds(15), "the retro part of the profile");
                Assert.Equal(gamevault.Localization.Loc.F("{0} achievements", 2), model.AchievementsTotal);
                Assert.Equal(new[] { "Triforce", "First Sword" }, model.Unlocks.Select(u => u.Title));
                Assert.Contains(gamevault.Localization.Loc.F("{0}/{1} achievements", 2, 3), model.RetroPlays.Single().Text);
                Assert.Equal(1, model.Playtime.Max(p => p.Width));
            }
            finally
            {
                // The next tests open the profile page themselves, and load it
                MainWindowViewModel.Instance.SetActiveControl(MainControl.Library);
                MainWindowViewModel.Instance.Community.Reset();
                CleanUp(session);
            }
        }

        [AvaloniaFact]
        public async Task ARetroGameDeleted_IsBusyUntilItsFolderIsGone_AndTheWindowIsNotHeld()
        {
            var (session, _, zelda) = await InstallZeldaAsync();
            try
            {
                string folder = RetroService.InstalledFolder(zelda)!;
                Task deleting = RetroService.DeleteAsync(zelda, folder);
                // Away from the screen's thread: not started meanwhile
                Assert.True(zelda.Busy);
                await deleting;
                Assert.False(Directory.Exists(folder));
                Assert.False(zelda.Busy);
                Assert.False(zelda.Installed);
            }
            finally { CleanUp(session); }
        }

        [AvaloniaFact]
        public async Task TheTimePlayedOffline_IsKept_WhenAnotherGameEndsWhileItIsSent()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            var game = new RetroGame { Id = 4711, Name = "Offline", FileName = "Offline.nes", Platform = new RetroPlatform { Slug = "zz", Name = "ZZ" } };
            try
            {
                // Offline: the first session waits in the file
                session.Server.RetroPlaysFail = true;
                await RetroLibrary.RecordPlayAsync(game, 5);
                // It is sent again (slowly, and in vain) while a second session ends and is kept too
                session.Server.RetroPlaysDelays.Enqueue(TimeSpan.FromSeconds(1.5));
                Task sending = RetroLibrary.LoadAsync();
                await Task.Delay(300);
                await RetroLibrary.RecordPlayAsync(game, 7);
                await sending;
                // Back online: both are sent, none twice
                session.Server.RetroPlaysFail = false;
                await RetroLibrary.LoadAsync();
                Assert.Equal(12, session.Server.RetroMinutes["zz:4711"]);
                await RetroLibrary.LoadAsync();
                Assert.Equal(12, session.Server.RetroMinutes["zz:4711"]);
            }
            finally
            {
                session.Server.RetroPlaysFail = false;
                session.Server.RetroPlaysDelays.Clear();
                CleanUp(session);
            }
        }

        [AvaloniaFact]
        public async Task ARetroGame_HasItsTime_Favorite_Collections_AndShowsInSearchStorageAndActivity()
        {
            var (session, page, zelda) = await InstallZeldaAsync();
            try
            {
                // Time played: counted at once, and kept by the service (profile, activity)
                await RetroLibrary.RecordPlayAsync(zelda, 42);
                Assert.Equal(42, session.Server.RetroMinutes["nes:40"]);
                Assert.Equal(42, zelda.MinutesPlayed);

                // Favorite: kept by the service, and a filter of the page
                zelda.IsFavorite = true;
                await TestSession.WaitUntil(() => session.Server.RetroFavorites.Contains("nes:40"), TimeSpan.FromSeconds(5), "the favorite sent");
                page.ViewModel.OnlyFavorites = true;
                Assert.Contains(zelda, page.Shown);
                zelda.IsFavorite = false;
                page.ViewModel.ApplyFilter();
                Assert.Empty(page.Shown);
                page.ViewModel.OnlyFavorites = false;

                // A collection of the retro games, as the library's
                RetroLibrary.Collections.Create("Co-op");
                RetroLibrary.Collections.SetMembership("Co-op", zelda.Id, true);
                page.ViewModel.LoadCollections();
                page.ViewModel.Collection = page.ViewModel.Collections.IndexOf("Co-op");
                Assert.Equal(new[] { zelda }, page.Shown);
                page.ViewModel.Collection = 0;

                // Quick search, Storage, recent activity, the player's profile
                Assert.Contains(QuickSearchUserControl.RetroGames(), i => i.Title == "Zelda");
                var storage = new StorageUserControl();
                await storage.LoadAsync();
                Assert.Contains(storage.Rows, r => r.Retro?.Name == "Zelda" && r.Usage.MinutesPlayed == 42);
                Assert.Contains(storage.Rows, r => r.IsEmulator);
                var activity = new ActivityUserControl();
                await activity.LoadAsync();
                Assert.Contains(activity.Items, i => i.Retro?.Name == "Zelda" && i.Text.Contains("Mario"));
                Assert.Single((await RetroLibrary.PlayerOfAsync(2)).Plays);
            }
            finally { CleanUp(session); }
        }

        [AvaloniaFact]
        public async Task Offline_TheInstalledRetroGamesStay_AndTheKeyboardMovesTheSelection()
        {
            var (session, page, zelda) = await InstallZeldaAsync();
            try
            {
                // The keys of the library's shelf
                page.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right, Source = page });
                Assert.Same(zelda, page.ViewModel.SelectedGame);
                Assert.True(zelda.IsSelected);
                // Enter opens the game's page, as a click on its card
                page.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = page });
                var shown = Assert.IsType<RetroGameViewUserControl>(MainWindowViewModel.Instance.ActiveControl);
                Assert.Same(zelda, shown.ViewModel.Game);
                MainWindowViewModel.Instance.SetActiveControl(MainControl.Retro);
                page.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = page });
                Assert.Null(page.ViewModel.SelectedGame);

                // The service out of reach: the games installed here are listed from the disk
                SanctuaryService.Current = "http://127.0.0.1:9";
                await page.LoadPlatformsAsync();
                Assert.Equal("nes", Assert.Single(page.ViewModel.Platforms).Slug);
                RetroGame offline = Assert.Single(page.Shown);
                Assert.Equal(("Zelda", true), (offline.Name, offline.Installed));
                Assert.Equal(gamevault.Localization.Loc.T("Offline: only the retro games installed on this PC are shown."), page.ViewModel.Message);
            }
            finally { CleanUp(session); }
        }

        [AvaloniaFact]
        public async Task NewRetroGames_AreTold_AsTheLibrarysNewGames()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            bool notify = SettingsViewModel.Instance.NotifyNewGames;
            SettingsViewModel.Instance.NotifyNewGames = true;
            Preferences.DeleteKey(AppConfigKey.LastSeenRetroGameId, LoginManager.Instance.GetUserProfile().UserConfigFile);
            try
            {
                session.Server.RetroLatest.Add(new { id = 40, name = "Zelda", platform = "nes", platformName = "NES" });
                MainWindowViewModel.Instance.AppBarText = "";
                await RetroNewGamesNotifier.CheckAsync();// first check: remembered, not told
                Assert.Equal("", MainWindowViewModel.Instance.AppBarText);

                session.Server.RetroLatest.Insert(0, new { id = 41, name = "Metroid", platform = "nes", platformName = "NES" });
                session.Server.RetroLatest.Insert(0, new { id = 42, name = "Shenmue", platform = "dc", platformName = "Dreamcast" });
                await RetroNewGamesNotifier.CheckAsync();
                Assert.Contains("Metroid (NES)", MainWindowViewModel.Instance.AppBarText);
                Assert.DoesNotContain("Shenmue", MainWindowViewModel.Instance.AppBarText);
            }
            finally
            {
                SettingsViewModel.Instance.NotifyNewGames = notify;
                session.Server.RetroLatest.Clear();
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task TheRetroGamesAddedToRomm_AreInTheNews_AmongTheServersGames()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            try
            {
                session.Server.RetroLatest.Add(new { id = 41, name = "Metroid", platform = "nes", platformName = "NES", cover = (string?)null, addedAt = DateTime.UtcNow.AddHours(-3) });
                // An unknown platform, and a game older than the news
                session.Server.RetroLatest.Add(new { id = 42, name = "Shenmue", platform = "dc", platformName = "Dreamcast", cover = (string?)null, addedAt = DateTime.UtcNow.AddHours(-2) });
                session.Server.RetroLatest.Add(new { id = 40, name = "Zelda", platform = "nes", platformName = "NES", cover = (string?)null, addedAt = DateTime.UtcNow.AddDays(-90) });

                ServerNewsData news = await ServerNewsService.LoadAsync();
                var retro = news.Groups.SelectMany(g => g.Items).Where(i => i.Retro != null).ToList();
                NewsItem metroid = Assert.Single(retro);
                Assert.Equal(("Metroid", "NES", 41), (metroid.Title, metroid.Info, metroid.Retro!.Id));
                Assert.Equal(gamevault.Localization.Loc.T("This week"), news.Groups.First(g => g.Items.Contains(metroid)).Title);
            }
            finally
            {
                session.Server.RetroLatest.Clear();
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task TheGamesPage_ShowsItsFriends_AndRestoresAnOlderVersionOfItsSaves()
        {
            var (session, page, zelda) = await InstallZeldaAsync();
            bool cloud = SettingsViewModel.Instance.CloudSaves;
            string saves = RetroArchManager.SavesFolder;
            try
            {
                await RetroLibrary.RecordPlayAsync(zelda, 42);
                Directory.CreateDirectory(Path.Combine(saves, "Mesen"));
                File.WriteAllText(Path.Combine(saves, "Mesen", "Zelda (E).srm"), "today");

                // Cloud saves off: nothing taken from the service before the game
                SettingsViewModel.Instance.CloudSaves = false;
                session.Server.RetroSaves["nes-40"] = (FakeGameVaultServer.Zip(("saves/Mesen/Zelda (E).srm", "other PC")), 9000);
                Assert.Null(await RetroCloudSaves.TakeAsync(zelda, _ => { }));
                Assert.Equal("today", File.ReadAllText(Path.Combine(saves, "Mesen", "Zelda (E).srm")));

                // The game's page: its friends, its saves
                var view = new RetroGameViewUserControl(zelda);
                await view.LoadAsync();
                RetroPlayerRow friend = Assert.Single(view.ViewModel.Players);
                Assert.Equal("Mario", friend.Username);
                Assert.Contains("1", view.ViewModel.SavesText);

                // Its history: an older version put back, and sent as the current one
                session.Server.RetroSavesHistory["nes-40-1000.zip"] = (1000, FakeGameVaultServer.Zip(("saves/Mesen/Zelda (E).srm", "last week")));
                var history = new RetroSaveHistoryUserControl(zelda, null);
                await history.LoadAsync();
                Assert.Equal(new[] { true, false }, history.Rows.Select(r => r.IsCurrent));
                await history.RestoreAsync(history.Rows[1]);
                Assert.Equal("last week", File.ReadAllText(Path.Combine(saves, "Mesen", "Zelda (E).srm")));
                using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(session.Server.RetroSaves["nes-40"].Zip)))
                    Assert.Equal("last week", new StreamReader(zip.GetEntry("saves/Mesen/Zelda (E).srm")!.Open()).ReadToEnd());
                Assert.Single(Directory.GetFiles(RetroArchManager.SaveBackupsFolder, "nes-40-*.zip"));
            }
            finally
            {
                SettingsViewModel.Instance.CloudSaves = cloud;
                CleanUp(session);
            }
        }

        [AvaloniaFact]
        public async Task AnAdmin_FixesAWrongMatch_WithTheirRommAccount()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            session.Server.RommLinkable = true;
            RommAccount.ForgetUrl();
            Loc.Initialize("fr");
            var game = new RetroGame { Id = 77, Name = "God of War II", FileName = "God of War (USA).iso", Cover = "roms/1/77/cover/big.png", Platform = new RetroPlatform { Slug = "ps2", Name = "PlayStation 2" } };
            try
            {
                await new RetroSettingsUserControl().LinkRommAsync(open: false);
                var popup = new RetroMatchPopup(game);
                await popup.SearchAsync("God of War", byId: false);
                Assert.Equal(new[] { "God of War", "God of War II" }, popup.Rows.Select(r => r.Game.Name));
                Assert.Equal("IGDB 549", popup.Rows[0].Details);

                // A viewer of RomM is refused by it: told what to link
                session.Server.RommViewer = true;
                await popup.MatchAsync(popup.Rows[0]);
                Assert.Equal("God of War II", game.Name);
                Assert.Empty(session.Server.RommMatches);

                // An admin: RomM gets the right ids (the wrong match's other providers cleared), the page shows its new name and cover
                session.Server.RommViewer = false;
                string? before = game.CoverVersion;
                await popup.MatchAsync(popup.Rows[0]);
                Assert.Equal("flashpoint_id=&igdb_id=549&launchbox_id=&moby_id=&name=God of War&ss_id=19530&steam_id=", session.Server.RommMatches.Single());
                Assert.Equal("God of War", game.Name);
                Assert.Equal("roms/1/77/cover/big.png", game.Cover);
                Assert.NotEqual(before, game.CoverVersion);

                // By IGDB id
                await popup.SearchAsync("abc", byId: true);
                Assert.Equal("Un identifiant IGDB est un nombre (dans l'adresse de la page du jeu sur igdb.com).", popup.FindControl<TextBlock>("uiStatus")!.Text);
                await popup.SearchAsync("549", byId: true);
                Assert.Equal("God of War", popup.Rows.Single().Game.Name);
            }
            finally
            {
                Loc.Initialize("en");
                RommAccount.Unlink();
                RommAccount.ForgetUrl();
                session.Server.RommLinkable = false;
                session.Server.RommViewer = false;
                session.Server.RommMatches.Clear();
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task WithALinkedRommAccount_TheSavesGoToRomm_AndRommsOwnSavesComeBack()
        {
            var (session, page, zelda) = await InstallZeldaAsync();
            bool cloud = SettingsViewModel.Instance.CloudSaves;
            SettingsViewModel.Instance.CloudSaves = true;
            session.Server.RommLinkable = true;
            RommAccount.ForgetUrl();
            string saves = RetroArchManager.SavesFolder;
            string states = RetroArchManager.Layout.StatesDirectory(RetroArchManager.Player);
            try
            {
                // Linked as RomM links its devices: a code approved on RomM's page (pending once here)
                var settings = new RetroSettingsUserControl();
                await settings.LinkRommAsync(open: false);
                Assert.True(RommAccount.IsLinked);
                Assert.Equal("admin", RommAccount.Username);

                // A save made on RomM's web page: this PC has none of the game, it is taken before the game
                session.Server.RommSaves.Enqueue(new FakeGameVaultServer.RommSave(100, 40, "Zelda (E).srm", null, "mesen", DateTime.UtcNow.AddDays(-1), "from RomM's web page"u8.ToArray()));
                await RetroCloudSaves.TakeAsync(zelda, _ => { });
                string main = Path.Combine(saves, RetroArchManager.Layout.SaveFolderName("mesen"), "Zelda (E).srm");
                Assert.Equal("from RomM's web page", File.ReadAllText(main));

                // Played here: the main save goes on its own (RomM's emulator reads it), the rest zipped, in SanctuaryVault's slots
                File.WriteAllText(main, "played here");
                Directory.CreateDirectory(Path.Combine(states, "Mesen"));
                File.WriteAllText(Path.Combine(states, "Mesen", "Zelda (E).state1"), "a state");
                await RetroCloudSaves.SendAsync(zelda);
                var sent = session.Server.RommSaves.Where(s => s.Slot != null).ToList();
                Assert.Equal(new[] { "sanctuaryvault", "sanctuaryvault-data" }, sent.Select(s => s.Slot));
                Assert.Equal("played here", System.Text.Encoding.ASCII.GetString(sent[0].Content));
                Assert.Equal(("Zelda (E).srm", "mesen"), (sent[0].FileName, sent[0].Emulator));

                // The history: every save of the game in RomM; the web page's one restored, the state kept, then sent as the current one
                var history = new RetroSaveHistoryUserControl(zelda, null);
                await history.LoadAsync();
                Assert.Equal(3, history.Rows.Count);
                RetroSaveVersionRow web = history.Rows.Single(r => r.Version.Romm!.Slot == null);
                await history.RestoreAsync(web);
                Assert.Equal("from RomM's web page", File.ReadAllText(main));
                Assert.Equal("a state", File.ReadAllText(Path.Combine(states, "Mesen", "Zelda (E).state1")));
                Assert.Equal("from RomM's web page", System.Text.Encoding.ASCII.GetString(session.Server.RommSaves.Last(s => s.Slot == "sanctuaryvault").Content));

                // Unlinked: back to SanctuaryVault, which gets them all at the next sync
                RommAccount.Unlink();
                Assert.Equal("SanctuaryVault", RetroCloudSaves.Destination);
                await RetroCloudSaves.SendAsync(zelda);
                Assert.True(session.Server.RetroSaves.ContainsKey("nes-40"));
            }
            finally
            {
                RommAccount.Unlink();
                RommAccount.ForgetUrl();
                session.Server.RommLinkable = false;
                session.Server.RommSaves.Clear();
                SettingsViewModel.Instance.CloudSaves = cloud;
                CleanUp(session);
            }
        }

        [AvaloniaFact]
        public async Task TheRetroLibrary_KeepsTheStatusRatingAndAchievementsInRomm_ResumesAState_ShowsTheCrtLook_AndContinuePlaying()
        {
            var (session, page, zelda) = await InstallZeldaAsync();
            session.Server.RommLinkable = true;
            RommAccount.ForgetUrl();
            var crt = RetroArchManager.CrtSystems;
            RetroArchLayout layout = RetroArchManager.Layout;
            try
            {
                // Not linked: the page tells how to keep them
                var view = new RetroGameViewUserControl(zelda);
                await view.LoadAsync();
                Assert.False(view.ViewModel.HasRomm);
                Assert.Contains("RomM", view.ViewModel.RommNote);

                // Linked: the player's status and rating in RomM, changed from the page
                await new RetroSettingsUserControl().LinkRommAsync(open: false);
                session.Server.RommMine[40] = ("finished", 7);
                view = new RetroGameViewUserControl(zelda);
                await view.LoadAsync();
                Assert.True(view.ViewModel.HasRomm);
                Assert.Equal(2, view.ViewModel.StatusIndex);
                Assert.Equal(7, view.ViewModel.RatingIndex);
                Assert.Empty(session.Server.RommPropsSent);
                view.ViewModel.StatusIndex = 3;
                await TestSession.WaitUntil(() => session.Server.RommMine[40].Status == "completed_100", TimeSpan.FromSeconds(5), "the status in RomM");
                view.ViewModel.RatingIndex = 9;
                await TestSession.WaitUntil(() => session.Server.RommMine[40].Rating == 9, TimeSpan.FromSeconds(5), "the rating in RomM");

                // RomM's achievements of the game, the earned one marked; without RetroAchievements, how to earn them
                Assert.Equal(new[] { true, false }, view.ViewModel.Achievements.Select(a => a.Earned));
                Assert.Contains("RetroAchievements", view.ViewModel.AchievementsText);

                // A link made before: RomM refuses the change, the page asks to link again
                session.Server.RommOldScopes = true;
                view.ViewModel.RatingIndex = 3;
                await TestSession.WaitUntil(() => !view.ViewModel.HasRomm, TimeSpan.FromSeconds(5), "the refusal");
                Assert.Equal(new RommAccount.MissingScopeException().Message, view.ViewModel.RommNote);
                session.Server.RommOldScopes = false;

                // After a game: RomM's "last played", and the RetroAchievements account's progression taken again
                await RommAccount.PlayedAsync(zelda.Id);
                Assert.Contains(session.Server.RommPropsSent, p => p.Contains("update_last_played=true"));
                await RommAccount.SyncAchievementsAsync("Alexis");
                Assert.Equal("Alexis", session.Server.RommRaUser);
                Assert.Equal(1, session.Server.RommRaRefreshes);

                // The save states RetroArch made, with their picture: the game starts from one
                string states = Path.Combine(layout.StatesDirectory(RetroArchManager.Player), layout.SaveFolderName("mesen"));
                Directory.CreateDirectory(states);
                string state = Path.Combine(states, Path.GetFileNameWithoutExtension(zelda.RomFile) + ".state2");
                File.WriteAllText(state, "level 3");
                File.WriteAllBytes(state + ".png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
                await view.LoadAsync();
                RetroStateRow row = Assert.Single(view.ViewModel.States);
                Assert.Equal(2, row.Slot);
                Assert.NotNull(row.Picture);
                Assert.Equal(new[] { "--entryslot", "2" }, layout.Arguments("mesen", zelda.RomFile!, 2).Skip(4).Take(2));

                // The CRT look of the NES: the game's own preset, both shader kinds; gone when it is off
                foreach (var (extension, _) in RetroArchLayout.CrtShaderUrls)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(layout.CrtShaderFile(extension))!);
                    File.WriteAllText(layout.CrtShaderFile(extension), "shader");
                }
                RetroArchManager.CrtSystems = new() { "nes" };
                // RetroArch itself is not run here
                Assert.ThrowsAny<Exception>(() => RetroArchManager.Launch(zelda.Platform.System, zelda.RomFile!, "French"));
                Assert.Equal(layout.CrtPreset("slang"), File.ReadAllText(layout.GamePreset("mesen", zelda.RomFile!, "slang")));
                Assert.True(File.Exists(layout.GamePreset("mesen", zelda.RomFile!, "glsl")));
                RetroArchManager.CrtSystems = new();
                Assert.ThrowsAny<Exception>(() => RetroArchManager.Launch(zelda.Platform.System, zelda.RomFile!, "French"));
                Assert.False(File.Exists(layout.GamePreset("mesen", zelda.RomFile!, "slang")));

                // Continue playing: the game played last, whatever the console
                await RetroLibrary.RecordPlayAsync(zelda, 5);
                await TestSession.WaitUntil(() => page.ViewModel.Recent.FirstOrDefault()?.Id == zelda.Id, TimeSpan.FromSeconds(5), "continue playing");
                Assert.Equal("nes", page.ViewModel.Recent[0].Platform.Slug);

                // Storage: the retro games only, the checked ones deleted together (their saves stay)
                var storage = new StorageUserControl();
                await storage.LoadAsync();
                StorageGameRow zeldaRow = storage.Rows.Single(r => r.Retro?.Id == zelda.Id);
                storage.Select(zeldaRow, true);
                await storage.DeleteSelectedAsync();
                Assert.DoesNotContain(storage.Rows, r => r.Retro?.Id == zelda.Id);
                zelda.Refresh();
                Assert.False(zelda.Installed);
                Assert.True(File.Exists(state));
            }
            finally
            {
                RetroArchManager.CrtSystems = crt;
                RommAccount.Unlink();
                RommAccount.ForgetUrl();
                session.Server.RommLinkable = false;
                session.Server.RommOldScopes = false;
                session.Server.RommMine.Clear();
                session.Server.RommPropsSent.Clear();
                session.Server.RommRaUser = null;
                session.Server.RommRaRefreshes = 0;
                CleanUp(session);
            }
        }
    }
}
