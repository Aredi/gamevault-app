using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using GameVault.Core.Couch;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.ViewModels;

namespace GameVault.UiTests
{
    /// <summary>What was lived in a game, in the living-room mode: its captures, its journey, the screensaver of captures; and the code of a profile.</summary>
    public class CouchPastScenarios
    {
        private static readonly RetroPlatform Nes = new() { Slug = "nes", Name = "NES" };

        private static (CouchUserControl Couch, Window Window) Open(IEnumerable<RetroGame> retro)
        {
            var couch = new CouchUserControl();
            var window = new Window { Width = 1920, Height = 1080, Content = couch };
            window.Show();
            window.Activate();
            Dispatcher.UIThread.RunJobs();
            couch.Settings = new CouchSettings();
            couch.Show(Array.Empty<Game>(), retro);
            return (couch, window);
        }

        /// <summary>COUCH_SHOTS=folder: the screens as pictures.</summary>
        private static void Shot(Window window, string name)
        {
            if (Environment.GetEnvironmentVariable("COUCH_SHOTS") is not { Length: > 0 } folder)
                return;
            Dispatcher.UIThread.RunJobs();
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Directory.CreateDirectory(folder);
            Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)!.Save(Path.Combine(folder, name + ".png"));
        }

        private static string Png(string path, SkiaSharp.SKColor color)
        {
            using var bitmap = new SkiaSharp.SKBitmap(320, 180);
            bitmap.Erase(color);
            using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, png.ToArray());
            return path;
        }

        private static void OpenGame(CouchUserControl couch)
        {
            couch.Navigator.Select(couch.Tabs.FindIndex(t => t.Name == "NES"), 0);
            couch.Handle(CouchCommand.Accept);
        }

        [AvaloniaFact]
        public async Task AGamesCaptures_AndItsJourney_AreAmongItsActions()
        {
            var session = await TestSession.GetAsync();
            var game = new RetroGame { Id = 9611, Name = "Past Quest", FileName = "Past Quest.nes", Platform = Nes };
            string shots = Path.Combine(session.LibraryRoot, "couch-shots-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(shots);
            string key = GameCaptures.RetroKey(game);
            string first = Png(Path.Combine(shots, "first.png"), SkiaSharp.SKColors.Teal), last = Path.Combine(shots, "last.mp4");
            File.WriteAllText(last, "mp4");
            GameCaptures.Add(key, first);
            await Task.Delay(20);
            GameCaptures.Add(key, last);
            PlaySessions.RetroPlayed(game, 45);
            var (couch, window) = Open(new[] { game });
            try
            {
                OpenGame(couch);
                await TestSession.WaitUntil(() => couch.Actions.Any(a => a.Text == Loc.T("My journey")), TimeSpan.FromSeconds(10), "the journey's action");

                // The captures, the newest first: left and right go from one to the next
                await couch.Actions.Single(a => a.Text == Loc.F("Captures ({0})", 2)).Run();
                Assert.Equal(CouchMenu.Captures, couch.Menu);
                Assert.True(couch.uiCapturesBoard.IsVisible && !couch.uiMenuBox.IsVisible);
                Assert.True(couch.uiCapturePlay.IsVisible);
                Assert.StartsWith("1 / 2", couch.CaptureText);
                Assert.Contains(couch.Hints, h => h.Value == Loc.T("Open"));
                couch.Handle(CouchCommand.Right);
                Assert.StartsWith("2 / 2", couch.CaptureText);
                Assert.False(couch.uiCapturePlay.IsVisible);
                await TestSession.WaitUntil(() => couch.uiCaptureShown.Source != null, TimeSpan.FromSeconds(10), "the screenshot");
                Shot(window, "captures");
                couch.Handle(CouchCommand.Right);
                Assert.StartsWith("2 / 2", couch.CaptureText);
                couch.Handle(CouchCommand.Back);
                Assert.True(couch.uiDetails.IsVisible && !couch.uiMenu.IsVisible);
                Assert.Null(couch.uiCaptureShown.Source);

                // The journey: the session and the captures; a capture opens large, B comes back to it
                Task opening = couch.Actions.Single(a => a.Text == Loc.T("My journey")).Run();
                Assert.Equal(CouchMenu.Journey, couch.Menu);
                Assert.Contains(couch.MenuLines, l => l.Text.StartsWith(Loc.F("Played for {0}", "")));
                await opening;
                Shot(window, "journey");
                int line = couch.MenuLines.FindIndex(l => l.Text == Loc.T("Screenshot"));
                Assert.True(line > 0);
                couch.Navigator.SelectLine(line);
                couch.Handle(CouchCommand.Accept);
                Assert.Equal(CouchMenu.Captures, couch.Menu);
                Assert.StartsWith("2 / 2", couch.CaptureText);
                couch.Handle(CouchCommand.Back);
                Assert.Equal((CouchMenu.Journey, line), (couch.Menu, couch.Navigator.MenuLine));
                couch.Handle(CouchCommand.Back);
                Assert.True(couch.uiDetails.IsVisible && !couch.uiMenu.IsVisible);

                // The screensaver of the player's captures
                couch.Settings.SaverShows = "captures";
                couch.CheckIdle(TimeSpan.FromHours(1), new Random(1));
                Assert.Equal(CouchUserControl.Curtain.Saver, couch.CurtainShown);
                await TestSession.WaitUntil(() => couch.uiCurtainRetro.Source != null && couch.uiCurtainRetro.IsVisible, TimeSpan.FromSeconds(10), "a capture on the screensaver");
                Shot(window, "saver");
                couch.Handle(CouchCommand.Accept);
                Assert.Equal(CouchUserControl.Curtain.None, couch.CurtainShown);
            }
            finally
            {
                window.Close();
                Directory.Delete(shots, true);
            }
        }

        [AvaloniaFact]
        public async Task AGameNeverPlayed_HasNoJourney()
        {
            await TestSession.GetAsync();
            var (couch, window) = Open(new[] { new RetroGame { Id = 9612, Name = "New Quest", FileName = "New Quest.nes", Platform = Nes } });
            try
            {
                OpenGame(couch);
                await Task.Delay(300);
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(couch.Actions, a => a.Text == Loc.T("My journey"));
            }
            finally { window.Close(); }
        }

        [AvaloniaFact]
        public async Task AProfileWithACode_OpensWithItOnly()
        {
            var session = await TestSession.GetAsync();
            string config = Path.Combine(session.LibraryRoot, "couch-pin-" + Guid.NewGuid().ToString("N"));
            var switched = new List<string>();
            var switchProfile = CouchUserControl.SwitchProfile;
            CouchUserControl.SwitchProfile = (dir, _) => switched.Add(dir);
            var (couch, window) = Open(new[] { new RetroGame { Id = 9613, Name = "Zelda", FileName = "Zelda.nes", Platform = Nes } });
            void Type(string code)
            {
                foreach (char digit in code)
                    couch.HandleKey(Avalonia.Input.Key.D0 + (digit - '0'));
            }
            try
            {
                // Chosen from the settings: typed twice, the same
                couch.ShowSettingsPage("start");
                Assert.Contains(couch.MenuLines, l => l.Text == Loc.F("{0}: {1}", Loc.T("Code of your profile"), Loc.T("No")));
                couch.ChoosePin(new LoginProfile { RootDir = "/parent", Name = "Alex", IsCurrent = true, ConfigFile = config });
                Assert.Equal(Loc.F("Choose a code of {0} digits", 4), couch.uiLoginPrompt.Text);
                Type("0412");
                Type("0413");
                Assert.Equal(Loc.T("The two codes are not the same: choose one again"), couch.uiLoginPrompt.Text);
                Assert.False(File.Exists(config) && File.ReadAllText(config).Contains("CouchPin"));
                Type("0412");
                Type("0412");
                Assert.False(couch.LoginShown);
                Assert.Equal((CouchMenu.Custom, "start"), (couch.Menu, couch.SettingsPage));
                string kept = Preferences.Get(AppConfigKey.CouchPin, config);
                Assert.True(CouchPin.Matches(kept, "0412"));

                // Another profile's login screen: its code first, typed with the gamepad (the row of digits starts on 1)
                List<LoginProfile> Profiles() => new()
                {
                    new() { RootDir = "/kid", Name = "Lou", IsCurrent = true },
                    new() { RootDir = "/parent", Name = "Alex", ConfigFile = config, Pin = kept },
                };
                couch.ShowLogin(Profiles());
                couch.Handle(CouchCommand.Right);
                couch.Handle(CouchCommand.Accept);
                Assert.True(couch.PinAsked);
                Assert.Equal(Loc.F("Code of {0}", "Alex"), couch.uiLoginPrompt.Text);
                Shot(window, "pin");
                couch.Handle(CouchCommand.Left);// the 0, before the 1
                couch.Handle(CouchCommand.Accept);
                Assert.Equal("●○○○", couch.uiPinDots.Text);
                couch.Handle(CouchCommand.View);
                Assert.Equal("○○○○", couch.uiPinDots.Text);
                Type("1111");
                Assert.Equal(Loc.T("That is not the code"), couch.uiLoginPrompt.Text);
                Assert.Empty(switched);
                // B: the profiles; the one without a code comes in at once
                couch.Handle(CouchCommand.Back);
                Assert.True(couch.LoginShown && !couch.PinAsked);
                couch.Handle(CouchCommand.Accept);
                Type("0412");
                Assert.Equal(new[] { "/parent" }, switched);
                couch.Handle(CouchCommand.Left);
                couch.Handle(CouchCommand.Accept);
                Assert.False(couch.LoginShown);

                // Forgotten: the profile's password takes it away
                Preferences.Set(AppConfigKey.Password, "s3cret", config, true);
                couch.ShowLogin(Profiles());
                couch.Handle(CouchCommand.Right);
                couch.Handle(CouchCommand.Accept);
                foreach (var (password, opens) in new[] { ("wrong", false), ("s3cret", true) })
                {
                    couch.Handle(CouchCommand.Menu);
                    await TestSession.WaitUntil(() => DialogService.Current?.Input != null, TimeSpan.FromSeconds(5), "the password's question");
                    Assert.NotEqual('\0', DialogService.Current!.Input!.PasswordChar);
                    DialogService.Current.Input.Text = password;
                    DialogService.Current.Accept();
                    await TestSession.WaitUntil(() => couch.PinAsked != opens && DialogService.Current == null, TimeSpan.FromSeconds(5), "the answer");
                    Assert.Equal(opens ? 2 : 1, switched.Count);
                }
                Assert.Equal("", Preferences.Get(AppConfigKey.CouchPin, config));
            }
            finally
            {
                CouchUserControl.SwitchProfile = switchProfile;
                window.Close();
                File.Delete(config);
            }
        }
    }
}
