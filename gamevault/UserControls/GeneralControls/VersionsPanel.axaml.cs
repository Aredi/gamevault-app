using Avalonia.Controls;
using Avalonia.Interactivity;
using GameVault.Core;
using GameVault.Core.Library;
using gamevault.Converter;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    internal sealed record VersionRow(GameVersionFile File, ServerVersion Version, bool IsNewest, bool IsInstalled, bool GameInstalled, bool IsAdmin)
    {
        public string Label => GameVersions.Label(Version);
        public string Detail
        {
            get
            {
                var parts = new List<string>();
                if (Version.Size > 0)
                    parts.Add(GameSizeConverter.Text(Version.Size));
                if (Version.AddedAt is DateTime at)
                    parts.Add(Loc.F("added on {0}", at.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.CurrentCulture)));
                return string.Join(" · ", parts);
            }
        }
        public bool CanInstall => !IsInstalled;
        /// <summary>Installed: goes back (or up) to it; not installed: installs it.</summary>
        public string InstallText => Loc.T(!GameInstalled ? "Install this version" : IsNewest ? "Update to it" : "Go back to it");
        /// <summary>An administrator frees the room of an old version; the newest stays (it is what everyone downloads).</summary>
        public bool CanDelete => IsAdmin && !IsNewest;
    }

    /// <summary>A game's versions on the server when it has several: the player installs an older one (or the newest again).</summary>
    public partial class VersionsPanel : UserControl
    {
        private Game? game;

        public VersionsPanel()
        {
            InitializeComponent();
        }

        internal IReadOnlyList<VersionRow> Rows => (uiVersions.ItemsSource as IReadOnlyList<VersionRow>) ?? Array.Empty<VersionRow>();

        /// <summary>Shown when the server keeps more than one version of <paramref name="shown"/>.</summary>
        internal void Show(Game? shown)
        {
            game = shown;
            var files = shown?.Versions?.Where(v => v.Id > 0).ToList() ?? new();
            IsVisible = files.Count > 1;
            uiStatus.IsVisible = false;
            if (!IsVisible)
            {
                uiVersions.ItemsSource = null;
                return;
            }
            string? installation = InstallViewModel.Instance.InstalledGames.FirstOrDefault(g => g.Key.ID == shown!.ID).Value;
            InstalledVersion installed = installation != null ? InstalledGameState.Read(installation) : new InstalledVersion(null, null, null);
            bool admin = LoginManager.Instance.GetCurrentUser()?.Role == PERMISSION_ROLE.ADMIN;
            var byId = files.ToDictionary(f => f.Id);
            uiVersions.ItemsSource = GameVersions.Ordered(files.Select(ToServer).ToList(), shown!.Path)
                .Select(v => new VersionRow(byId[v.Id], v, GameVersions.IsDefault(v, shown.Path), installation != null && GameVersions.IsInstalled(v, installed), installation != null, admin))
                .ToList();
        }

        private static ServerVersion ToServer(GameVersionFile file) =>
            new(file.Id, file.Version, file.FilePath, long.TryParse(file.Size, out long size) ? size : 0, file.IndexedAt ?? file.CreatedAt);

        private void Status(string text)
        {
            uiStatus.Text = text;
            uiStatus.IsVisible = true;
        }

        private async void Install_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not VersionRow row || game == null)
                return;
            if (row.GameInstalled && !row.IsNewest)
            {
                var answer = await App.Instance.MainWindow.ShowMessageAsync(Loc.F("Go back to {0} of {1}?", row.Label, game.Title),
                    Loc.T("Your saves and settings are kept. A save made by a newer version may not be read by an older one: the cloud keeps the ones of before."),
                    MessageDialogStyle.AffirmativeAndNegative, new MetroDialogSettings { AffirmativeButtonText = Loc.T("Go back to it"), NegativeButtonText = Loc.T("Cancel") });
                if (answer != MessageDialogResult.Affirmative)
                    return;
            }
            await InstallAsync(row);
        }

        /// <summary>Downloads that version and installs it (over the installed one, as an update).</summary>
        internal async Task InstallAsync(VersionRow row)
        {
            if (game == null)
                return;
            IsEnabled = false;
            try
            {
                Game chosen = GameDownloadUserControl.ForVersion(game, row.IsNewest ? null : row.File.Id, row.File.Version, row.File.FilePath, row.File.Size);
                if (!row.GameInstalled)
                {
                    if (await MainWindowViewModel.Instance.Downloads.TryStartDownload(chosen) is string refused)
                        Status(refused);
                    return;
                }
                if (!await MainWindowViewModel.Instance.Downloads.UpdateGame(chosen))
                    return;
                if (!row.IsNewest)
                {
                    // The newest is not told again as an update of the version gone back to
                    string configFile = LoginManager.Instance.GetUserProfile().UserConfigFile;
                    var told = Preferences.Get(AppConfigKey.UpdatesNotified, configFile).Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
                    told.Add($"{game.ID}:{game.Path}");
                    Preferences.Set(AppConfigKey.UpdatesNotified, string.Join(";", told.Distinct()), configFile);
                    MainWindowViewModel.Instance.AppBarText = Loc.F("'{0}' goes back to {1}, your saves and settings are kept", game.Title, row.Label);
                }
                Status(Loc.T("Downloading it: see the downloads."));
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                Status(WebExceptionHelper.TryGetServerMessage(ex));
            }
            finally { IsEnabled = true; }
        }

        private async void Delete_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not VersionRow row || game == null)
                return;
            var answer = await App.Instance.MainWindow.ShowMessageAsync(Loc.F("Delete {0} of {1} from the server?", row.Label, game.Title),
                Loc.T("Its file is deleted from the games folder: nobody can go back to it anymore. The players who installed it keep their installation."),
                MessageDialogStyle.AffirmativeAndNegative, new MetroDialogSettings { AffirmativeButtonText = Loc.T("Delete"), NegativeButtonText = Loc.T("Cancel") });
            if (answer == MessageDialogResult.Affirmative)
                await DeleteAsync(row);
        }

        internal async Task DeleteAsync(VersionRow row)
        {
            if (game == null)
                return;
            try
            {
                await WebHelper.DeleteAsync($"{SettingsViewModel.Instance.ServerUrl}/api/game/{game.ID}/versions/{row.File.Id}");
                game.Versions?.RemoveAll(v => v.Id == row.File.Id);
                Show(game);
                Status(Loc.F("{0} is deleted from the server.", row.Label));
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                Status(WebExceptionHelper.TryGetServerMessage(ex));
            }
        }
    }
}
