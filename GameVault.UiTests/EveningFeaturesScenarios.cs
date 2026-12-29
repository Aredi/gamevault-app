using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using gamevault;
using gamevault.Converter;
using gamevault.Helper;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.ViewModels;
using GameVault.Core;
using GameVault.Core.Library;

namespace GameVault.UiTests
{
    /// <summary>Storage, "What to play tonight?", the players' activity and the cloud save history.</summary>
    public class EveningFeaturesScenarios
    {
        private static Game NewGame(int id, string title, params string[] genres) => new()
        {
            ID = id, Title = title, SortTitle = title.ToLowerInvariant(), Type = GameType.WINDOWS_PORTABLE, Path = $"/files/{title}.zip", Size = "1024", EntityVersion = 1,
            Metadata = new GameMetadata { Title = title, Genres = genres.Select(g => new GenreMetadata { Name = g }).ToList(), AveragePlaytime = 300 },
            Progresses = new List<Progress>(),
        };

        /// <summary>An installed game: its folder with <paramref name="bytes"/> of files.</summary>
        private static string Install(TestSession session, Game game, int bytes)
        {
            string directory = Path.Combine(session.LibraryRoot, "GameVault", "Installations", $"({game.ID}){game.Title}");
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, "game.bin"), new byte[bytes]);
            InstallViewModel.Instance.InstalledGames.Add(new KeyValuePair<Game, string>(game, directory));
            return directory;
        }

        private static void Uninstall(params int[] ids)
        {
            foreach (var install in InstallViewModel.Instance.InstalledGames.Where(g => ids.Contains(g.Key.ID)).ToList())
                InstallViewModel.Instance.InstalledGames.Remove(install);
            foreach (int id in ids)
                InstallViewModel.Instance.PlayRecords.Remove(id);
        }

        [AvaloniaFact]
        public async Task Storage_ListsTheInstalledGames_BiggestFirst_AndFlagsTheForgottenOnes()
        {
            var session = await TestSession.GetAsync();
            Game big = NewGame(9711, "Storage Giant"), small = NewGame(9712, "Storage Pebble");
            Install(session, big, 3_000_000);
            Install(session, small, 20_000);
            InstallViewModel.Instance.PlayRecords[9711] = new PlayRecord(9711, DateTime.UtcNow.AddDays(-200), 600);
            InstallViewModel.Instance.PlayRecords[9712] = new PlayRecord(9712, DateTime.UtcNow.AddDays(-1), 30);
            try
            {
                var storage = new StorageUserControl();
                await storage.LoadAsync();
                var rows = storage.Rows.Where(r => r.Usage.Id is 9711 or 9712).ToList();
                Assert.Equal(new[] { 9711, 9712 }, rows.Select(r => r.Usage.Id));
                Assert.True(rows[0].Usage.Size >= 3_000_000);
                Assert.True(rows[0].IsIdle);
                Assert.False(rows[1].IsIdle);
            }
            finally
            {
                Uninstall(9711, 9712);
            }
        }

        [AvaloniaFact]
        public async Task Tonight_ProposesOnlyGamesMatchingTheFilters()
        {
            var session = await TestSession.GetAsync();
            Game played = NewGame(9721, "Tonight Played", "Puzzle"), fresh = NewGame(9722, "Tonight Fresh", "Racing");
            session.Server.AddGame(played, new byte[16]);
            session.Server.AddGame(fresh, new byte[16]);
            Install(session, played, 1000);
            Install(session, fresh, 1000);
            InstallViewModel.Instance.PlayRecords[9721] = new PlayRecord(9721, DateTime.UtcNow.AddDays(-3), 120);
            // Also on the server: the library reloading its play records in the background must not forget it
            session.Server.Progresses.Enqueue(new Progress { ID = 97210, Game = played, User = gamevault.Helper.LoginManager.Instance.GetCurrentUser(), MinutesPlayed = 120, LastPlayedAt = DateTime.UtcNow.AddDays(-3) });
            try
            {
                var tonight = new TonightUserControl();
                // A reading of the play records asked before the test may still come in and forget it: read again then
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    InstallViewModel.Instance.PlayRecords[9721] = new PlayRecord(9721, DateTime.UtcNow.AddDays(-3), 120);
                    await tonight.LoadAsync();
                    if (InstallViewModel.Instance.PlayRecords.ContainsKey(9721))
                        break;
                }
                tonight.FindControl<Avalonia.Controls.Primitives.ToggleButton>("uiNeverPlayed")!.IsChecked = true;
                var genre = tonight.FindControl<Avalonia.Controls.ComboBox>("uiGenre")!;
                genre.SelectedItem = "Racing";
                for (int i = 0; i < 10; i++)
                {
                    tonight.Propose();
                    Assert.Equal(9722, tonight.Shown?.ID);
                }
                genre.SelectedItem = "Puzzle";
                tonight.Propose();
                Assert.Null(tonight.Shown);// the puzzle game was played
            }
            finally
            {
                Uninstall(9721, 9722);
            }
        }

        [AvaloniaFact]
        public async Task Community_ShowsWhatThePlayersPlayNow_AndLately()
        {
            var session = await TestSession.GetAsync();
            Game game = NewGame(9731, "Activity Arena");
            session.Server.AddGame(game, new byte[16]);
            var zoe = new User { ID = 2, Username = "Zoé", Role = PERMISSION_ROLE.USER, Activated = true, Progresses = Array.Empty<Progress>() };
            game.Metadata!.Cover = new Media { ID = 97311 };
            // Like the server: the progress brings its game without the metadata
            var bare = new Game { ID = game.ID, Title = game.Title, Type = game.Type, EntityVersion = 1 };
            session.Server.Progresses.Enqueue(new Progress { ID = 97310, Game = bare, User = zoe, MinutesPlayed = 90, State = "COMPLETED", LastPlayedAt = DateTime.UtcNow.AddHours(-2) });

            var community = MainWindowViewModel.Instance.Community;
            var model = (CommunityViewModel)community.DataContext!;
            // Its own page under Community, loaded when it is opened
            MainWindowViewModel.Instance.SetActiveControl(MainControl.Activity);
            await TestSession.WaitUntil(() => MainWindowViewModel.Instance.Activity.Items.Any(a => a.Game?.ID == 9731), TimeSpan.FromSeconds(10), "the recent activity page");
            MainWindowViewModel.Instance.SetActiveControl(MainControl.Library);
            var line = Assert.Single(MainWindowViewModel.Instance.Activity.Items, a => a.Game?.ID == 9731);
            Assert.Contains("Zoé", line.Text);
            Assert.Contains("Activity Arena", line.Text);
            Assert.Equal(97311, line.Game.Metadata?.Cover?.ID);// the cover of the feed

            // Zoé starts the game: the server sends her activity
            ActivityService.Instance.Apply(new[] { new PlayerActivity { UserId = 2, State = "PLAYING", GameId = 9731 } }, replaceAll: true);
            await community.ActivityChangedAsync();
            var presence = new PresenceConverter();
            Assert.Equal(gamevault.Localization.Loc.F("Playing {0}", "Activity Arena"), presence.Convert(new object?[] { zoe, model.ActivityVersion }, typeof(string), "text", System.Globalization.CultureInfo.CurrentCulture));
            Assert.Equal(true, presence.Convert(new object?[] { zoe, 0 }, typeof(bool), "hasdot", System.Globalization.CultureInfo.CurrentCulture));
            ActivityService.Instance.Apply(Array.Empty<PlayerActivity>(), replaceAll: true);
            Assert.Equal(false, presence.Convert(new object?[] { zoe, 0 }, typeof(bool), "hasdot", System.Globalization.CultureInfo.CurrentCulture));

            // She hides what she plays: online for the server, her game for an administrator through the service
            ActivityService.Instance.Apply(new[] { new PlayerActivity { UserId = 2, State = "ONLINE" } }, replaceAll: true);
            ActivityService.Instance.ApplyHidden(new[] { new PlayerActivity { UserId = 2, State = "PLAYING", GameId = 9731 } });
            Assert.Equal(gamevault.Localization.Loc.F("Playing {0}", "Activity Arena"), presence.Convert(new object?[] { zoe, 0 }, typeof(string), "text", System.Globalization.CultureInfo.CurrentCulture));
            Assert.Contains(ActivityService.Instance.All, a => a.UserId == 2 && a.IsPlaying);
            ActivityService.Instance.ApplyHidden(null);
            ActivityService.Instance.Apply(Array.Empty<PlayerActivity>(), replaceAll: true);
            Assert.Equal(false, presence.Convert(new object?[] { zoe, 0 }, typeof(bool), "hasdot", System.Globalization.CultureInfo.CurrentCulture));
        }

        [AvaloniaFact]
        public async Task GamePage_ShowsTheFriendsWhoPlayedIt_ThoseOnItNowFirst()
        {
            var session = await TestSession.GetAsync();
            Game game = NewGame(9735, "Friends Fest");
            User Player(int id, string name) => new() { ID = id, Username = name, Role = PERMISSION_ROLE.USER, Activated = true };
            game.Progresses = new List<Progress>
            {
                new() { ID = 1, User = Player(2, "Zoé"), MinutesPlayed = 90, State = "COMPLETED", LastPlayedAt = DateTime.UtcNow.AddDays(-2) },
                new() { ID = 2, User = Player(3, "Léo"), MinutesPlayed = 30, State = "PLAYING", LastPlayedAt = DateTime.UtcNow.AddDays(-1) },
                new() { ID = 3, User = Player(4, "Max"), MinutesPlayed = 0, State = "UNPLAYED" },
            };
            session.Server.AddGame(game, new byte[16]);
            ActivityService.Instance.Apply(new[] { new PlayerActivity { UserId = 2, State = "PLAYING", GameId = 9735 } }, replaceAll: true);
            try
            {
                var page = new GameViewUserControl(game, true);
                MainWindowViewModel.Instance.SetActiveControl(page);
                var model = (GameViewViewModel)page.DataContext!;
                await TestSession.WaitUntil(() => model.UserProgresses != null, TimeSpan.FromSeconds(30), "the players of the game");

                // Zoé plays it now, then the most recent; Max never played it
                Assert.Equal(new[] { "Zoé", "Léo" }, model.UserProgresses!.Select(p => p.User!.Username));
                Assert.True(model.UserProgresses![0].PlayingNow);

                // She stops: the most recent first
                ActivityService.Instance.Apply(Array.Empty<PlayerActivity>(), replaceAll: true);
                await TestSession.WaitUntil(() => model.UserProgresses![0].User!.Username == "Léo", TimeSpan.FromSeconds(10), "the order to follow the activity");
            }
            finally
            {
                ActivityService.Instance.Apply(Array.Empty<PlayerActivity>(), replaceAll: true);
            }
        }

        [AvaloniaFact]
        public async Task AGameAskedFromTheWebPage_IsDownloadedOnTheChosenPC_AndTheOutcomeIsTold()
        {
            var session = await TestSession.GetAsync();
            Game game = NewGame(9736, "Remote Rally"), other = NewGame(9737, "Other PC Racer");
            session.Server.AddGame(game, new byte[16]);
            session.Server.AddGame(other, new byte[16]);
            string thisPc = RemoteInstalls.DeviceId();
            session.Server.RemoteInstalls["a1"] = new(9736, "Remote Rally", thisPc);
            session.Server.RemoteInstalls["b2"] = new(9737, "Other PC Racer", "other-pc-0001");
            session.Server.RemoteInstalls["c3"] = new(99999, "Gone Game", thisPc);
            SanctuaryService.Current = session.Server.Url;
            try
            {
                await RemoteInstalls.CheckAsync();

                Assert.Equal(Environment.MachineName, session.Server.RemoteDevices[thisPc]);// shown on the page to choose it
                await TestSession.WaitUntil(() => DownloadsViewModel.Instance.DownloadedGames.Any(d => d.GetGameId() == 9736), TimeSpan.FromSeconds(30), "the download asked from the web page");
                Assert.Null(MainWindowViewModel.Instance.Popup);// no install location question
                Assert.Equal("started", session.Server.RemoteInstalls["a1"].Status);
                // A game no longer on the server: the page says why
                Assert.Equal(("failed", gamevault.Localization.Loc.T("This game is no longer on the server")), (session.Server.RemoteInstalls["c3"].Status, session.Server.RemoteInstalls["c3"].Message));
                // Asked for another PC: left to it
                Assert.Equal("pending", session.Server.RemoteInstalls["b2"].Status);
                Assert.DoesNotContain(DownloadsViewModel.Instance.DownloadedGames, d => d.GetGameId() == 9737);
            }
            finally
            {
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task AnAdministrator_SeesTheRequestsWaiting_InAPopup()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            try
            {
                session.Server.GameRequests.Enqueue("Hades II");
                session.Server.GameRequests.Enqueue("Blue Prince");
                MainWindowViewModel.Instance.ClosePopup();
                await GameRequestsService.ShowPendingToAdminAsync();

                var popup = Assert.IsType<PendingRequestsUserControl>(MainWindowViewModel.Instance.Popup);
                var listed = popup.FindControl<ItemsControl>("uiRequests")!.ItemsSource!.Cast<PendingGameRequest>().ToList();
                Assert.Contains(listed, r => r.Game == "Hades II");
                Assert.Contains(listed, r => r.Who.StartsWith("zoe " + gamevault.Localization.Loc.T("and 1 other")));
                Assert.Equal(gamevault.Localization.Loc.F("{0} game requests waiting", listed.Count), popup.FindControl<TextBlock>("uiTitle")!.Text);
                if (Environment.GetEnvironmentVariable("SOCIAL_SHOTS") is { Length: > 0 } folder)
                {
                    for (int i = 0; i < 40; i++)// the popup's entrance, played out
                    {
                        await Task.Delay(16);
                        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    }
                    Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(session.Window)!.Save(Path.Combine(folder, "pending-requests.png"));
                }
            }
            finally
            {
                MainWindowViewModel.Instance.ClosePopup();
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task AGameNotFound_IsAskedFor_AndTheRequestIsListed()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            try
            {
                var popup = new GameRequestsUserControl("Outer Wilds");
                MainWindowViewModel.Instance.OpenPopup(popup);
                await popup.SendAsync();

                Assert.Contains("Outer Wilds", session.Server.GameRequests);
                var listed = popup.FindControl<ItemsControl>("uiRequests")!.ItemsSource!.Cast<GameRequestItem>();
                Assert.Contains(listed, r => r.Game == "Outer Wilds" && r.StatusText == gamevault.Localization.Loc.T("Waiting"));
                Assert.Equal("", popup.FindControl<TextBox>("uiGame")!.Text);
            }
            finally
            {
                MainWindowViewModel.Instance.ClosePopup();
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task ANewGameOnTheServer_ShowsInRecentlyAdded_WhenTold_AndOnReload()
        {
            var session = await TestSession.GetAsync();
            var library = MainWindowViewModel.Instance.Library;
            var recent = library.Model.RecentGames;
            bool notify = SettingsViewModel.Instance.NotifyNewGames;
            SettingsViewModel.Instance.NotifyNewGames = true;
            // The games seen before
            Preferences.Set(AppConfigKey.LastSeenGameId, "99000", LoginManager.Instance.GetUserProfile().UserConfigFile);
            try
            {
                Game told = NewGame(99001, "Told Quest");
                told.CreatedAt = DateTime.UtcNow.AddYears(1);
                session.Server.AddGame(told, new byte[1024]);
                await NewGamesNotifier.CheckAsync();
                Assert.Contains(recent, g => g.ID == 99001);

                // Without the notification: the reload button
                SettingsViewModel.Instance.NotifyNewGames = false;
                Game reloaded = NewGame(99002, "Reload Quest");
                reloaded.CreatedAt = DateTime.UtcNow.AddYears(1).AddMinutes(1);
                session.Server.AddGame(reloaded, new byte[1024]);
                library.FindControl<Button>("uiBtnReloadLibrary")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await TestSession.WaitUntil(() => recent.Any(g => g.ID == 99002), TimeSpan.FromSeconds(10), "the new game in recently added after reload");
            }
            finally
            {
                SettingsViewModel.Instance.NotifyNewGames = notify;
                session.Server.RemoveGame(99001);
                session.Server.RemoveGame(99002);
                foreach (Game game in recent.Where(g => g.ID >= 99001).ToList())
                    recent.Remove(game);
            }
        }

        [AvaloniaFact]
        public async Task ANewCover_ShowsInRecentlyAdded_Too()
        {
            await TestSession.GetAsync();
            var library = MainWindowViewModel.Instance.Library;
            var recent = library.Model.RecentGames;
            Game before = NewGame(9751, "Cover Quest");
            recent.Insert(0, before);
            // The banner shows the installed games first: set aside, it shows the recently added ones
            var installed = InstallViewModel.Instance.InstalledGames;
            var aside = installed.ToList();
            installed.Clear();
            try
            {
                library.RefreshGame(before);// the banner is built with it
                Assert.Contains(library.Model.HeroItems, h => ReferenceEquals(h.Game, before));
                Game after = NewGame(9751, "Cover Quest");
                after.Metadata!.Cover = new Media { ID = 6016 };
                library.RefreshGame(after);
                Assert.Equal(6016, recent.Single(g => g.ID == 9751).Metadata!.Cover!.ID);
                // The banner too: same game, same line, but the new cover
                Assert.Contains(library.Model.HeroItems, h => ReferenceEquals(h.Game, after));
                Assert.DoesNotContain(library.Model.HeroItems, h => ReferenceEquals(h.Game, before));
            }
            finally
            {
                foreach (Game game in recent.Where(g => g.ID == 9751).ToList())
                    recent.Remove(game);
                foreach (var install in aside)
                    installed.Add(install);
            }
        }

        [AvaloniaFact]
        public async Task ARequestAdded_IsTold_OnlyOnce()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            string configFile = LoginManager.Instance.GetUserProfile().UserConfigFile;
            Preferences.Set(AppConfigKey.GameRequestStatuses, "", configFile);
            try
            {
                session.Server.GameRequests.Enqueue("Hollow Knight Silksong");
                await GameRequestsService.CheckAsync();// first check: nothing is told
                MainWindowViewModel.Instance.AppBarText = "";

                session.Server.GameRequestStatuses["Hollow Knight Silksong"] = "fulfilled";
                await GameRequestsService.CheckAsync();
                Assert.Equal(gamevault.Localization.Loc.F("'{0}' is now on SanctuaryVault", "Hollow Knight Silksong"), MainWindowViewModel.Instance.AppBarText);

                MainWindowViewModel.Instance.AppBarText = "";
                await GameRequestsService.CheckAsync();
                Assert.Equal("", MainWindowViewModel.Instance.AppBarText);
            }
            finally
            {
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task SaveHistory_ListsTheCloudSaves_NewestAsTheCurrentOne()
        {
            var session = await TestSession.GetAsync();
            Game game = NewGame(9741, "History Quest");
            session.Server.AddGame(game, new byte[16]);
            string directory = Install(session, game, 100);
            Preferences.Set(AppConfigKey.InstallationId, "aaaa-1111", Path.Combine(directory, "gamevault-exec"));
            session.Server.SaveVersions[9741] = new()
            {
                ["1760000000000_aaaa-1111.zip"] = new byte[10],
                ["1760200000000_bbbb-2222.zip"] = new byte[30],
                ["1760100000000_aaaa-1111.zip"] = new byte[20],
            };
            SanctuaryService.Current = session.Server.Url;
            try
            {
                var history = new SaveHistoryUserControl(game, directory);
                await history.LoadAsync();
                Assert.Equal(new[] { "1760200000000_bbbb-2222.zip", "1760100000000_aaaa-1111.zip", "1760000000000_aaaa-1111.zip" }, history.Rows.Select(r => r.Version.Name));
                Assert.True(history.Rows[0].IsCurrent);
                Assert.False(history.Rows[1].IsCurrent);
                Assert.Contains(gamevault.Localization.Loc.T("from another computer"), history.Rows[0].Details);
                Assert.Contains(gamevault.Localization.Loc.T("from this computer"), history.Rows[1].Details);
            }
            finally
            {
                SanctuaryService.Current = SanctuaryService.Url;
                Uninstall(9741);
            }
        }
    }
}
