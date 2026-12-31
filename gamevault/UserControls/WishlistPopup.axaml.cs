using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GameVault.Core;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    internal sealed record FoundRow(SteamFound Found, bool InList)
    {
        public string Name => Found.Name;
        public string? Image => Found.Image;
        public string AddText => Loc.T(InList ? "In your list" : "Wait for it");
        public bool CanAdd => !InList;
    }

    internal sealed record WishRow(WishGame Game, string When, Game? Library, bool RequestsOn, bool Asked)
    {
        public bool InLibrary => Library != null;
        /// <summary>Out, not on the server: the player can ask for it.</summary>
        public bool CanAsk => Library == null && Game.IsOut && RequestsOn;
        public string AskText => Loc.T(Asked ? "Asked" : "Ask for it");
        public bool AskEnabled => !Asked;
    }

    internal sealed record CalendarRow(CalendarEntry Entry, bool StartsMonth, string Month, string Day, string Who, bool CanAdd);

    /// <summary>The games the player waits for (found on Steam), when they come out, and the server's calendar of the awaited games.</summary>
    public partial class WishlistPopup : UserControl
    {
        private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
        private List<WishGame> mine = new();
        private readonly HashSet<int> asked = new();
        private bool requestsOn;
        private int search;

        public WishlistPopup()
        {
            InitializeComponent();
            uiSearch.TextChanged += (_, _) =>
            {
                searchTimer.Stop();
                searchTimer.Start();
            };
            searchTimer.Tick += async (_, _) =>
            {
                searchTimer.Stop();
                await SearchAsync(uiSearch.Text ?? "");
            };
            AttachedToVisualTree += async (_, _) =>
            {
                uiSearch.Focus();
                await LoadAsync();
            };
        }

        /// <summary>The player's list (with what the library has, and what was asked for) and the calendar.</summary>
        internal async Task LoadAsync()
        {
            try
            {
                List<WishGame>? list = await WishlistService.MineAsync();
                uiUnavailable.IsVisible = list == null;
                uiContent.IsVisible = list != null;
                if (list == null)
                    return;
                mine = list;
                List<GameRequestItem>? requests = null;
                try { requests = await GameRequestsService.ListAsync(); }
                catch (Exception ex) { Log.Ignored(ex); }
                requestsOn = requests != null;
                foreach (WishGame game in list.Where(w => requests?.Any(r => r.Status == "pending" && WishlistService.SameGame(r.Game, w.Name)) == true))
                    asked.Add(game.AppId);

                // The library's games, a few searches at a time
                using var gate = new SemaphoreSlim(4);
                Game?[] library = await Task.WhenAll(list.Select(async w =>
                {
                    await gate.WaitAsync();
                    try { return await WishlistService.InLibraryAsync(w.Name); }
                    finally { gate.Release(); }
                }));
                DateTime today = DateTime.Today;
                uiMine.ItemsSource = list.Select((w, i) => new WishRow(w, WishlistService.When(w, today), library[i], requestsOn, asked.Contains(w.AppId))).ToList();
                uiEmpty.IsVisible = list.Count == 0;
                ShowCalendar(await WishlistService.CalendarAsync() ?? new(), today);
                if (uiFound.ItemsSource is IEnumerable<FoundRow> found)
                    uiFound.ItemsSource = found.Select(f => f with { InList = mine.Any(w => w.AppId == f.Found.AppId) }).ToList();
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                Status(Loc.T("The wishlist could not be loaded."));
            }
        }

        private void ShowCalendar(List<CalendarEntry> calendar, DateTime today)
        {
            string me = LoginManager.Instance.GetCurrentUser()?.Username ?? "";
            var rows = new List<CalendarRow>();
            string? lastMonth = null;
            foreach (CalendarEntry entry in calendar)
            {
                string month = MonthOf(entry.Game);
                string day = entry.Game.Release?.Precision == "day" && entry.Game.ReleaseDate is DateTime at
                    ? (at.Date == today ? Loc.T("Today") : at.ToString("d MMM", CultureInfo.CurrentCulture)) : "";
                var players = entry.Players.Select(p => p == me ? Loc.T("You") : p).OrderBy(p => p == Loc.T("You") ? 0 : 1).ToList();
                string who = players.Count <= 3 ? string.Join(", ", players) : Loc.F("{0} and {1} others", string.Join(", ", players.Take(2)), players.Count - 2);
                rows.Add(new CalendarRow(entry, month != lastMonth, month, day, who, !entry.Players.Contains(me)));
                lastMonth = month;
            }
            uiCalendar.ItemsSource = rows;
            uiNoCalendar.IsVisible = rows.Count == 0;
        }

        /// <summary>The calendar's group: "March 2027", "Q2 2027", "2027", or not announced.</summary>
        internal static string MonthOf(WishGame game)
        {
            if (game.ReleaseDate is not DateTime at)
                return Loc.T("Date not announced yet");
            return game.Release!.Precision switch
            {
                "quarter" => Loc.F("Q{0} {1}", (at.Month - 1) / 3 + 1, at.Year),
                "year" => at.Year.ToString(CultureInfo.CurrentCulture),
                _ => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(at.ToString("MMMM yyyy", CultureInfo.CurrentCulture)),
            };
        }

        internal async Task SearchAsync(string text)
        {
            int mineSearch = ++search;
            text = text.Trim();
            if (text.Length < 2)
            {
                uiFound.ItemsSource = null;
                return;
            }
            List<SteamFound> found = await WishlistService.SearchAsync(text);
            if (mineSearch != search)
                return;
            uiFound.ItemsSource = found.Take(6).Select(f => new FoundRow(f, mine.Any(w => w.AppId == f.AppId))).ToList();
            if (found.Count == 0)
                Status(Loc.T("Steam knows no game by this name."));
            else
                uiStatus.IsVisible = false;
        }

        private void Status(string text)
        {
            uiStatus.Text = text;
            uiStatus.IsVisible = true;
        }

        internal async Task AddAsync(int appId)
        {
            try
            {
                await WishlistService.AddAsync(appId);
                uiStatus.IsVisible = false;
                await LoadAsync();
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                Status(ex is InvalidOperationException ? ex.Message : Loc.T("The wishlist could not be changed."));
            }
        }

        private async void Add_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is FoundRow row)
                await AddAsync(row.Found.AppId);
        }

        private async void AddFromCalendar_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is CalendarRow row)
                await AddAsync(row.Entry.Game.AppId);
        }

        private async void Remove_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not WishRow row)
                return;
            try
            {
                await WishlistService.RemoveAsync(row.Game.AppId);
                await LoadAsync();
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                Status(ex is InvalidOperationException ? ex.Message : Loc.T("The wishlist could not be changed."));
            }
        }

        private async void Ask_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is WishRow row)
                await AskAsync(row.Game);
        }

        /// <summary>Asks for a wished game that is out, with its Steam page for the administrators.</summary>
        internal async Task AskAsync(WishGame game)
        {
            try
            {
                await GameRequestsService.AskAsync(game.Name, $"Steam : https://store.steampowered.com/app/{game.AppId}/");
                asked.Add(game.AppId);
                Status(Loc.F("'{0}' is asked for.", game.Name));
                if (uiMine.ItemsSource is IEnumerable<WishRow> rows)
                    uiMine.ItemsSource = rows.Select(r => r.Game.AppId == game.AppId ? r with { Asked = true } : r).ToList();
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                Status(ex is InvalidOperationException ? ex.Message : Loc.T("The request could not be sent."));
            }
        }

        private void Open_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not WishRow { Library: Game game })
                return;
            MainWindowViewModel.Instance.ClosePopup();
            MainWindowViewModel.Instance.SetActiveControl(new GameViewUserControl(game));
        }

        private void Close_Click(object? sender, RoutedEventArgs e) => MainWindowViewModel.Instance.ClosePopup();
    }
}
