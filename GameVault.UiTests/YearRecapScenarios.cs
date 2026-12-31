using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using gamevault.Helper;
using gamevault.UserControls;

namespace GameVault.UiTests
{
    /// <summary>"Your 2026 on the Sanctuary": the player's year on a card, saved as an image to share.</summary>
    public class YearRecapScenarios
    {
        [AvaloniaFact]
        public async Task TheYearsRecap_IsShown_AndSavedAsAnImage()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            session.Server.Recap = new
            {
                year = 2026, minutes = 3725, pcMinutes = 3000, retroMinutes = 725, games = 14,
                top = new[]
                {
                    new { key = "gv:10", name = "Hades", minutes = 1500 },
                    new { key = "snes:5", name = "The Legend of Zelda: A Link to the Past", minutes = 600 },
                    new { key = "gv:11", name = "Celeste", minutes = 90 },
                },
                biggestWeek = new { week = "2026-W47", startsAt = new DateTime(2026, 11, 16), minutes = 840 },
                challenges = 3, achievements = 41, rank = 2, players = 12,
                leaders = new[] { new { username = "Peach", minutes = 5100 }, new { username = "admin", minutes = 3725 }, new { username = "Toad", minutes = 900 } },
            };
            var popup = new YearRecapPopup(2026);
            var window = new Window { Width = 760, Height = 900, Content = popup };
            try
            {
                window.Show();
                await TestSession.WaitUntil(() => { Dispatcher.UIThread.RunJobs(); return popup.FindControl<Border>("uiCard")!.IsVisible; }, TimeSpan.FromSeconds(5), "the recap shown");
                Dispatcher.UIThread.RunJobs();
                Assert.Contains("2026", popup.FindControl<TextBlock>("uiHeading")!.Text);
                Assert.Equal(3, ((IEnumerable<RecapGameRow>)popup.FindControl<ItemsControl>("uiTop")!.ItemsSource!).Count());
                Assert.Contains("12", popup.FindControl<TextBlock>("uiRank")!.Text);
                Assert.Contains("Peach", popup.FindControl<TextBlock>("uiLeaders")!.Text);

                string? file = popup.SaveImage();
                Assert.NotNull(file);
                // The image itself only with real frames (SHOWCASE_DIR): the scenarios draw nothing
                if (ShowcaseScenarios.Enabled)
                {
                    Assert.True(new FileInfo(file!).Length > 10_000);
                    File.Copy(file!, Path.Combine(ShowcaseScenarios.Folder!, "year-recap.png"), true);
                    File.Delete(file!);
                }
            }
            finally
            {
                window.Close();
                session.Server.Recap = null;
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task AnOlderService_SaysTheRecapCouldNotBeMade()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            session.Server.Recap = null;
            var popup = new YearRecapPopup(2026);
            var window = new Window { Width = 760, Height = 600, Content = popup };
            try
            {
                window.Show();
                await popup.LoadAsync();
                Assert.False(popup.FindControl<Border>("uiCard")!.IsVisible);
                Assert.NotEmpty(popup.FindControl<TextBlock>("uiStatus")!.Text!);
            }
            finally
            {
                window.Close();
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [Fact]
        public void TheRecapIsAboutTheYearThatEnds_UntilMidJanuary()
        {
            Assert.Equal(2026, YearRecapPopup.YearShown(new DateTime(2026, 12, 31)));
            Assert.Equal(2026, YearRecapPopup.YearShown(new DateTime(2027, 1, 15)));
            Assert.Equal(2027, YearRecapPopup.YearShown(new DateTime(2027, 1, 16)));
        }
    }
}
