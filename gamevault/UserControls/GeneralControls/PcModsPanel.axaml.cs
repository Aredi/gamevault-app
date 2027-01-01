using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GameVault.Core;
using GameVault.Core.Library;
using gamevault.Helper;
using gamevault.Helper.Integrations;
using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.Globalization;
using System.Linq;

namespace gamevault.UserControls
{
    internal sealed record PcModRow(PcMod Mod)
    {
        public string Name => Mod.Name;
        public string Detail => Loc.F("Installed on {0}", Mod.At.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.CurrentCulture))
            + " · " + (Mod.Files.Count == 1 ? Loc.T("1 file") : Loc.F("{0} files", Mod.Files.Count))
            + " · " + (Mod.Source switch { "thunderstore" => "Thunderstore", "nexus" => "Nexus Mods", _ => "GameBanana" })
            + (Mod.Version is { Length: > 0 } version ? " · " + version : "");
    }

    /// <summary>
    /// A PC game's mods on its page, when it is installed here: the ones put by SanctuaryVault, taken away in one
    /// click (the game's files they replaced come back), more found on GameBanana, Thunderstore or Nexus Mods. Nothing changes while the game runs.
    /// </summary>
    public partial class PcModsPanel : UserControl
    {
        private Game? game;
        private string? installation;

        public PcModsPanel()
        {
            InitializeComponent();
            void Refresh(string changed)
            {
                if (changed == installation)
                    Dispatcher.UIThread.Post(Show);
            }
            // A mod put from the popup while the page was hidden: shown again as it is now
            AttachedToVisualTree += (_, _) =>
            {
                PcModsService.Changed += Refresh;
                Show();
            };
            DetachedFromVisualTree += (_, _) => PcModsService.Changed -= Refresh;
        }

        /// <summary>Shown for this game installed in this folder; hidden when it is not installed here.</summary>
        internal void Show(Game? game, string? installation)
        {
            this.game = game;
            this.installation = installation;
            Show();
        }

        private void Show()
        {
            IsVisible = game != null && installation != null && System.IO.Directory.Exists(installation);
            if (!IsVisible || game == null || installation == null)
                return;
            try
            {
                var mods = PcModsService.Installed(installation);
                uiMods.ItemsSource = mods.Select(m => new PcModRow(m)).ToList();
                uiEmpty.IsVisible = mods.Count == 0;
                uiCount.Text = mods.Count switch { 0 => "", 1 => Loc.T("1 installed"), _ => Loc.F("{0} installed", mods.Count) };
                bool playing = GameTimeTracker.IsRunning(game.ID, installation);
                uiMods.IsEnabled = uiFind.IsEnabled = !playing;
                uiStatus.Text = playing ? Loc.T("The mods change once the game is closed.") : "";
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                uiStatus.Text = ex.Message;
            }
        }

        private void Find_Click(object? sender, RoutedEventArgs e)
        {
            if (game != null && installation != null)
                MainWindowViewModel.Instance.OpenPopup(new ModsPopup(new PcModTarget(game, installation)));
        }

        private async void Remove_Click(object? sender, RoutedEventArgs e)
        {
            if (game == null || installation == null || sender is not Control { DataContext: PcModRow row })
                return;
            if (!await DialogService.ConfirmAsync(Loc.F("Remove {0}? Its files leave the game's folder and the game's own files it replaced come back.", row.Name)))
                return;
            try { PcModsService.Remove(game, installation, row.Mod.Id); }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                MainWindowViewModel.Instance.AppBarText = ex.Message;
            }
            Show();
        }
    }
}
