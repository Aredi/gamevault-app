using GameVault.Core;
using GameVault.Core.Couch;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    /// <summary>
    /// The code of a profile (see <see cref="CouchPin"/>), asked on the login screen: ten digits in a row, left and right,
    /// A types. Chosen on the same screen, from the settings.
    /// </summary>
    public partial class CouchUserControl
    {
        private enum PinStep { None, ComeIn, Choose, Repeat }
        private PinStep pinStep;
        private string pinTyped = "", pinFirst = "", pinPrompt = "";
        private int pinKey;
        private readonly List<CouchKey> pinKeys = "1234567890".Select(c => new CouchKey { Text = c.ToString() }).ToList();
        internal bool PinAsked => pinStep != PinStep.None;

        private static string PinOf(string? configFile)
        {
            try { return string.IsNullOrEmpty(configFile) ? "" : Preferences.Get(AppConfigKey.CouchPin, configFile); }
            catch (Exception ex) { Log.Ignored(ex); return ""; }
        }

        private static string? MyConfigFile
        {
            get
            {
                try { return LoginManager.Instance.GetUserProfile()?.UserConfigFile; }
                catch (Exception ex) { Log.Ignored(ex); return null; }
            }
        }

        private void AskPin(PinStep step, string prompt)
        {
            pinStep = step;
            pinTyped = "";
            pinPrompt = prompt;
            uiPinKeys.ItemsSource = pinKeys;
            uiPin.IsVisible = true;
            ShowPin();
        }

        private void ClosePin()
        {
            pinStep = PinStep.None;
            pinTyped = pinFirst = "";
            pinKey = 0;
            uiPin.IsVisible = false;
        }

        private void ShowPin()
        {
            for (int i = 0; i < pinKeys.Count; i++)
                pinKeys[i].IsSelected = i == pinKey;
            uiPinDots.Text = new string('●', pinTyped.Length) + new string('○', CouchPin.Length - pinTyped.Length);
            uiLoginPrompt.Text = pinPrompt;
            string style = ButtonStyle;
            string help = Loc.F("{0}: erase · {1}: back", CouchGlyphs.Label(style, "X"), CouchGlyphs.Label(style, "B"));
            if (pinStep == PinStep.ComeIn)
                help += " · " + Loc.F("{0}: code forgotten", CouchGlyphs.Label(style, "START"));
            if (TouchMode)
                help = Loc.T("Touch the dots to erase") + (pinStep == PinStep.ComeIn ? " · " + Loc.T("Code forgotten: touch here") : "");
            uiLoginOthers.Text = help;
        }

        private void HandlePin(CouchCommand command)
        {
            switch (command)
            {
                case CouchCommand.Left or CouchCommand.Right:
                    pinKey = (pinKey + (command == CouchCommand.Left ? -1 : 1) + pinKeys.Count) % pinKeys.Count;
                    Play(CouchSound.Move);
                    ShowPin();
                    break;
                case CouchCommand.Accept: TypePin(pinKeys[pinKey].Text); break;
                case CouchCommand.View: ErasePin(); break;
                case CouchCommand.Back:
                    Play(CouchSound.Back);
                    LeavePin();
                    break;
                case CouchCommand.Menu when pinStep == PinStep.ComeIn: _ = ForgottenPinAsync(LoginProfiles[LoginSelected]); break;
            }
        }

        private void ErasePin()
        {
            if (pinTyped.Length > 0)
                pinTyped = pinTyped[..^1];
            Play(CouchSound.Move);
            ShowPin();
        }

        internal void TypePin(string digit)
        {
            if (!PinAsked)
                return;
            pinTyped += digit;
            pinKey = Math.Max(0, pinKeys.FindIndex(k => k.Text == digit));
            Play(CouchSound.Accept);
            ShowPin();
            if (pinTyped.Length < CouchPin.Length)
                return;
            string typed = pinTyped;
            switch (pinStep)
            {
                case PinStep.ComeIn:
                    LoginProfile chosen = LoginProfiles[LoginSelected];
                    if (CouchPin.Matches(chosen.Pin, typed))
                    {
                        ClosePin();
                        ComeIn(chosen);
                    }
                    else
                    {
                        Play(CouchSound.Edge);
                        AskPin(PinStep.ComeIn, Loc.T("That is not the code"));
                    }
                    break;
                case PinStep.Choose:
                    pinFirst = typed;
                    AskPin(PinStep.Repeat, Loc.T("The same code again"));
                    break;
                case PinStep.Repeat when typed != pinFirst:
                    Play(CouchSound.Edge);
                    AskPin(PinStep.Choose, Loc.T("The two codes are not the same: choose one again"));
                    break;
                case PinStep.Repeat:
                    Preferences.Set(AppConfigKey.CouchPin, CouchPin.Make(typed), LoginProfiles[0].ConfigFile);
                    MainWindowViewModel.Instance.AppBarText = Loc.T("The code will be asked on the login screen");
                    LeavePin();
                    break;
            }
        }

        /// <summary>Back to the profiles; or, a code chosen or not, to the settings it was opened from.</summary>
        private void LeavePin()
        {
            bool choosing = pinStep is PinStep.Choose or PinStep.Repeat;
            ClosePin();
            if (!choosing)
            {
                ShowLoginSelection();
                return;
            }
            uiLogin.IsVisible = false;
            idle.Restart();
            RebuildMenu();
        }

        /// <summary>The profile's password, as this PC keeps it to sign in, takes the code away (offline too).</summary>
        private async Task ForgottenPinAsync(LoginProfile profile)
        {
            string password = "";
            try { password = Preferences.Get(AppConfigKey.Password, profile.ConfigFile, true); }
            catch (Exception ex) { Log.Ignored(ex); }
            if (password.Length == 0)
            {
                // No password kept here (signed in through the browser, no server): the usual interface, where the mode opens without its login screen
                MainWindowViewModel.Instance.AppBarText = Loc.T("Open the living-room mode again from here: the code is removed in its settings, under Start");
                LeaveRequested?.Invoke();
                return;
            }
            string? typed = await App.Instance.MainWindow.ShowInputAsync(Loc.F("Password of {0}", profile.Name), Loc.T("With it, the code is removed."),
                new MetroDialogSettings { AffirmativeButtonText = "OK", NegativeButtonText = "Cancel", IsPassword = true });
            if (typed == null)
                return;
            if (typed != password)
            {
                MainWindowViewModel.Instance.AppBarText = Loc.T("That is not the password");
                return;
            }
            Preferences.DeleteKey(AppConfigKey.CouchPin, profile.ConfigFile);
            profile.Pin = "";
            ClosePin();
            ComeIn(profile);
        }

        /// <summary>The settings' line: a code chosen for the profile signed in, or taken away.</summary>
        private CouchLine PinLine()
        {
            string? file = MyConfigFile;
            bool set = PinOf(file).Length > 0;
            return new CouchLine
            {
                Text = Loc.F("{0}: {1}", Loc.T("Code of your profile"), YesNo(set)),
                Help = Loc.T("Four digits asked on the login screen, which then always shows at start. It keeps the children out of your games here, not out of SanctuaryVault's usual interface."),
                Run = async () =>
                {
                    if (file == null)
                        return;
                    if (!set)
                    {
                        ChoosePin(ProfilesOfThisPc()[0]);
                        return;
                    }
                    if (!await DialogService.ConfirmAsync(Loc.T("Remove the code of your profile?")))
                        return;
                    Preferences.DeleteKey(AppConfigKey.CouchPin, file);
                    RebuildMenu();
                },
            };
        }

        internal void ChoosePin(LoginProfile profile)
        {
            ShowLogin(new List<LoginProfile> { profile });
            AskPin(PinStep.Choose, Loc.F("Choose a code of {0} digits", CouchPin.Length));
        }
    }
}
