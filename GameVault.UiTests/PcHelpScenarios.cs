using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using gamevault.Helper;
using gamevault.UserControls;
using System.Text.Json;

namespace GameVault.UiTests
{
    /// <summary>A PC game's page: its known problems from PCGamingWiki, and on Linux how it runs and the player's word on it.</summary>
    public class PcHelpScenarios
    {
        private static object Help(int issues, object? mine = null) => new
        {
            wiki = "https://www.pcgamingwiki.com/wiki/Elden_Ring",
            issues = Enumerable.Range(1, issues).Select(i => new
            {
                kind = i == issues ? "unresolved" : i % 2 == 0 ? "improvement" : "fixed",
                title = $"Problem {i}",
                url = $"https://www.pcgamingwiki.com/wiki/Elden_Ring#Problem_{i}",
            }),
            steamAppId = 1245620,
            protonDb = new { tier = "gold", total = 2116 },
            linux = new
            {
                enabled = true,
                worked = 2,
                failed = 1,
                reports = new[] { new { username = "Peach", worked = false, note = "Écran noir", device = "Steam Deck", at = DateTime.UtcNow } },
                mine,
            },
        };

        [AvaloniaFact]
        public async Task TheKnownProblems_AreListed_TheUnresolvedFirst_AndOnLinuxThePlayerSaysHowItRuns()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            session.Server.PcHelp[9501] = Help(10);
            var panel = new PcHelpPanel();
            var window = new Window { Width = 400, Height = 900, Content = panel };
            try
            {
                window.Show();
                panel.GameId = 9501;
                await TestSession.WaitUntil(() => { Dispatcher.UIThread.RunJobs(); return panel.IsVisible; }, TimeSpan.FromSeconds(5), "the help shown");
                var issues = ((IEnumerable<IssueRow>)panel.FindControl<ItemsControl>("uiIssues")!.ItemsSource!).ToList();
                Assert.Equal(PcHelpPanel.ShownIssues, issues.Count);
                Assert.Equal("Problem 10", issues[0].Title);// not fixed yet: first
                Assert.True(panel.FindControl<Button>("uiMoreIssues")!.IsVisible);

                Assert.Equal(OperatingSystem.IsLinux(), panel.FindControl<StackPanel>("uiLinuxBlock")!.IsVisible);
                if (!OperatingSystem.IsLinux())
                    return;
                Assert.True(panel.FindControl<Button>("uiProton")!.IsVisible);
                Assert.Single((IEnumerable<LinuxReportRow>)panel.FindControl<ItemsControl>("uiReports")!.ItemsSource!);
                var send = panel.FindControl<Button>("uiSend")!;
                Assert.False(send.IsEnabled);// nothing said yet

                panel.FindControl<ToggleButton>("uiWorked")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(send.IsEnabled);
                panel.FindControl<TextBox>("uiNote")!.Text = "  Parfait avec Proton 9 ";
                await panel.SendAsync();
                Assert.True(session.Server.LinuxReportsSent.TryDequeue(out var sent));
                Assert.Equal(9501, sent.Game);
                using JsonDocument body = JsonDocument.Parse(sent.Body);
                Assert.True(body.RootElement.GetProperty("worked").GetBoolean());
                Assert.Equal("Parfait avec Proton 9", body.RootElement.GetProperty("note").GetString());
                Assert.Contains(body.RootElement.GetProperty("device").GetString(), new[] { "Linux", "Steam Deck" });
            }
            finally
            {
                window.Close();
                session.Server.PcHelp.TryRemove(9501, out _);
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task TheAnswerAlreadyGiven_IsShownAgain_AndAnOlderServiceShowsNothing()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            session.Server.PcHelp[9502] = Help(0, new { username = "admin", worked = false, note = "Crash", device = "Linux", at = DateTime.UtcNow });
            var panel = new PcHelpPanel();
            var older = new PcHelpPanel();
            var window = new Window { Width = 400, Height = 900, Content = new StackPanel { Children = { panel, older } } };
            try
            {
                window.Show();
                panel.GameId = 9502;
                older.GameId = 9503;
                await TestSession.WaitUntil(() => { Dispatcher.UIThread.RunJobs(); return panel.IsVisible; }, TimeSpan.FromSeconds(5), "the help shown");
                Assert.True(panel.FindControl<TextBlock>("uiNoIssues")!.IsVisible);
                await older.LoadAsync();
                Assert.False(older.IsVisible);
                if (!OperatingSystem.IsLinux())
                    return;
                Assert.True(panel.FindControl<ToggleButton>("uiFailed")!.IsChecked);
                Assert.Equal("Crash", panel.FindControl<TextBox>("uiNote")!.Text);
            }
            finally
            {
                window.Close();
                session.Server.PcHelp.TryRemove(9502, out _);
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }
    }
}
