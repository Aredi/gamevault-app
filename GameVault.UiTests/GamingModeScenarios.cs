using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using GameVault.Core;
using GameVault.Core.Couch;
using gamevault.Helper;
using gamevault.Helper.Platform;
using gamevault.Localization;
using gamevault.Models;
using gamevault.UserControls;

namespace GameVault.UiTests
{
    /// <summary>The client started from Steam's Gaming Mode (the Steam Deck): the living-room mode by itself, and the way out of it.</summary>
    public class GamingModeScenarios
    {
        [AvaloniaFact]
        public async Task InSteamsGamingMode_TheLivingRoomModeOpensByItself_AndIsLeftForTheUsualInterface()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var session = await TestSession.GetAsync();
            var window = session.Window;
            WindowState before = window.WindowState;
            string chosen = Preferences.Get(AppConfigKey.CouchAtStart, ProfileManager.ProfileConfigFile);
            string? desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"), steam = Environment.GetEnvironmentVariable("SteamGamepadUI");
            void From(string? session, string? gamepadUi)
            {
                Environment.SetEnvironmentVariable("XDG_CURRENT_DESKTOP", session);
                Environment.SetEnvironmentVariable("SteamGamepadUI", gamepadUi);
            }
            void OpenMenu()
            {
                window.EnterCouch();
                // Another scenario may have left the mode with a menu open: Start would only close it
                if (window.uiCouch.Navigator.Screen == CouchScreen.Menu)
                    window.uiCouch.Handle(CouchCommand.Menu);
                window.uiCouch.Handle(CouchCommand.Menu);
            }
            try
            {
                // Nothing chosen: a desktop opens on the desktop (SteamOS's too), the Gaming Mode in the living-room mode
                Preferences.DeleteKey(AppConfigKey.CouchAtStart, ProfileManager.ProfileConfigFile);
                From("KDE", null);
                Assert.False(PlatformInfo.IsGamingMode);
                Assert.False(CouchUserControl.StartsHere);
                From("KDE", "1");
                Assert.True(CouchUserControl.StartsHere);
                From("gamescope", null);
                Assert.True(CouchUserControl.StartsHere);

                // Left from its menu: the usual interface, on the whole screen (one window at a time there)
                OpenMenu();
                Assert.True(window.IsCouchShown);
                CouchLine leave = window.uiCouch.MenuLines.Single(l => l.Text == Loc.T("Leave the living-room mode"));
                Assert.DoesNotContain(window.uiCouch.MenuLines, l => l.Text == Loc.T("Back to the desktop"));
                Assert.Contains(window.uiCouch.MenuLines, l => l.Text == Loc.T("Quit SanctuaryVault"));
                await leave.Run();
                Dispatcher.UIThread.RunJobs();
                Assert.False(window.IsCouchShown);
                Assert.True(window.uiDesktop.IsVisible);
                Assert.Equal(WindowState.FullScreen, window.WindowState);

                // And back to it from the bar
                window.uiCouchButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.True(window.IsCouchShown);
                window.LeaveCouch();

                // The player's choice stays, in the Gaming Mode too
                CouchUserControl.StartsHere = false;
                Assert.False(CouchUserControl.StartsHere);
                From("KDE", null);
                CouchUserControl.StartsHere = true;
                Assert.True(CouchUserControl.StartsHere);
                OpenMenu();
                Assert.Contains(window.uiCouch.MenuLines, l => l.Text == Loc.T("Back to the desktop"));
            }
            finally
            {
                window.LeaveCouch();
                window.WindowState = before;
                From(desktop, steam);
                if (chosen.Length > 0)
                    Preferences.Set(AppConfigKey.CouchAtStart, chosen, ProfileManager.ProfileConfigFile);
                else
                    Preferences.DeleteKey(AppConfigKey.CouchAtStart, ProfileManager.ProfileConfigFile);
            }
        }
    }
}
