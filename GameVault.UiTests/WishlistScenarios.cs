using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using gamevault.Helper;
using gamevault.Models;
using gamevault.UserControls;

namespace GameVault.UiTests
{
    /// <summary>The wishlist: games found on Steam, when they come out, the ones the library has, asking for the others, the server's calendar.</summary>
    public class WishlistScenarios
    {
        private static object Wish(int appId, string name, DateTime? date, bool isOut, string precision = "day") => new
        {
            appId,
            name,
            image = (string?)null,
            dateText = date?.ToString("d MMM, yyyy", System.Globalization.CultureInfo.InvariantCulture) ?? "Coming soon",
            release = date is DateTime d ? new { date = d.ToString("yyyy-MM-dd"), precision } : null,
            isOut,
        };

        private static async Task With(Func<TestSession, Task> scenario)
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            try { await scenario(session); }
            finally
            {
                session.Server.Wished = null;
                session.Server.SteamGames.Clear();
                session.Server.SteamSearch.Clear();
                session.Server.WishCalendar.Clear();
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task TheWishlist_TellsWhenGamesComeOut_OpensTheOnesInTheLibrary_AndAsksForTheOthers()
        {
            await With(async session =>
            {
                DateTime soon = DateTime.Today.AddDays(12);
                session.Server.AddGame(9701, "Hollow Knight: Silksong", GameType.WINDOWS_PORTABLE, new byte[] { 1 }, "Hollow Knight Silksong (W_P).zip");
                session.Server.SteamGames[1030300] = Wish(1030300, "Hollow Knight: Silksong", new DateTime(2025, 9, 4), true);
                session.Server.SteamGames[2000001] = Wish(2000001, "Next Month Quest", soon, false);
                session.Server.SteamGames[2000005] = Wish(2000005, "Already Out Saga", new DateTime(2026, 3, 2), true);
                session.Server.SteamGames[2000009] = Wish(2000009, "Next Month Quest II", null, false);
                session.Server.Wished = new() { 2000001, 1030300, 2000005 };
                session.Server.SteamSearch.Add(new { appId = 2000001, name = "Next Month Quest", image = (string?)null });
                session.Server.SteamSearch.Add(new { appId = 2000009, name = "Next Month Quest II", image = (string?)null });
                session.Server.WishCalendar.Add(new { game = session.Server.SteamGames[2000001], players = new[] { "Peach", "admin" } });

                var popup = new WishlistPopup();
                var window = new Window { Width = 700, Height = 900, Content = popup };
                try
                {
                    window.Show();
                    await popup.LoadAsync();
                    Dispatcher.UIThread.RunJobs();
                    var rows = ((IEnumerable<WishRow>)popup.FindControl<ItemsControl>("uiMine")!.ItemsSource!).ToList();
                    Assert.Equal(3, rows.Count);
                    Assert.Contains("12", rows[0].When);// in 12 days
                    Assert.False(rows[0].CanAsk);// not out yet
                    Assert.True(rows[1].InLibrary);// the library has it: open it
                    Assert.Equal(9701, rows[1].Library!.ID);
                    Assert.True(rows[2].CanAsk);

                    await popup.AskAsync(rows[2].Game);
                    Assert.Contains("Already Out Saga", session.Server.GameRequests);
                    rows = ((IEnumerable<WishRow>)popup.FindControl<ItemsControl>("uiMine")!.ItemsSource!).ToList();
                    Assert.True(rows[2].Asked);

                    // The calendar: the player first among who waits, and nothing to add
                    var calendar = ((IEnumerable<CalendarRow>)popup.FindControl<ItemsControl>("uiCalendar")!.ItemsSource!).ToList();
                    Assert.Equal(gamevault.Localization.Loc.T("You") + ", Peach", Assert.Single(calendar).Who);
                    Assert.False(calendar[0].CanAdd);
                    Assert.True(calendar[0].StartsMonth);

                    // Found on Steam: the one in the list says so, the other is added
                    await popup.SearchAsync("next month");
                    var found = ((IEnumerable<FoundRow>)popup.FindControl<ItemsControl>("uiFound")!.ItemsSource!).ToList();
                    Assert.False(found[0].CanAdd);
                    Assert.True(found[1].CanAdd);
                    await popup.AddAsync(2000009);
                    Assert.Equal(2000009, session.Server.Wished![0]);
                    found = ((IEnumerable<FoundRow>)popup.FindControl<ItemsControl>("uiFound")!.ItemsSource!).ToList();
                    Assert.False(found[1].CanAdd);
                    Assert.Equal(gamevault.Localization.Loc.T("Date not announced yet"),
                        ((IEnumerable<WishRow>)popup.FindControl<ItemsControl>("uiMine")!.ItemsSource!).First().When);

                    // A wished game added to the library is the player's news
                    var added = new List<Game> { new() { ID = 9701, Title = "Hollow Knight: Silksong" }, new() { ID = 9702, Title = "Hollow Knight" } };
                    Assert.Equal(new[] { 9701 }, (await WishlistService.WishedAmongAsync(added)).Select(g => g.ID));
                }
                finally { window.Close(); }
            });
        }

        [AvaloniaFact]
        public async Task AnOlderService_SaysItKeepsNoWishlists()
        {
            await With(async session =>
            {
                var popup = new WishlistPopup();
                var window = new Window { Width = 700, Height = 600, Content = popup };
                try
                {
                    window.Show();
                    await popup.LoadAsync();
                    Assert.True(popup.FindControl<TextBlock>("uiUnavailable")!.IsVisible);
                    Assert.False(popup.FindControl<StackPanel>("uiContent")!.IsVisible);
                }
                finally { window.Close(); }
            });
        }
    }
}
