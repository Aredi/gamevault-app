using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using GameVault.Core.Couch;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.UserControls.SettingsComponents;
using gamevault.ViewModels;

namespace GameVault.UiTests
{
    /// <summary>The menu over a game (Start + Back): the volume, a screenshot, the achievements and the messages without leaving it.</summary>
    public class CouchOverlayScenarios
    {
        private static readonly RetroPlatform Nes = new() { Slug = "nes", Name = "NES" };

        private static (CouchUserControl Couch, Window Window) Open()
        {
            var couch = new CouchUserControl();
            var window = new Window { Width = 1920, Height = 1080, Content = couch };
            window.Show();
            window.Activate();
            Dispatcher.UIThread.RunJobs();
            couch.Settings = new CouchSettings();
            couch.Show(Array.Empty<Game>(), new[] { new RetroGame { Id = 40, Name = "Zelda", FileName = "Zelda (E).nes", Platform = Nes } });
            couch.Navigator.Select(couch.Tabs.FindIndex(t => t.Name == "NES"), 0);
            return (couch, window);
        }

        private static void Choose(CouchUserControl couch, string text)
        {
            for (int i = 0; i < 60 && !couch.Overlay!.Current.Text.Contains(text); i++)
                couch.Handle(CouchCommand.Down);
            Assert.Contains(text, couch.Overlay!.Current.Text);
        }

        [AvaloniaFact]
        public async Task TheVolumeAndAScreenshot_FromTheMenuOverAGame()
        {
            await TestSession.GetAsync();
            var started = new List<string>();
            int shots = 0, resumed = 0;
            var (start, take, after) = (CouchSystem.Start, CouchUserControl.TakeScreenshot, CouchUserControl.ScreenshotAfter);
            CouchSystem.Start = (file, arguments) => started.Add($"{file} {string.Join(" ", arguments)}");
            CouchUserControl.TakeScreenshot = () => Interlocked.Increment(ref shots);
            CouchUserControl.ScreenshotAfter = TimeSpan.FromMilliseconds(50);
            var (couch, window) = Open();
            try
            {
                couch.OpenOverlay("Zelda", () => resumed++, () => { }, null, (couch.Current!, DateTime.UtcNow.AddMinutes(-42)));
                // The time, and how long it is played
                Assert.Contains("42", couch.Overlay!.Status);
                Assert.Equal("Zelda", couch.Overlay.Heading);
                // Left and right on another line do nothing
                couch.Handle(CouchCommand.Right);
                Assert.Empty(started);
                Choose(couch, Loc.T("Volume"));
                couch.Handle(CouchCommand.Right);
                couch.Handle(CouchCommand.Left);
                couch.Handle(CouchCommand.Accept);
                if (!OperatingSystem.IsWindows())
                    Assert.Equal(3, started.Count);
                Assert.NotNull(couch.Overlay);

                // The game back on the screen first, then the picture
                Choose(couch, Loc.T("Take a screenshot"));
                couch.Handle(CouchCommand.Accept);
                Assert.Null(couch.Overlay);
                Assert.Equal((1, 0), (resumed, shots));
                await TestSession.WaitUntil(() => shots == 1, TimeSpan.FromSeconds(5), "the screenshot");
                Assert.Null(couch.Overlay);
            }
            finally
            {
                (CouchSystem.Start, CouchUserControl.TakeScreenshot, CouchUserControl.ScreenshotAfter) = (start, take, after);
                window.Close();
            }
        }

