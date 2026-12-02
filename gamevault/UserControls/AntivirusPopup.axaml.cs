using Avalonia.Controls;
using Avalonia.Interactivity;
using gamevault.Helper.Platform;
using gamevault.Localization;
using gamevault.ViewModels;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    public enum AntivirusChoice
    {
        /// <summary>Nothing: the installation stops, the game does not start.</summary>
        Cancel,
        /// <summary>Without asking Defender: the files are fetched again (a launch) or left missing (an installation).</summary>
        Without,
        /// <summary>The folder allowed in Defender, the files taken out of its quarantine.</summary>
        Allow,
        /// <summary>At a launch: the game starts as it is (the player removed the files himself).</summary>
        PlayAnyway,
    }

    /// <summary>Files of a game that an antivirus took away: during its installation, or found at its launch.</summary>
    public partial class AntivirusPopup : UserControl
    {
        private readonly TaskCompletionSource<AntivirusChoice> chosen = new();
        private readonly bool installing;

        public AntivirusPopup() : this("", new List<string>(), false, "") { }

        /// <param name="installing">During the installation (the archive is here: nothing to fetch), else at the launch.</param>
        /// <param name="folder">The folder that would be allowed.</param>
        public AntivirusPopup(string game, List<string> files, bool installing, string folder)
        {
            InitializeComponent();
            this.installing = installing;
            bool defender = Antivirus.CanAskDefender;
            uiFiles.ItemsSource = files;
            if (installing)
            {
                uiTitle.Text = Loc.F("Your antivirus took {0} of '{1}' away", Antivirus.Count(files.Count), game);
                uiText.Text = Loc.T("They were removed while the game was being installed. Without them, it will probably not start.");
                uiStep1.Text = Loc.F("1. The folder {0} is allowed in Microsoft Defender. Windows asks for your consent.", folder);
                uiStep2.Text = Loc.T("2. The files come back out of the quarantine, else the archive is extracted again. Nothing is downloaded.");
                uiAllow.Content = Loc.T("Allow the folder and go on");
                uiWithout.Content = Loc.T("Install without them");
                uiCancel.Content = Loc.T("Stop the installation");
            }
            else
            {
                uiTitle.Text = Loc.F("'{0}' can not start", game);
                uiText.Text = Loc.F("Files of the game are no longer in its folder ({0}). They were there at the installation: your antivirus probably took them away.", Antivirus.Count(files.Count));
                uiStep1.Text = Loc.F("1. The folder {0} is allowed in Microsoft Defender. Windows asks for your consent.", folder);
                uiStep2.Text = Loc.T("2. The files come back out of Defender's quarantine. The ones still missing are downloaded again, only them.");
                uiAllow.Content = Loc.T("Repair and play");
                uiWithout.Content = defender ? Loc.T("Put them back without allowing") : Loc.T("Download them again and play");
                uiCancel.Content = Loc.T("Play anyway");
            }
            // No Defender to ask (Linux, macOS): the files can only be fetched again
            uiSteps.IsVisible = uiCaution.IsVisible = uiAllow.IsVisible = defender;
            uiWithout.IsVisible = defender || !installing;
            if (!defender && !installing)
                uiWithout.Classes.Set("action", true);
        }

        /// <summary>Shown over the window until the player chooses; closed, it is a cancel.</summary>
        public static Task<AntivirusChoice> AskAsync(string game, List<string> files, bool installing, string folder)
        {
            var popup = new AntivirusPopup(game, files, installing, folder);
            MainWindowViewModel.Instance.OpenPopup(popup);
            popup.DetachedFromVisualTree += (_, _) => popup.chosen.TrySetResult(AntivirusChoice.Cancel);
            return popup.chosen.Task;
        }

        internal void Choose(AntivirusChoice choice)
        {
            chosen.TrySetResult(choice);
            MainWindowViewModel.Instance.ClosePopup();
        }

        private void Cancel_Click(object? sender, RoutedEventArgs e) => Choose(installing ? AntivirusChoice.Cancel : AntivirusChoice.PlayAnyway);
        private void Without_Click(object? sender, RoutedEventArgs e) => Choose(AntivirusChoice.Without);
        private void Allow_Click(object? sender, RoutedEventArgs e) => Choose(AntivirusChoice.Allow);
    }
}
