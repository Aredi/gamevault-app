using Avalonia.Controls;
using Avalonia.Media.Imaging;
using GameVault.Core;
using GameVault.Core.Couch;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using gamevault.Windows;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace gamevault.UserControls
{
    /// <summary>A profile of this PC on the login screen: its name, its server, its avatar.</summary>
    internal sealed class LoginProfile : ViewModelBase
    {
        public string RootDir { get; init; } = "";
        public string Name { get; init; } = "";
        public string Server { get; init; } = "";
        public string Initial => Name.Length > 0 ? Name[..1].ToUpper(CultureInfo.CurrentCulture) : "?";
        /// <summary>The profile signed in now: its avatar as the client shows it.</summary>
        public bool IsCurrent { get; init; }
        public User? AvatarData { get; init; }
        /// <summary>Another profile's avatar, as it was kept on this PC.</summary>
        public Bitmap? Avatar { get; init; }
        /// <summary>Its settings' file, where its code is.</summary>
        public string ConfigFile { get; init; } = "";
        /// <summary>What is kept of its code; empty: none is asked.</summary>
        public string Pin { get; set; } = "";
        private string levelText = "";
        /// <summary>The player's level, for the profile signed in.</summary>
        public string LevelText { get => levelText; set { if (levelText != value) { levelText = value; OnPropertyChanged(); } } }
        private bool isSelected;
        public bool IsSelected { get => isSelected; set { if (isSelected != value) { isSelected = value; OnPropertyChanged(); } } }
    }

    /// <summary>
    /// The login screen, as Aniki ReMake's: shown when the mode opens with the client, and from the menu to change of
    /// profile. The time and the date, the profiles of this PC (left and right), "press A" to come in.
    /// </summary>
    public partial class CouchUserControl
    {
        internal List<LoginProfile> LoginProfiles { get; private set; } = new();
        internal int LoginSelected { get; private set; }
        internal bool LoginShown => uiLogin.IsVisible;

        /// <summary>Signs in with another profile of this PC (the tests look at which instead): the client's login window takes it.</summary>
        internal static Action<string, string> SwitchProfile { get; set; } = (rootDir, name) =>
        {
            Preferences.Set(AppConfigKey.LastUserProfile, rootDir, ProfileManager.ProfileConfigFile);
            // The mode opens again with the other profile, without asking it to log in a second time
            skipLoginOnce = true;
            comeBack = true;
            // The screen stays the mode's: a dark curtain while the client signs in, the login window only if it asks something
            switchCurtain = SwitchCurtain(name);
            switchCurtain.Show();
            var mainWindow = (MainWindow)App.Instance.MainWindow!;
            var loginWindow = new LoginWindow { Opacity = 0 };
            loginWindow.NeedsThePlayer += () =>
            {
                loginWindow.Opacity = 1;
                CloseSwitchCurtain();
                loginWindow.Activate();
            };
            loginWindow.Closed += (_, _) => CloseSwitchCurtain();
            App.Instance.MainWindow = loginWindow;
            loginWindow.Show();
            mainWindow.Dispose();
        };

        private static bool skipLoginOnce, comeBack;
        private static Window? switchCurtain;

        /// <summary>The mode was left for another profile: the next main window opens in it (once).</summary>
        internal static bool TakeComeBack()
        {
            bool back = comeBack;
            comeBack = false;
            return back;
        }

        /// <summary>The new main window is there, or the login window asks something: the curtain goes.</summary>
        internal static void CloseSwitchCurtain()
        {
            Window? curtain = switchCurtain;
            switchCurtain = null;
            curtain?.Close();
        }

        private static Window SwitchCurtain(string name) => new()
        {
            SystemDecorations = SystemDecorations.None,
            WindowState = WindowState.FullScreen,
            Topmost = true,
            ShowInTaskbar = false,
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#05070B")),
            Content = new TextBlock
            {
                Text = Loc.F("Signing in as {0}...", name),
                FontSize = 30, FontWeight = Avalonia.Media.FontWeight.SemiBold, Foreground = Avalonia.Media.Brushes.White, Opacity = 0.85,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            },
        };

        /// <summary>The login screen when the mode opens with the client, unless a profile was just chosen on it.</summary>
        private void ShowLoginAtStart()
        {
            if (skipLoginOnce)
            {
                skipLoginOnce = false;
                return;
            }
            ShowLogin();
        }

        /// <summary>The profiles of this PC, the one signed in first and chosen.</summary>
        private static List<LoginProfile> ProfilesOfThisPc()
        {
            UserProfile? current = null;
            try { current = LoginManager.Instance.GetUserProfile(); }
            catch (Exception ex) { Log.Ignored(ex); }
            var profiles = new List<LoginProfile>
            {
                new()
                {
                    RootDir = current?.RootDir ?? "",
                    Name = LoginManager.Instance.GetCurrentUser()?.Username ?? current?.Name ?? "",
                    Server = HostOf(SettingsViewModel.Instance.ServerUrl),
                    IsCurrent = true,
                    ConfigFile = current?.UserConfigFile ?? "",
                    Pin = PinOf(current?.UserConfigFile),
                    AvatarData = MainWindowViewModel.Instance.UserAvatar,
                },
            };
            try
            {
                foreach (UserProfile other in ProfileManager.GetUserProfiles().Where(p => p.RootDir != current?.RootDir))
                {
                    Bitmap? avatar = null;
                    try
                    {
                        // Shown 160 wide: not the whole picture
                        if (!string.IsNullOrEmpty(other.UserCacheAvatar) && File.Exists(other.UserCacheAvatar))
                        {
                            using FileStream stream = File.OpenRead(other.UserCacheAvatar);
                            avatar = Bitmap.DecodeToWidth(stream, 200);
                        }
                    }
                    catch (Exception ex) { Log.Ignored(ex); }
                    profiles.Add(new LoginProfile { RootDir = other.RootDir, Name = other.Name ?? "", Server = HostOf(other.ServerUrl), Avatar = avatar, ConfigFile = other.UserConfigFile, Pin = PinOf(other.UserConfigFile) });
                }
            }
            catch (Exception ex) { Log.Ignored(ex); }
            return profiles;
        }

        private static string HostOf(string? url) => Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ? uri.Host : url ?? "";

        /// <param name="profiles">The profiles to show (the tests give theirs); none: those of this PC.</param>
        internal void ShowLogin(List<LoginProfile>? profiles = null)
        {
            ClosePin();
            LoginProfiles = profiles ?? ProfilesOfThisPc();
            LoginSelected = 0;
            uiLoginProfiles.ItemsSource = LoginProfiles;
            if (Level != null)
                foreach (LoginProfile profile in LoginProfiles.Where(p => p.IsCurrent))
                    profile.LevelText = uiLevelText.Text ?? "";
            ShowLoginBackground();
            ShowLoginSelection();
            ShowLoginClock();
            uiLogin.IsVisible = true;
            Play(CouchSound.Login);
        }

        /// <summary>Behind it: the game played last, or a background made here, as the customization chose.</summary>
        private void ShowLoginBackground()
        {
            string background = Settings.LoginBackground;
            CouchItem? art = background == "game" ? homeArt : null;
            uiLoginPc.IsVisible = art?.Pc != null;
            if (art?.Pc != null)
                uiLoginPc.Data = art.Pc;
            uiLoginRetro.IsVisible = art?.Retro != null;
            uiLoginRetro.Source = art?.Retro?.Banner;
            FreePictures(uiLoginPack);
            // No game played yet: the aurora
            Control? scene = art != null ? null : background switch
            {
                "folder" => FolderPicture() ?? Aurora(),
                "night" => Night(),
                "synthwave" => Synthwave(),
                "accent" => Accent(),
                _ => Aurora(),
            };
            if (scene != null)
                uiLoginPack.Children.Add(scene);
        }

        private void ShowLoginSelection()
        {
            for (int i = 0; i < LoginProfiles.Count; i++)
                LoginProfiles[i].IsSelected = i == LoginSelected;
            if (PinAsked)
            {
                ShowPin();
                return;
            }
            LoginProfile chosen = LoginProfiles[LoginSelected];
            string a = CouchGlyphs.Label(ButtonStyle, "A");
            uiLoginPrompt.Text = TouchMode ? (chosen.IsCurrent ? Loc.T("Touch the screen to come in") : Loc.F("Touch the screen to sign in as {0}", chosen.Name))
                : chosen.IsCurrent ? Loc.F("Press {0} to come in", a) : Loc.F("Press {0} to sign in as {1}", a, chosen.Name);
            uiLoginOthers.Text = LoginProfiles.Count > 1 && !TouchMode ? Loc.T("Left and right: another profile of this PC") : "";
        }

        private void ShowLoginClock()
        {
            DateTime now = DateTime.Now;
            uiLoginTime.Text = now.ToString("t", CultureInfo.CurrentCulture);
            // The date without the weekday, as the client writes it
            uiLoginDate.Text = now.ToString("d MMMM yyyy", CultureInfo.CurrentCulture);
        }

        /// <summary>The gamepad on the login screen: left and right choose a profile, A comes in with it.</summary>
        private void HandleLogin(CouchCommand command)
        {
            if (PinAsked)
            {
                HandlePin(command);
                return;
            }
            switch (command)
            {
                case CouchCommand.Left when LoginSelected > 0:
                case CouchCommand.Right when LoginSelected < LoginProfiles.Count - 1:
                    LoginSelected += command == CouchCommand.Left ? -1 : 1;
                    Play(CouchSound.Move);
                    ShowLoginSelection();
                    break;
                case CouchCommand.Left or CouchCommand.Right:
                    Play(CouchSound.Edge);
                    break;
                case CouchCommand.Accept or CouchCommand.Menu:
                    LoginProfile chosen = LoginProfiles[LoginSelected];
                    if (chosen.Pin.Length > 0)
                    {
                        Play(CouchSound.Panel);
                        AskPin(PinStep.ComeIn, Loc.F("Code of {0}", chosen.Name));
                    }
                    else
                        ComeIn(chosen);
                    break;
            }
        }

        /// <summary>The mode with the profile signed in, or the client signs in with another one.</summary>
        private void ComeIn(LoginProfile chosen)
        {
            if (chosen.IsCurrent)
            {
                Play(CouchSound.Open);
                uiLogin.IsVisible = false;
                idle.Restart();
            }
            else
            {
                Play(CouchSound.Launch);
                SwitchProfile(chosen.RootDir, chosen.Name);
            }
        }

        /// <summary>A finger or a mouse on the login screen: a profile (chosen, then come in with), a digit of its code, the help of a forgotten one.</summary>
        private void PointedLogin(Avalonia.Visual? source)
        {
            if (DialogService.Current != null)
                return;
            if (PinAsked)
            {
                if ((source as Control)?.DataContext is CouchKey key)
                    TypePin(key.Text);
                else if (ReferenceEquals(source, uiLoginOthers))
                    HandlePin(CouchCommand.Menu);
                return;
            }
            if ((source as Control)?.DataContext is not LoginProfile profile || LoginProfiles.IndexOf(profile) is not (>= 0 and int index))
                return;
            if (index == LoginSelected)
            {
                HandleLogin(CouchCommand.Accept);
                return;
            }
            LoginSelected = index;
            Play(CouchSound.Move);
            ShowLoginSelection();
        }
    }
}
