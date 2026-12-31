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
using gamevault.Converter;
using gamevault.Helper;
using gamevault.Helper.Integrations;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using YoutubeExplode;
using YoutubeExplode.Videos.Streams;

namespace gamevault.UserControls
{
    /// <summary>
    /// Interaction logic for NewGameViewUserControl.xaml
    /// </summary>
    public partial class GameViewUserControl : UserControl
    {
        private GameViewViewModel ViewModel { get; set; }
        private int gameID { get; set; }
        private bool loaded = false;


        private void PlayTrailer_Click(object? sender, RoutedEventArgs e)
        {
            if (ViewModel.Game?.Metadata is GameMetadata metadata && TrailerPopup.HasVideos(metadata))
                TrailerPopup.Open(metadata, ViewModel.Game.Metadata?.Title ?? ViewModel.Game.Title);
        }
        private void PreviousScreenshot_Click(object? sender, RoutedEventArgs e) => ViewModel.MoveScreenshot(-1);
        private void NextScreenshot_Click(object? sender, RoutedEventArgs e) => ViewModel.MoveScreenshot(1);

        public GameViewUserControl(Game game, bool reloadGameObject = true)
        {
            InitializeComponent();
            // A PC game opened on a Mac (from the community): it is Windows', nothing to install or download there
            if (PlatformInfo.IsMac)
                uiActions.IsVisible = false;
            MarkdownLinks.KeepSafe(uiDescription);
            MarkdownLinks.KeepSafe(uiNotes);
            ViewModel = new GameViewViewModel();
            if (false == reloadGameObject)
            {
                ViewModel.Game = game;
            }
            gameID = game.ID;
            this.DataContext = ViewModel;
            uiCaptures.Game = GameCaptures.PcKey(game.ID);
            uiReviews.Game = SocialService.GameKey(game);
            uiPcHelp.GameId = game.ID;
            Loaded += UserControl_Loaded;
            Loaded += (_, _) => ObserveInstallState(true);
            InitLayout();
            Unloaded += (_, _) => ObserveInstallState(false);
            Loaded += (_, _) => ActivityService.Instance.Changed += ActivityChanged;
            Unloaded += (_, _) => ActivityService.Instance.Changed -= ActivityChanged;
            KeyDown += ReloadGameView_Click;
            uiChipsScroll.AddHandler(PointerWheelChangedEvent, (s, e) =>
            {
                if (uiChipsScroll.Extent.Width > uiChipsScroll.Viewport.Width)
                {
                    uiChipsScroll.Offset = new Vector(Math.Max(0, uiChipsScroll.Offset.X - e.Delta.Y * 50), 0);
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
        }
        private async void UserControl_Loaded(object? sender, RoutedEventArgs e)
        {
            this.Focus();
            if (!loaded)
            {
                loaded = true;
                // The page arrives: its art settles, then the cover, the words and the rest come up one after another
                Motion.Settle(uiBackground);
                Motion.Enter(uiCoverFrame, 30);
                Motion.Enter(uiHeaderText, 90);
                Motion.Enter(uiStats, 140);
                Motion.Enter(uiBody, 190, fromY: 24);

                if (ViewModel.Game == null)
                {
                    try
                    {
                        string result = await WebHelper.GetAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/games/{gameID}");
                        ViewModel.Game = JsonSerializer.Deserialize<Game>(result);
                        ShowProgresses();
                    }
                    catch (Exception ex) { Log.Ignored(ex); }
                }
                _ = ShowLanAsync();
                _ = ShowHypervisorAdminAsync();
                _ = ShowArchivePasswordAdminAsync();
                ViewModel.IsInstalled = IsGameInstalled(ViewModel.Game);
                ViewModel.IsDownloaded = IsGameDownloaded(ViewModel.Game);
                ViewModel.IsUpdateAvailable = HasUpdate(ViewModel.Game);
                _ = ShowRemovedFilesAsync();
                _ = ShowAchievementsAsync();
                uiVersions.Show(ViewModel.Game);
                ShowMods();
                PrepareMarkdownElements();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        string gameMetadataTitle = ViewModel?.Game?.Metadata?.Title ?? "";
                        if (gameMetadataTitle == "")
                        {
                            gameMetadataTitle = ViewModel?.Game?.Title ?? "";
                        }
                        ViewModel.CloudSaveMatchTitle = await SaveGameHelper.Instance.SearchForLudusaviGameTitle(gameMetadataTitle);
                    }
                    catch (Exception ignored) { Log.Ignored(ignored); }
                });
            }
        }
        /// <summary>The friends who played the game: those playing it right now first, then the most recent.</summary>
        private void ShowProgresses()
        {
            Game? game = ViewModel.Game;
            if (game?.Progresses == null)
                return;
            int me = LoginManager.Instance.GetCurrentUser()?.ID ?? -1;
            foreach (Progress progress in game.Progresses)
                progress.PlayingNow = ActivityService.Instance.Of(progress.User?.ID ?? -1) is { IsPlaying: true } activity && activity.GameId == game.ID;
            ViewModel.UserProgresses = game.Progresses
                .Where(p => p.User != null && p.User.ID != me && (p.PlayingNow || p.MinutesPlayed > 0))
                .OrderByDescending(p => p.PlayingNow)
                .ThenByDescending(p => p.LastPlayedAt)
                .ToArray();
            // Also called at each activity change: the state the player just picked (not in the game read before) stays
            ViewModel.CurrentUserProgress = game.Progresses.FirstOrDefault(p => p.User?.ID == me) ?? ViewModel.CurrentUserProgress ?? new Progress { MinutesPlayed = 0, State = State.UNPLAYED.ToString() };
        }