        [AvaloniaFact]
        public async Task TheAchievementsLeft_AreReadOverTheGame()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            session.Server.RommLinkable = true;
            RommAccount.ForgetUrl();
            var (couch, window) = Open();
            try
            {
                await new RetroSettingsUserControl().LinkRommAsync(open: false);
                int resumed = 0;
                couch.OpenOverlay("Zelda", () => resumed++, () => { }, null, (couch.Current!, DateTime.UtcNow));
                Choose(couch, Loc.T("Achievements"));
                couch.Handle(CouchCommand.Accept);
                await TestSession.WaitUntil(() => couch.Overlay!.Lines.Any(l => l.Text == Loc.F("{0} of {1}", 1, 2)), TimeSpan.FromSeconds(10), "the achievements");
                // The one left first, the one earned after; then the way back
                Assert.Equal(4, couch.Overlay!.Lines.Count);
                Assert.Equal(new[] { 0.5, 1 }, couch.Overlay.Lines.Skip(1).Take(2).Select(l => l.Opacity));
                // B: the menu, on its line; again: the game
                couch.Handle(CouchCommand.Back);
                Assert.Equal(Loc.T("Achievements"), couch.Overlay.Current.Text);
                Assert.Equal(0, resumed);
                couch.Handle(CouchCommand.Back);
                Assert.Null(couch.Overlay);
                Assert.Equal(1, resumed);
            }
            finally
            {
                window.Close();
                RommAccount.Unlink();
                RommAccount.ForgetUrl();
                session.Server.RommLinkable = false;
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task AMessage_IsAnsweredOverTheGame()
        {
            var session = await TestSession.GetAsync();
            var before = session.Server.Users.ToArray();
            session.Server.Users.Clear();
            session.Server.Users[1] = FakeGameVaultServer.Admin;
            session.Server.Users[2] = new User { ID = 2, Username = "Zoé", Role = PERMISSION_ROLE.USER, Activated = true, Progresses = Array.Empty<Progress>() };
            session.Server.Chat.Clear();
            session.Server.ChatReadAt.Clear();
            session.Server.ChatFrom(2, "Zoé", "tu viens jouer ?");
            SanctuaryService.Current = session.Server.Url;
            await ChatService.Instance.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            var (couch, window) = Open();
            try
            {
                couch.OpenOverlay("Zelda", () => { }, () => { });
                Choose(couch, Loc.T("Messages"));
                Assert.EndsWith("(1)", couch.Overlay!.Current.Text);
                couch.Handle(CouchCommand.Accept);
                await TestSession.WaitUntil(() => couch.Overlay.Lines[0].Text == "Zoé (1)", TimeSpan.FromSeconds(10), "the conversation");
                couch.Handle(CouchCommand.Accept);
                await TestSession.WaitUntil(() => couch.Overlay.Lines[0].Text == "tu viens jouer ?", TimeSpan.FromSeconds(10), "the message");
                // On the first answer, under the message; the message is read
                Assert.Equal(Loc.T("On my way!"), couch.Overlay.Current.Text);
                await TestSession.WaitUntil(() => ChatService.Instance.TotalUnread == 0, TimeSpan.FromSeconds(5), "the message read");
                couch.Handle(CouchCommand.Accept);
                await TestSession.WaitUntil(() => couch.Overlay.Lines.Count > 1 && couch.Overlay.Lines[1].Detail?.StartsWith(Loc.T("You")) == true, TimeSpan.FromSeconds(10), "the answer sent");
                Assert.Equal(Loc.T("On my way!"), session.Server.Chat["d-1-2"][^1].Text);
                // B twice: the conversations, then the menu
                couch.Handle(CouchCommand.Back);
                Assert.Equal("Zoé", couch.Overlay.Lines[0].Text);
                couch.Handle(CouchCommand.Back);
                Assert.Equal(Loc.T("Messages"), couch.Overlay.Current.Text);
            }
            finally
            {
                couch.Handle(CouchCommand.Back);
                window.Close();
                session.Server.Chat.Clear();
                session.Server.ChatReadAt.Clear();
                await ChatService.Instance.RefreshAsync();
                Dispatcher.UIThread.RunJobs();
                SanctuaryService.Current = SanctuaryService.Url;
                session.Server.Users.Clear();
                foreach (var (id, user) in before)
                    session.Server.Users[id] = user;
            }
        }
    }
}
