using gamevault.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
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
using gamevault.Helper;
using gamevault.Models;
using gamevault.ViewModels;
using GameVault.Core.Library;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    /// <summary>
    /// Interaction logic for LibraryUserControl.xaml
    /// </summary>
    public partial class LibraryUserControl : UserControl
    {
        private LibraryViewModel ViewModel;
        /// <summary>The library's data (showcase rows).</summary>
        internal LibraryViewModel Model => ViewModel;
        private InputTimer inputTimer { get; set; }

        private bool scrollBlocked = false;
        private Guid searchCancellationToken = Guid.Empty;
        public LibraryUserControl()
        {
            InitializeComponent();
            ViewModel = new LibraryViewModel();
            ReportProblemPopup.OfferOnRightClick(this);
            int sortByIndex = 0;
            if (SettingsViewModel.Instance.RetainLibarySortByAndOrderBy)
            {
                try
                {
                    uiFilterOrderBy.IsChecked = Preferences.Get(AppConfigKey.LastLibraryOrderBy, LoginManager.Instance.GetUserProfile().UserConfigFile) == "desc" ? true : false;

                    string lastSortBy = Preferences.Get(AppConfigKey.LastLibrarySortBy, LoginManager.Instance.GetUserProfile().UserConfigFile);

                    for (int i = 0; i < ViewModel.GameFilterSortByValues.Count; i++)
                    {
                        if (ViewModel.GameFilterSortByValues.ElementAt(i).Value == lastSortBy)
                        {
                            sortByIndex = i;
                            break;
                        }
                    }
                }
                catch (Exception ignored) { Log.Ignored(ignored); }
            }
            this.DataContext = ViewModel;
            uiFilterSortBy.SelectedIndex = sortByIndex;
            uiFilterOrderBy.IsCheckedChanged += OrderBy_Changed;
            uiFilterSortBy.SelectionChanged += SelectedGameFilterSortBy_SelectionChanged;
            Loaded += (_, _) => Dispatcher.UIThread.Post(() => sortSelectionReady = true, DispatcherPriority.Background);
            foreach (var selector in new[] { uiFilterGameTypeSelector, uiFilterTagSelector, uiFilterGenreSelector, uiFilterDeveloperSelector, uiFilterPublisherSelector, uiFilterGameStateSelector })
                selector.EntriesUpdated += FilterUpdated;
            uiFilterReleaseDateRangeSelector.EntriesUpdated += FilterUpdated;
            KeyDown += ReloadLibrary_Click;
            uiBtnReloadLibrary.Click += ReloadLibrary_Click;
            uiFilterEarlyAccess.Click += FilterUpdated;
            uiFilterBookmarks.Click += FilterUpdated;
            uiQuickInstalled.Click += FilterUpdated;
            uiQuickUpdates.Click += FilterUpdated;
            InitShowcase();
            uiFilterPlayStatus.SelectedIndex = 0;
            ReloadCollectionNames();
            uiFilterPlayStatus.SelectionChanged += FilterUpdated;
            uiFilterCollection.SelectionChanged += (s, e) =>
            {
                if (!reloadingCollections)
                    FilterUpdated(s, e);
            };
            LibraryData.CollectionsChanged += (_, _) => Dispatcher.UIThread.Post(ReloadCollectionNames);
            PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty && IsVisible)
                    this.Focus();
            };
            InitTimer();
        }
        public async Task LoadLibrary()
        {
            await Search();
            // After the first search: it clears the image queue, the rows below must not lose their covers
            await LoadShowcase();
            _ = PrepareCardsAhead();
            if (!cascaded && IsEffectivelyVisible && ViewModel.GameCards.Count > 0)
            {
                cascaded = true;
                // Once the rows have their cards
                Dispatcher.UIThread.Post(CascadeIn, DispatcherPriority.Background);
            }
        }

        private bool cascaded;

        /// <summary>
        /// The first time the library is shown: each row's first cards rise one after another, from the top. Once per
        /// start of the launcher, only the cards in sight, and they only slide: a fading card is drawn apart at each
        /// frame, which measured 3 ms a frame more on a CPU renderer, sliding costs nothing measurable.
        /// </summary>
        private void CascadeIn()
        {
            // The banner fades its own art in as it loads; faded whole it would be drawn apart, the largest thing of the page
            int rowDelay = 60;
            var rows = new[]
            {
                uiGameInstalls.FindControl<ScrollViewer>("uiInstalledGamesScroll")?.Content as ItemsControl,
                uiRecentScroll.Content as ItemsControl,
            };
            foreach (ItemsControl? row in rows)
            {
                if (row == null || !row.IsEffectivelyVisible || row.ItemCount == 0)
                    continue;
                // Few at once and short: each fading card is drawn apart while it fades
                for (int i = 0; i < Math.Min(row.ItemCount, 6); i++)
                    if (InSight(row.ContainerFromIndex(i)))
                        Motion.Enter(row.ContainerFromIndex(i), rowDelay + i * 50, fromY: 16, durationMs: 300, fade: false);
                rowDelay += 160;
            }
            for (int i = 0; i < 8; i++)
            {
                if (uiServerGamesItemsControl.TryGetElement(i) is Control card && InSight(card))
                    Motion.Enter(card, rowDelay + i * 40, fromY: 16, durationMs: 300, fade: false);
            }
        }

        /// <summary>On the screen now: below the fold nobody sees it come, it is not animated.</summary>
        private bool InSight(Control? control) =>
            control is { IsEffectivelyVisible: true } && control.TranslatePoint(default, uiMainScrollBar) is Point at
            && at.Y < uiMainScrollBar.Viewport.Height && at.X < uiMainScrollBar.Viewport.Width;

        private bool cardsPrepared;

        /// <summary>
        /// A card takes about 10 ms to create, so each new row stalled the first scroll of the library. The cards
        /// the grid will need are created ahead, one at a time while the page is idle, and handed to its pool of
        /// reusable cards: scrolling then only fills them with games.
        /// </summary>
        private async Task PrepareCardsAhead()
        {
            if (cardsPrepared || uiServerGamesItemsControl.ItemTemplate is not IDataTemplate template)
                return;
            cardsPrepared = true;
            await Task.Delay(500);// after the first covers
            var grid = uiServerGamesItemsControl;
            // Not shown yet (another page is open): done on the next load
            if (grid.Bounds.Width == 0 || uiMainScrollBar.Viewport.Height == 0)
            {
                cardsPrepared = false;
                return;
            }
            RecyclePool? pool = RecyclePool.GetPoolInstance(template);
            if (pool == null)
            {
                pool = new RecyclePool();
                RecyclePool.SetPoolInstance(template, pool);
            }
            // The grid keeps about three windows of cards: the visible one and one above and below it
            int columns = Math.Max(1, (int)(grid.Bounds.Width / ((UniformGridLayout)grid.Layout!).MinItemWidth));
            int rows = (int)Math.Ceiling(3 * uiMainScrollBar.Viewport.Height / 330) + 2;
            for (int missing = columns * rows - grid.Children.Count; missing > 0; missing--)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Control card = template.Build(null)!;
                    card.DataContext = null;// as the grid leaves the cards it keeps for later
                    grid.Children.Add(card);
                    pool.PutElement(card, "", grid);
                }, DispatcherPriority.Background);
            }
        }
        public void ShowLibraryError()
        {
            ViewModel.CanLoadServerGames = false;
        }
        private void Search_TextChanged(object? sender, TextChangedEventArgs e)
        {
            inputTimer.Stop();
            inputTimer.Data = ((TextBox)sender).Text;
            ViewModel.SearchText = inputTimer.Data ?? "";
            uiGameInstalls.ApplySearch(inputTimer.Data);
            inputTimer.Start();
        }
        private void InitTimer()
        {
            inputTimer = new InputTimer();
            inputTimer.Interval = TimeSpan.FromMilliseconds(400);
            inputTimer.Tick += InputTimerElapsed;
        }
        private async void InputTimerElapsed(object sender, EventArgs e)
        {
            inputTimer?.Stop();
            await Search();
        }

        private async Task Search()
        {
            Guid currentSearchToken = Guid.NewGuid();
            searchCancellationToken = currentSearchToken;
            ShowResultsTop();

            if (!LoginManager.Instance.IsLoggedIn())
            {
                MainWindowViewModel.Instance.AppBarText = Loc.T("You are offline");
                return;
            }

            string gameSortByFilter = ViewModel.SelectedGameFilterSortBy.Value;
            string gameOrderByFilter = (bool)uiFilterOrderBy.IsChecked ? "DESC" : "ASC";
            ViewModel.GameCards.Clear();
            // The old search's next page must not be added to this one while it loads
            ViewModel.NextPage = null;

            // Collections, played / never played and sorting by play data are resolved here,
            // then sent to the server as a list of game ids.
            bool sortByPlay = gameSortByFilter is LibraryViewModel.LastPlayedSort or LibraryViewModel.MyPlaytimeSort;
            PlayStatusFilter playStatus = ViewModel.SelectedPlayStatus.Value;
            List<PlayRecord> playRecords = new();
            if (sortByPlay || playStatus != PlayStatusFilter.All)
            {
                try { playRecords = await LibraryData.GetMyPlayRecordsAsync(); }
                catch (Exception ex) { MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex); }
            }
            List<int>? collectionIds = null;
            if (!string.IsNullOrEmpty(ViewModel.SelectedCollection) && ViewModel.SelectedCollection != LibraryViewModel.AllCollections)
                collectionIds = LibraryData.Collections.Load().FirstOrDefault(c => c.Name == ViewModel.SelectedCollection)?.GameIds ?? new List<int>();
            // Quick filters: games installed on this computer, installed games with an update
            if (ViewModel.OnlyInstalled || ViewModel.OnlyUpdates)
            {
                IEnumerable<KeyValuePair<Game, string>> installed = InstallViewModel.Instance.InstalledGames.ToList();
                if (ViewModel.OnlyUpdates)
                    installed = installed.Where(g => g.Key != null && InstalledGameState.HasUpdate(g.Key, g.Value));
                var ids = installed.Where(g => g.Key != null).Select(g => g.Key.ID).ToList();
                collectionIds = collectionIds == null ? ids : collectionIds.Intersect(ids).ToList();
            }
            var playedIds = playRecords.Select(r => r.GameId).ToList();
            List<int>? playOrder = null;
            string idFilter;
            if (sortByPlay)
            {
                // Only games with play data can be sorted by it
                playOrder = LibraryQuery.OrderByPlay(playRecords, gameSortByFilter == LibraryViewModel.MyPlaytimeSort, ascending: gameOrderByFilter == "ASC");
                idFilter = LibraryQuery.IdFilter(collectionIds, playStatus == PlayStatusFilter.NeverPlayed ? PlayStatusFilter.NeverPlayed : PlayStatusFilter.Played, playedIds);
                if (playStatus == PlayStatusFilter.NeverPlayed)
                    idFilter = "&filter.id=$eq:-1";
            }
            else
            {
                idFilter = LibraryQuery.IdFilter(collectionIds, playStatus, playedIds);
            }
            // By the players' reviews: the whole list, ordered here (the GameVault server does not know them)
            bool sortByReviews = gameSortByFilter == LibraryViewModel.PlayersRatingSort;
            Task<Dictionary<string, SocialRating>>? ratings = sortByReviews ? SocialService.RatingsAsync() : null;
            bool ordersHere = sortByPlay || sortByReviews;
            string serverSort = ordersHere ? "sort_title:ASC" : $"{gameSortByFilter}:{gameOrderByFilter}";
            string filterUrl = @$"{SettingsViewModel.Instance.ServerUrl}/api/games?search={Uri.EscapeDataString(inputTimer.Data ?? "")}&sortBy={serverSort}&limit={(ordersHere ? -1 : 50)}";
            filterUrl = ApplyFilter(filterUrl) + idFilter;

            PaginatedData<Game>? gameResult = await GetGamesData(filterUrl);
            if (currentSearchToken != searchCancellationToken)
                return;
            if (gameResult?.Data != null && playOrder != null)
            {
                var position = playOrder.Select((id, index) => (id, index)).ToDictionary(p => p.id, p => p.index);
                gameResult.Data = gameResult.Data.OrderBy(g => position.TryGetValue(g.ID, out int index) ? index : int.MaxValue).ToArray();
                gameResult.Links.Next = null;
            }
            if (gameResult?.Data != null && ratings != null)
            {
                Dictionary<string, SocialRating> all = await ratings;
                if (currentSearchToken != searchCancellationToken)
                    return;
                gameResult.Data = LibraryQuery.OrderByPlayersRating(gameResult.Data,
                    g => all.TryGetValue(SocialService.GameKey(g), out SocialRating? r) ? (r.Stars, r.Count) : null, ascending: gameOrderByFilter == "ASC").ToArray();
                gameResult.Links.Next = null;
            }

            if (gameResult != null)
            {
                ViewModel.CanLoadServerGames = true;
                ViewModel.TotalGamesCount = gameResult.Meta.TotalItems;
                if (gameResult.Data.Length > 0)
                {
                    ViewModel.NextPage = gameResult.Links.Next;
                    ProcessGamesData(gameResult, currentSearchToken);
                }
                if (ViewModel.SelectedGame == null || !ViewModel.GameCards.Any(g => g?.ID == ViewModel.SelectedGame.ID))
                    ViewModel.SelectedGame = ViewModel.GameCards.FirstOrDefault();
            }
            else
            {
                ViewModel.CanLoadServerGames = false;
            }
        }
        private async void ReloadLibrary_Click(object? sender, EventArgs e)
        {
            if (e is RoutedEventArgs routed && e is not KeyEventArgs)
                routed.Handled = true;

            //Block spamming the reload button and F5 at the same time
            if (uiBtnReloadLibrary.IsEnabled == false || (e is KeyEventArgs keyArgs && keyArgs.Key != Key.F5))
                return;

            uiBtnReloadLibrary.IsEnabled = false;
            await Search();
            await LoadShowcase();
            if (e is KeyEventArgs { Key: Key.F5 })
            {
                await MainWindowViewModel.Instance.Library.GetGameInstalls().RestoreInstalledGames();
            }
            uiBtnReloadLibrary.IsEnabled = true;
        }
        public InstallUserControl GetGameInstalls()
        {
            return uiGameInstalls;
        }
        private async Task<PaginatedData<Game>?> GetGamesData(string url)
        {
            try
            {
                string gameList = await WebHelper.GetAsync(url);
                return JsonSerializer.Deserialize<PaginatedData<Game>>(gameList);
            }
            catch (Exception ex)
            {
                MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex);
                return null;
            }
        }
        /// <summary>Adds the games of a page, unless another search started since it was asked (its cards would mix in).</summary>
        private void ProcessGamesData(PaginatedData<Game> gameResult, Guid search)
        {
            if (search != searchCancellationToken)
                return;
            foreach (Game game in gameResult.Data)
                ViewModel.GameCards.Add(game);
        }
        private void Hyperlink_RequestNavigate(object? sender, RoutedEventArgs e)
        {
            try
            {
                string url = (string)((Control)sender!).Tag!;
                PlatformInfo.OpenUrl(url);
                e.Handled = true;
            }
            catch (Exception ex) { MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex); }
        }
        private void GameCard_Clicked(object sender, RoutedEventArgs e)
        {
            if (((Control)sender).DataContext is not Game game)
                return;
            // Shelf: a click selects, the panel shows the game (double click or Enter opens it)
            if (ViewModel.ShowShelfPanel || ViewModel.IsShelfMode && ViewModel.IsWide)
            {
                ViewModel.SelectedGame = game;
                return;
            }
            OpenGame(game);
        }
        private void GameCard_DoubleTapped(object? sender, TappedEventArgs e)
        {
            if (ViewModel.IsShelfMode && ((Control)sender!).DataContext is Game game)
                OpenGame(game);
        }
        private void OpenGame_Click(object? sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (((Control)sender!).DataContext is Game game)
                OpenGame(game);
        }
        private static void OpenGame(Game game) => MainWindowViewModel.Instance.SetActiveControl(new GameViewUserControl(game));

        private void Filter_Click(object? sender, RoutedEventArgs e)
        {
            e.Handled = true;
            ViewModel.FilterVisibility = !ViewModel.FilterVisibility;
        }
        private void OpenFilterIfClosed(object? sender)
        {
            // The quick filters are next to the search: only the other filters open the panel
            if (sender == uiFilterBookmarks || sender == uiFilterEarlyAccess || sender == uiQuickInstalled || sender == uiQuickUpdates || sender == uiFilterSortBy || sender == uiFilterOrderBy)
                return;
            if (ViewModel.FilterVisibility == false)
            {
                ViewModel.FilterVisibility = true;
            }
        }
        private async void ClearAllFilters_Click(object? sender, RoutedEventArgs e)
        {
            e.Handled = true;
            ClearAllFilters();
            await Search();
        }
        public void ClearAllFilters()
        {
            uiFilterGameTypeSelector.ClearEntries();
            uiFilterGenreSelector.ClearEntries();
            uiFilterTagSelector.ClearEntries();
            uiFilterGameStateSelector.ClearEntries();
            uiFilterReleaseDateRangeSelector.ClearSelection();
            uiFilterPublisherSelector.ClearEntries();
            uiFilterDeveloperSelector.ClearEntries();
            uiFilterBookmarks.IsChecked = false;
            uiFilterEarlyAccess.IsChecked = false;
            uiFilterPlayStatus.SelectedIndex = 0;
            uiFilterCollection.SelectedIndex = 0;
            ViewModel.OnlyInstalled = false;
            ViewModel.OnlyUpdates = false;

            RefreshFilterCounter();
        }
        private async void Library_ScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            var scroll = (ScrollViewer)sender!;
            double scrollableHeight = scroll.Extent.Height - scroll.Viewport.Height;
            if (scrollableHeight > 0)
            {
                double scrollPercentage = scroll.Offset.Y / scrollableHeight * 100;

                ViewModel.ScrollToTopVisibility = scrollPercentage > 10;

                if (scrollBlocked == false && ViewModel.NextPage != null && scrollPercentage > 90)
                {
                    scrollBlocked = true;
                    Guid search = searchCancellationToken;
                    PaginatedData<Game>? gameResult = await GetGamesData(ViewModel.NextPage);
                    // A new search meanwhile: this page is of the old one, and its next page too
                    if (search != searchCancellationToken)
                    {
                        scrollBlocked = false;
                        return;
                    }
                    ViewModel.NextPage = gameResult?.Links.Next;
                    if (gameResult == null || gameResult.Data == null)
                    {
                        MainWindowViewModel.Instance.AppBarText = Loc.T("Failed to load next Page");
                        scrollBlocked = false;
                        return;
                    }
                    ProcessGamesData(gameResult, search);
                    scrollBlocked = false;
                }
            }
        }
        private void ScrollToTop_Click(object? sender, RoutedEventArgs e)
        {
            uiMainScrollBar.ScrollToHome();
        }

        private async void OrderBy_Changed(object? sender, RoutedEventArgs e)
        {
            Preferences.Set(AppConfigKey.LastLibraryOrderBy, (bool)uiFilterOrderBy.IsChecked ? "desc" : "asc", LoginManager.Instance.GetUserProfile().UserConfigFile);
            await Search();
        }
        private string ApplyFilter(string filter)
        {
            string gameType = uiFilterGameTypeSelector.GetSelectedEntries();
            if (gameType != string.Empty)
            {
                filter += $"&filter.type=$in:{gameType}";
            }
            if (uiFilterEarlyAccess.IsChecked == true)
            {
                filter += "&filter.metadata.early_access=$eq:true";
            }
            if (uiFilterReleaseDateRangeSelector.IsValid())
            {
                filter += $"&filter.metadata.release_date=$btw:{uiFilterReleaseDateRangeSelector.GetYearFrom()}-01-01,{uiFilterReleaseDateRangeSelector.GetYearTo()}-12-31";
            }
            string genres = uiFilterGenreSelector.GetSelectedEntries();
            if (genres != string.Empty)
            {
                filter += $"&filter.metadata.genres.name=$in:{genres}";
            }
            string tags = uiFilterTagSelector.GetSelectedEntries();
            if (tags != string.Empty)
            {
                filter += $"&filter.metadata.tags.name=$in:{tags}";
            }
            string developers = uiFilterDeveloperSelector.GetSelectedEntries();
            if (developers != string.Empty)
            {
                filter += $"&filter.metadata.developers.name=$in:{developers}";
            }
            string publishers = uiFilterPublisherSelector.GetSelectedEntries();
            if (publishers != string.Empty)
            {
                filter += $"&filter.metadata.publishers.name=$in:{publishers}";
            }
            string gameStates = uiFilterGameStateSelector.GetSelectedEntries();
            if (gameStates != string.Empty)
            {
                filter += $"&filter.progresses.state=$in:{gameStates}&filter.progresses.user.id=$eq:{LoginManager.Instance.GetCurrentUser()?.ID}";
            }
            if (uiFilterBookmarks.IsChecked == true)
            {
                filter += $"&filter.bookmarked_users.id=$eq:{LoginManager.Instance.GetCurrentUser()?.ID}";
            }
            return filter;
        }
        private bool sortSelectionReady;
        private void SelectedGameFilterSortBy_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            // Selections made while the page is built (restored sort, binding) do not search;
            // every change made by the user does.
            if (sortSelectionReady)
                FilterUpdated(sender, e);
        }
        private async void FilterUpdated(object? sender, EventArgs e)
        {
            if (sender == uiFilterSortBy)
            {
                Preferences.Set(AppConfigKey.LastLibrarySortBy, ViewModel.SelectedGameFilterSortBy.Value, LoginManager.Instance.GetUserProfile().UserConfigFile);
            }
            OpenFilterIfClosed(sender);
            RefreshFilterCounter();
            await Search();
        }


        /// <summary>"What to play tonight?": a game proposed among the library, with filters.</summary>
        private void AskForGame_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            MainWindowViewModel.Instance.OpenPopup(new GameRequestsUserControl(uiSearch.Text?.Trim() ?? ""));
        }
        private void Wishlist_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            MainWindowViewModel.Instance.OpenPopup(new WishlistPopup());
        }
        private void RandomGame_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            MainWindowViewModel.Instance.OpenPopup(new TonightUserControl());
        }
        private readonly HashSet<int> busyCards = new HashSet<int>();
        private async void CardSettings_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            try
            {
                int cardId = ((Game)((Control)sender).DataContext!).ID;
                if (!busyCards.Add(cardId))
                    return;

                try
                {
                    string result = await WebHelper.GetAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/games/{((Game)((Control)sender).DataContext).ID}");
                    Game resultGame = JsonSerializer.Deserialize<Game>(result);
                    MainWindowViewModel.Instance.OpenPopup(new GameSettingsUserControl(resultGame) { Width = 1200, Height = 800, Margin = new Thickness(50) });
                }
                catch (Exception ex)
                {
                    MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex);
                }
                busyCards.Remove(cardId);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private async void CardBookmark_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            try
            {
                int cardId = -((Game)((Control)sender).DataContext!).ID - 1;
                if (!busyCards.Add(cardId))
                {
                    ((ToggleButton)sender).IsChecked = !((ToggleButton)sender).IsChecked;
                    return;
                }
                try
                {
                    Game currentGame = (Game)((Control)sender).DataContext;
                    if ((bool)((ToggleButton)sender).IsChecked == false)
                    {
                        await WebHelper.DeleteAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/users/me/bookmark/{currentGame.ID}");
                        currentGame.BookmarkedUsers = new List<User>();
                    }
                    else
                    {
                        await WebHelper.PostAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/users/me/bookmark/{currentGame.ID}", "");
                        currentGame.BookmarkedUsers = new List<User> { LoginManager.Instance.GetCurrentUser()! };
                    }

                }
                catch (Exception ex)
                {
                    string message = WebExceptionHelper.TryGetServerMessage(ex);
                    MainWindowViewModel.Instance.AppBarText = message;
                }
                busyCards.Remove(cardId);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private bool reloadingCollections;
        private void ReloadCollectionNames()
        {
            if (!LoginManager.Instance.IsLoggedIn() && LoginManager.Instance.GetUserProfile() == null)
                return;
            reloadingCollections = true;
            string? selected = ViewModel.SelectedCollection;
            var names = new List<string> { LibraryViewModel.AllCollections };
            try { names.AddRange(LibraryData.Collections.Load().Select(c => c.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)); }
            catch (Exception ex) { Log.Ignored(ex); }
            ViewModel.CollectionNames = names;
            ViewModel.SelectedCollection = names.Contains(selected ?? "") ? selected : LibraryViewModel.AllCollections;
            reloadingCollections = false;
        }
        private void ManageCollections_Click(object sender, RoutedEventArgs e)
        {
            CollectionsFlyout.ShowManager((Control)sender);
        }
        private void RefreshFilterCounter()
        {
            int filterCount = 0;
            filterCount += uiFilterGameTypeSelector.HasEntries() ? 1 : 0;
            filterCount += uiFilterGenreSelector.HasEntries() ? 1 : 0;
            filterCount += uiFilterTagSelector.HasEntries() ? 1 : 0;
            filterCount += uiFilterDeveloperSelector.HasEntries() ? 1 : 0;
            filterCount += uiFilterPublisherSelector.HasEntries() ? 1 : 0;
            filterCount += uiFilterGameStateSelector.HasEntries() ? 1 : 0;
            filterCount += (bool)uiFilterEarlyAccess.IsChecked ? 1 : 0;
            filterCount += (bool)uiFilterBookmarks.IsChecked ? 1 : 0;
            filterCount += ViewModel.OnlyInstalled ? 1 : 0;
            filterCount += ViewModel.OnlyUpdates ? 1 : 0;
            filterCount += uiFilterPlayStatus.SelectedIndex > 0 ? 1 : 0;
            filterCount += uiFilterCollection.SelectedIndex > 0 ? 1 : 0;

            filterCount += (uiFilterReleaseDateRangeSelector.IsValid()) ? 1 : 0;
            ViewModel.FilterCounter = filterCount == 0 ? string.Empty : filterCount.ToString();
        }
        public void RefreshGame(Game gameToRefreshParam)
        {
            Game? gameToRefresh = ViewModel.GameCards.Where(g => g.ID == gameToRefreshParam.ID).FirstOrDefault();
            if (gameToRefresh != null)
            {
                int index = ViewModel.GameCards.IndexOf(gameToRefresh);
                ViewModel.GameCards[index] = null;
                ViewModel.GameCards[index] = gameToRefreshParam;
            }
            // The showcase keeps its own copies of the games (recently added, collections, banner): a new cover shows there too
            for (int i = 0; i < ViewModel.RecentGames.Count; i++)
                if (ViewModel.RecentGames[i].ID == gameToRefreshParam.ID)
                    ViewModel.RecentGames[i] = gameToRefreshParam;
            for (int i = 0; i < ViewModel.CollectionRows.Count; i++)
            {
                CollectionRow row = ViewModel.CollectionRows[i];
                if (row.Games.Any(g => g.ID == gameToRefreshParam.ID))
                    ViewModel.CollectionRows[i] = new CollectionRow { Name = row.Name, Count = row.Count, Games = row.Games.Select(g => g.ID == gameToRefreshParam.ID ? gameToRefreshParam : g).ToList() };
            }
            RebuildHero();
        }


    }
}