        private void ActivityChanged() => Dispatcher.UIThread.Post(() =>
        {
            if (ViewModel.UserProgresses != null)
                ShowProgresses();
        });

        private async void ReloadGameView_Click(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Back();
                return;
            }
            if (e.Key != Key.F5)
                return;

            await ReloadGameView();
        }
        private async Task ReloadGameView()
        {
            this.IsEnabled = false;
            try
            {
                string result = await WebHelper.GetAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/games/{gameID}");
                ViewModel.Game = JsonSerializer.Deserialize<Game>(result);
                ShowProgresses();
            }
            catch (Exception ex) { Log.Ignored(ex); }
            ViewModel.IsInstalled = IsGameInstalled(ViewModel.Game);
            ViewModel.IsDownloaded = IsGameDownloaded(ViewModel.Game);
            ViewModel.IsUpdateAvailable = HasUpdate(ViewModel.Game);
            PrepareMarkdownElements();
            _ = ShowAchievementsAsync();
            uiVersions.Show(ViewModel.Game);
            ShowMods();
            this.IsEnabled = true;
        }
        public void RefreshGame(Game game)
        {
            ViewModel.Game = game;
            PrepareMarkdownElements();
        }

        #region Install state
        // Keeps Play / Install & Play right while the page is open (e.g. after "Install & Play" finished).
        private System.Collections.Specialized.INotifyCollectionChanged? observedInstalledGames;
        private void ObserveInstallState(bool observe)
        {
            InstallViewModel.Instance.PropertyChanged -= InstallViewModel_PropertyChanged;
            DownloadsViewModel.Instance.DownloadedGames.CollectionChanged -= InstallState_CollectionChanged;
            if (observedInstalledGames != null)
                observedInstalledGames.CollectionChanged -= InstallState_CollectionChanged;
            observedInstalledGames = null;
            if (!observe)
                return;
            InstallViewModel.Instance.PropertyChanged += InstallViewModel_PropertyChanged;
            DownloadsViewModel.Instance.DownloadedGames.CollectionChanged += InstallState_CollectionChanged;
            observedInstalledGames = InstallViewModel.Instance.InstalledGames;
            observedInstalledGames.CollectionChanged += InstallState_CollectionChanged;
            RefreshInstallState();
        }
        private void InstallViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(InstallViewModel.InstalledGames))
                ObserveInstallState(true);
        }
        private void InstallState_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RefreshInstallState();
        private void RefreshInstallState() => Dispatcher.UIThread.Post(() =>
        {
            if (ViewModel.Game == null)
                return;
            ViewModel.IsInstalled = IsGameInstalled(ViewModel.Game);
            ViewModel.IsDownloaded = IsGameDownloaded(ViewModel.Game);
            ViewModel.IsUpdateAvailable = HasUpdate(ViewModel.Game);
            uiVersions.Show(ViewModel.Game);
            ShowMods();
        });
        private static bool HasUpdate(Game? game)
        {
            if (game == null)
                return false;
            var installed = InstallViewModel.Instance.InstalledGames.FirstOrDefault(g => g.Key.ID == game.ID);
            return installed.Value != null && InstalledGameState.HasUpdate(game, installed.Value);
        }
        private async void UpdateGame_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Game == null)
                return;
            ((Control)sender).IsEnabled = false;
            // Not queued (offline, no space...): the button stays to try again
            if (await MainWindowViewModel.Instance.Downloads.UpdateGame(ViewModel.Game))
                ViewModel.IsUpdateAvailable = false;
            ((Control)sender).IsEnabled = true;
        }
        #endregion

        /// <summary>The files of the installation an antivirus took away, said before Play fails.</summary>
        internal async Task ShowRemovedFilesAsync()
        {
            uiRemoved.IsVisible = false;
            string? path = InstallViewModel.Instance.InstalledGames.FirstOrDefault(g => g.Key.ID == ViewModel.Game?.ID).Value;
            if (path == null || !Antivirus.CanAskDefender || !SettingsViewModel.Instance.CheckRemovedFiles)
                return;
            List<string> removed = await Antivirus.MissingAsync(path);
            if (removed.Count == 0 || InstallViewModel.Instance.InstalledGames.FirstOrDefault(g => g.Key.ID == ViewModel.Game?.ID).Value != path)
                return;
            uiRemovedTitle.Text = Loc.F("Your antivirus took {0} of this game away", Antivirus.Count(removed.Count));
            uiRemovedFiles.Text = string.Join("\n", removed.Take(4)) + (removed.Count > 4 ? "\n" + Loc.F("and {0} others", removed.Count - 4) : "");
            uiRemovedAllow.IsVisible = Antivirus.CanAskDefender;
            uiRemovedFetch.Classes.Set("action", !Antivirus.CanAskDefender);
            uiRemoved.IsVisible = true;
        }

        private async void RemovedAllow_Click(object? sender, RoutedEventArgs e) => await RepairRemovedAsync(true);
        private async void RemovedFetch_Click(object? sender, RoutedEventArgs e) => await RepairRemovedAsync(false);

        private async Task RepairRemovedAsync(bool allow)
        {
            var installed = InstallViewModel.Instance.InstalledGames.FirstOrDefault(g => g.Key.ID == ViewModel.Game?.ID);
            if (installed.Value == null || ViewModel.Game == null)
                return;
            uiRemoved.IsEnabled = false;
            try
            {
                if (await Antivirus.RepairAsync(ViewModel.Game, installed.Value, allow, play: false))
                    await ShowRemovedFilesAsync();
            }
            finally { uiRemoved.IsEnabled = true; }
        }

        /// <summary>The mods of the game installed here.</summary>
        private void ShowMods()
        {
            string? installation = ViewModel.Game is Game game ? InstallViewModel.Instance.InstalledGames.FirstOrDefault(g => g.Key.ID == game.ID).Value : null;
            uiMods.Show(ViewModel.Game, installation);
        }

        /// <summary>The crack's achievements of the game installed here, and the other players' counts.</summary>
        private async Task ShowAchievementsAsync()
        {
            if (ViewModel.Game is not Game game)
                return;
            string? installation = InstallViewModel.Instance.InstalledGames.FirstOrDefault(g => g.Key.ID == game.ID).Value;
            try { await uiAchievements.LoadAsync(game.ID, installation); }
            catch (Exception ex) { Log.Ignored(ex); }
        }
        private bool IsGameInstalled(Game? game)
        {
            if (game == null)
                return false;
            KeyValuePair<Game, string> result = InstallViewModel.Instance.InstalledGames.Where(g => g.Key.ID == game.ID).FirstOrDefault();
            if (result.Equals(default(KeyValuePair<Game, string>)))
                return false;
            return true;
        }
        private bool IsGameDownloaded(Game? game)
        {
            if (game == null)
                return false;
            return DownloadsViewModel.Instance.DownloadedGames.Where(gameUC => gameUC.GetGameId() == game.ID).Count() > 0;
        }
        private void Back_Click(object? sender, RoutedEventArgs e)
        {
            Back();
        }
        private void Screenshot_Click(object? sender, RoutedEventArgs e)
        {
            if (((Control)sender!).DataContext is string url)
                ViewModel.SelectedScreenshot = url;
        }
        /// <summary>The page takes the color of the cover; narrow windows stack the columns.</summary>
        private void InitLayout()
        {
            uiCover.PropertyChanged += (_, e) =>
            {
                if (e.Property == CacheImage.AccentColorProperty)
                    ViewModel.SetAccent(uiCover.AccentColor);
            };
            SizeChanged += (_, e) => ApplyWidth(e.NewSize.Width);
            uiHeroArt.RenderTransform = heroDepth;
            uiPageScroll.ScrollChanged += (_, _) => FollowScroll();
        }
        /// <summary>Moved by the scroll: the art scrolls slower than the page, as if it were further away.</summary>
        private readonly TranslateTransform heroDepth = new();
        private void FollowScroll()
        {
            double offset = uiPageScroll.Offset.Y;
            // Past the art it is out of sight: nothing to move
            double depth = Math.Min(offset, uiHeroArt.Bounds.Height) * 0.4;
            if (Math.Abs(heroDepth.Y - depth) >= 0.5)
                heroDepth.Y = depth;
        }
        private bool? narrowLayout;
        private void ApplyWidth(double width)
        {
            bool narrow = width < 1100;
            uiContent.Margin = narrow ? new Thickness(24, 200, 24, 40) : new Thickness(44, 250, 44, 48);
            uiTitle.FontSize = width < 900 ? 32 : narrow ? 40 : 50;
            uiCoverFrame.Width = narrow ? 160 : 220;
            uiCoverFrame.Height = narrow ? 240 : 330;
            if (narrowLayout == narrow)
                return;
            narrowLayout = narrow;
            // One column: facts and players below the media and the description
            uiBody.ColumnDefinitions = narrow ? new ColumnDefinitions("*") : new ColumnDefinitions("*,36,330");
            Grid.SetColumn(uiSide, narrow ? 0 : 2);
            Grid.SetRow(uiSide, narrow ? 1 : 0);
            uiSide.Margin = narrow ? new Thickness(0, 28, 0, 0) : new Thickness(0);
        }
        private void Back()
        {
            MainWindowViewModel.Instance.UndoActiveControl();
        }
        private RoomItem? lanRoom;

        /// <summary>Playable in LAN (PCGamingWiki, or an administrator): its badge with its players, its button, and a room of friends playing it.</summary>
        private async Task ShowLanAsync()
        {
            if (ViewModel.Game is not Game game)
                return;
            try
            {
                bool lan = (await RoomsService.LanGamesAsync()).TryGetValue(game.ID, out int? players);
                uiLanChip.IsVisible = uiLanPlay.IsVisible = lan;
                uiLanChipText.Text = players > 1 ? Loc.F("LAN · up to {0} players", players) : Loc.T("Playable in LAN");
                uiLanAdmin.IsVisible = LoginManager.Instance.GetCurrentUser()?.Role == PERMISSION_ROLE.ADMIN;
                uiLanAdmin.IsChecked = lan;
                lanRoom = lan ? (await RoomsService.ListAsync()).FirstOrDefault(r => r.GameId == game.ID && !r.Member && r.Members.Count is > 0 && r.Members.Count < r.MaxMembers) : null;
                uiLanRoom.IsVisible = lanRoom != null;
                if (lanRoom != null)
                    uiLanRoomText.Text = lanRoom.Members.Count == 1
                        ? Loc.F("{0} plays in LAN in {1}", lanRoom.Members[0].UserName, lanRoom.Name)
                        : Loc.Plural(lanRoom.Members.Count - 1, "{0} and {1} other play in LAN in {2}", "{0} and {1} others play in LAN in {2}", lanRoom.Members[0].UserName, lanRoom.Members.Count - 1, lanRoom.Name);
            }
            // The server has no LAN rooms: nothing shown
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <summary>The administrators mark the games using a hypervisor; without the service the box stays hidden.</summary>
        private async Task ShowHypervisorAdminAsync()
        {
            if (ViewModel.Game is not Game game || LoginManager.Instance.GetCurrentUser()?.Role != PERMISSION_ROLE.ADMIN)
                return;
            try
            {
                HypervisorNotice? notice = await HypervisorService.GetAsync();
                uiHypervisorAdmin.IsVisible = notice != null;
                uiHypervisorAdmin.IsChecked = notice?.Games.Contains(game.ID) == true;
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <summary>The administrators give a game its archive's password; without the service the field stays hidden.</summary>
        private async Task ShowArchivePasswordAdminAsync()
        {
            if (ViewModel.Game is not Game game || LoginManager.Instance.GetCurrentUser()?.Role != PERMISSION_ROLE.ADMIN)
                return;
            try
            {
                string? password = await ArchivePasswordService.GetAsync(game.ID, ownOnly: true);
                uiArchivePasswordAdmin.IsVisible = password != null;
                uiArchivePassword.Text = password ?? "";
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        private async void ArchivePasswordSave_Click(object? sender, RoutedEventArgs e)
        {
            if (ViewModel.Game is not Game game)
                return;
            uiArchivePasswordSave.IsEnabled = false;
            try
            {
                string password = uiArchivePassword.Text?.Trim() ?? "";
                await ArchivePasswordService.SetAsync(game.ID, password);
                MainWindowViewModel.Instance.AppBarText = password.Length > 0 ? Loc.T("The archive's password is saved") : Loc.T("The archive's password is removed");
            }
            catch (Exception ex) { MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex); }
            uiArchivePasswordSave.IsEnabled = true;
        }

        private async void HypervisorAdmin_Click(object? sender, RoutedEventArgs e)
        {
            if (ViewModel.Game is not Game game)
                return;
            try { await HypervisorService.SetGameAsync(game.ID, uiHypervisorAdmin.IsChecked == true); }
            catch (Exception ex)
            {
                MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex);
                uiHypervisorAdmin.IsChecked = !uiHypervisorAdmin.IsChecked;
            }
        }

        private void LanPlay_Click(object? sender, RoutedEventArgs e)
        {
            if (RoomsUserControl.Ready())
                MainWindowViewModel.Instance.OpenPopup(new RoomJoinPopup(ViewModel.Game));
        }

        private async void LanRoomJoin_Click(object? sender, RoutedEventArgs e)
        {
            if (lanRoom is not RoomItem room || !RoomsUserControl.Ready())
                return;
            try
            {
                await RoomsService.EnterAsync(node => RoomsService.JoinAsync(room.Id, null, node), text => MainWindowViewModel.Instance.AppBarText = text);
                MainWindowViewModel.Instance.SetActiveControl(MainControl.Rooms);
                await MainWindowViewModel.Instance.Rooms.LoadAsync(room.Id);
            }
            catch (Exception ex) { MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex); }
        }

        private async void LanAdmin_Click(object? sender, RoutedEventArgs e)
        {
            if (ViewModel.Game is not Game game)
                return;
            try
            {
                await RoomsService.SetLanGameAsync(game.ID, uiLanAdmin.IsChecked == true);
                await ShowLanAsync();
            }
            catch (Exception ex)
            {
                MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex);
                uiLanAdmin.IsChecked = !uiLanAdmin.IsChecked;
            }
        }

        private async void GamePlay_Click(object sender, RoutedEventArgs e)
        {
            ((Control)sender).IsEnabled = false;
            await InstallUserControl.PlayGame(ViewModel.Game.ID);
            ((Control)sender).IsEnabled = true;
        }
        private void GameSettings_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Game == null)
                return;

            MainWindowViewModel.Instance.OpenPopup(new GameSettingsUserControl(ViewModel.Game) { Width = 1200, Height = 800, Margin = new Thickness(50) });
        }
        private async void InstallAndPlay_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Game == null)
                return;
            await MainWindowViewModel.Instance.Downloads.InstallAndPlay(ViewModel.Game);
        }
        private async void GameDownload_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Game == null)
                return;
            await MainWindowViewModel.Instance.Downloads.TryStartDownload(ViewModel.Game);
        }
        private void Collections_Click(object? sender, RoutedEventArgs e)
        {
            if (ViewModel.Game == null || sender is not Control anchor)
                return;
            CollectionsFlyout.ShowForGame(anchor, ViewModel.Game.ID, ViewModel.Game.Title);
        }
        private void Website_Navigate(object? sender, RoutedEventArgs e)
        {
            try
            {
                string? url = ((Control)sender!).Tag as string;
                if (string.IsNullOrEmpty(url))
                    return;
                PlatformInfo.OpenUrl(url);
                e.Handled = true;
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private async void GameState_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (e.RemovedItems.Count == 0 || !LoginManager.Instance.IsLoggedIn())
                return;
            if (e.AddedItems.Count > 0)
            {
                try
                {
                    await WebHelper.PutAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/progresses/user/{LoginManager.Instance.GetCurrentUser().ID}/game/{gameID}", System.Text.Json.JsonSerializer.Serialize(new Progress() { State = ViewModel.CurrentUserProgress.State }));
                }
                catch (Exception ex)
                {
                    string msg = WebExceptionHelper.TryGetServerMessage(ex);
                    MainWindowViewModel.Instance.AppBarText = msg;
                }
            }
        }
        private void ShowProgressUser_Click(object? sender, PointerReleasedEventArgs e)
        {
            Progress selectedProgress = ((Control)sender).DataContext as Progress;
            if (selectedProgress != null)
            {
                MainWindowViewModel.Instance.Community.ShowUser(selectedProgress.User);
            }
        }
        private void GameTitle_Click(object? sender, PointerReleasedEventArgs e)
        {
            try
            {
                SettingsViewModel.Instance.ShowMappedTitle = !SettingsViewModel.Instance.ShowMappedTitle;
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private async void Bookmark_Click(object sender, RoutedEventArgs e)
        {
            if (((Control)sender).Tag as string == "busy")
            {
                ((ToggleButton)sender).IsChecked = !((ToggleButton)sender).IsChecked;
                return;
            }
            ((Control)sender).Tag = "busy";
            try
            {
                if ((bool)((ToggleButton)sender).IsChecked == false)
                {
                    await WebHelper.DeleteAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/users/me/bookmark/{ViewModel.Game.ID}");
                    ViewModel.Game.BookmarkedUsers = new List<User>();
                }
                else
                {
                    await WebHelper.PostAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/users/me/bookmark/{ViewModel.Game.ID}", "");
                    ViewModel.Game.BookmarkedUsers = new List<User> { LoginManager.Instance.GetCurrentUser()! };
                }
                MainWindowViewModel.Instance.Library.RefreshGame(ViewModel.Game);
            }
            catch (Exception ex)
            {
                string message = WebExceptionHelper.TryGetServerMessage(ex);
                MainWindowViewModel.Instance.AppBarText = message;
            }
            ((Control)sender).Tag = "";
        }
        private void Genre_Clicked(object sender, RoutedEventArgs e)
        {
            try
            {
                GenreMetadata data = (GenreMetadata)((Control)sender).DataContext;
                MainWindowViewModel.Instance.Library.ClearAllFilters();
                MainWindowViewModel.Instance.Library.uiFilterGenreSelector.SetEntries(new Pill[] { new Pill() { ID = data.ID, Name = data.Name, ProviderDataId = data.ProviderDataId } });
                MainWindowViewModel.Instance.SetActiveControl(MainControl.Library);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private void Tag_Clicked(object sender, RoutedEventArgs e)
        {
            try
            {
                TagMetadata data = (TagMetadata)((Control)sender).DataContext;
                MainWindowViewModel.Instance.Library.ClearAllFilters();
                MainWindowViewModel.Instance.Library.uiFilterTagSelector.SetEntries(new Pill[] { new Pill() { ID = data.ID, Name = data.Name, ProviderDataId = data.ProviderDataId } });
                MainWindowViewModel.Instance.SetActiveControl(MainControl.Library);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private void Developer_Clicked(object? sender, PointerReleasedEventArgs e)
        {
            try
            {
                DeveloperMetadata data = (DeveloperMetadata)((Control)sender).DataContext;
                MainWindowViewModel.Instance.Library.ClearAllFilters();
                MainWindowViewModel.Instance.Library.uiFilterDeveloperSelector.SetEntries(new Pill[] { new Pill() { ID = (int)data.ID!, Name = data.Name, ProviderDataId = data.ProviderDataId } });
                MainWindowViewModel.Instance.SetActiveControl(MainControl.Library);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private void Publisher_Clicked(object? sender, PointerReleasedEventArgs e)
        {
            try
            {
                PublisherMetadata data = (PublisherMetadata)((Control)sender).DataContext;
                MainWindowViewModel.Instance.Library.ClearAllFilters();
                MainWindowViewModel.Instance.Library.uiFilterPublisherSelector.SetEntries(new Pill[] { new Pill() { ID = (int)data.ID!, Name = data.Name, ProviderDataId = data.ProviderDataId } });
                MainWindowViewModel.Instance.SetActiveControl(MainControl.Library);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private void GameType_Clicked(object sender, RoutedEventArgs e)
        {
            try
            {
                MainWindowViewModel.Instance.Library.ClearAllFilters();
                MainWindowViewModel.Instance.Library.uiFilterGameTypeSelector.SetEntries(new Pill[] { new Pill() { OriginName = ViewModel.Game.Type.ToString(), Name = (string)new EnumDescriptionConverter().Convert(ViewModel.Game.Type, null, null, null) } });
                MainWindowViewModel.Instance.SetActiveControl(MainControl.Library);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private void Recommend_Click(object? sender, RoutedEventArgs e)
        {
            if (ViewModel.Game is Game game)
                MainWindowViewModel.Instance.OpenPopup(new RecommendPopup(ChatGame.Of(game, invite: false)));
        }

        private void Share_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string shareLink = $"gamevault://show?gameid={ViewModel?.Game?.ID}";
                ClipboardHelper.SetText(shareLink);
                MainWindowViewModel.Instance.AppBarText = Loc.T("Sharelink copied to clipboard");
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private async void BackupCloudSaves_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!LoginManager.Instance.IsLoggedIn())
                {
                    MainWindowViewModel.Instance.AppBarText = CloudSaveStatus.Offline;
                    return;
                }
                MainWindowViewModel.Instance.AppBarText = Loc.T("Uploading Savegame to the Server...");
                ((Control)sender).IsEnabled = false;
                string status = await SaveGameHelper.Instance.BackupSaveGame(ViewModel!.Game!.ID, force: true);
                MainWindowViewModel.Instance.AppBarText = status;
            }
            catch
            {
                MainWindowViewModel.Instance.AppBarText = CloudSaveStatus.BackupFailed;
            }
            ((Control)sender).IsEnabled = true;
        }
        private async void RestoreCloudSaves_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                MainWindowViewModel.Instance.AppBarText = Loc.T("Syncing cloud save...");
                ((Control)sender).IsEnabled = false;
                string installationDir = InstallViewModel.Instance.InstalledGames.First(g => g.Key.ID == ViewModel!.Game!.ID).Value;
                string status = await SaveGameHelper.Instance.RestoreBackup(ViewModel!.Game!.ID, installationDir, force: true);
                MainWindowViewModel.Instance.AppBarText = status;
            }
            catch
            {
                MainWindowViewModel.Instance.AppBarText = CloudSaveStatus.RestoreFailed;
            }
            ((Control)sender).IsEnabled = true;
        }
        private void ChooseExecutable_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel?.Game == null)
                return;
            var installed = InstallViewModel.Instance.InstalledGames.FirstOrDefault(g => g.Key?.ID == ViewModel.Game.ID);
            if (installed.Value == null)
                return;
            MainWindowViewModel.Instance.OpenPopup(new ChooseExecutableUserControl(ViewModel.Game, installed.Value));
        }
        private void ReportProblem_Click(object? sender, RoutedEventArgs e)
        {
            if (ViewModel?.Game != null)
                ReportProblemPopup.Open(ViewModel.Game);
        }

        private async void MoveGame_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel?.Game != null)
                await GameMover.MoveAsync(ViewModel.Game);
        }
        private void SaveHistory_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel?.Game == null)
                return;
            var installed = InstallViewModel.Instance.InstalledGames.FirstOrDefault(g => g.Key?.ID == ViewModel.Game.ID);
            if (installed.Value == null)
                return;
            MainWindowViewModel.Instance.OpenPopup(new SaveHistoryUserControl(ViewModel.Game, installed.Value));
        }
        #region Markdown        
        private void PrepareMarkdownElements()
        {
            try
            {
                if (ViewModel?.Game?.Metadata?.Description != null)
                {
                    ViewModel.DescriptionMarkdown = ViewModel.Game.Metadata.Description;
                }
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
            try
            {
                if (ViewModel?.Game?.Metadata?.Notes != null)
                {
                    ViewModel.NotesMarkdown = ViewModel.Game.Metadata.Notes;
                }
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }

        #endregion

    }
}