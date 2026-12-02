using gamevault.Localization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using gamevault.Helper.Platform;
using GameVault.Core;
using gamevault.Models;
using gamevault.ViewModels;
using System.IO;
using GameVault.Core.Compatibility;
using System;
using gamevault.Helper;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Text.Json;
using System.Collections.ObjectModel;
using System.Linq;
using System.Collections.Generic;
using gamevault.Helper.Integrations;
using gamevault.Windows;
using gamevault.UserControls.SettingsComponents;

namespace gamevault.UserControls
{
    /// <summary>
    /// Interaction logic for SettingsUserControl.xaml
    /// </summary>
    public partial class SettingsUserControl : UserControl
    {
        public sealed record SearchHit(string Title, string Tab, TabItem Item, Control Target);

        /// <summary>A setting (its row) or a part of a page (its title) whose text has what was typed, in every tab shown.</summary>
        private List<SearchHit> FindSettings(string text)
        {
            var hits = new List<SearchHit>();
            bool Has(string? value) => value?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true;
            void Walk(object? node, TabItem tab, string tabName)
            {
                switch (node)
                {
                    case SettingRow row:
                        if (Has(row.Title) || Has(row.Hint))
                            hits.Add(new SearchHit(row.Title ?? "", tabName, tab, row));
                        break;
                    case TextBlock title when title.Classes.Contains("h1"):
                        if (Has(title.Text))
                            hits.Add(new SearchHit(title.Text!, tabName, tab, title));
                        break;
                    case Panel panel:
                        foreach (Control child in panel.Children)
                            Walk(child, tab, tabName);
                        break;
                    case Decorator decorator:
                        Walk(decorator.Child, tab, tabName);
                        break;
                    case ContentControl content:
                        Walk(content.Content, tab, tabName);
                        break;
                }
            }
            foreach (TabItem tab in uiTabControl.Items.OfType<TabItem>().Where(t => t.IsVisible))
                Walk(tab.Content, tab, (tab.Header as Panel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "");
            return hits;
        }

        private void Search_TextChanged(object? sender, TextChangedEventArgs e)
        {
            string text = uiSearch.Text?.Trim() ?? "";
            uiSearchResults.IsVisible = text.Length >= 2;
            if (!uiSearchResults.IsVisible)
                return;
            List<SearchHit> hits = FindSettings(text);
            uiSearchHits.ItemsSource = hits;
            uiSearchNothing.IsVisible = hits.Count == 0;
        }

        private void Search_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
                uiSearch.Text = "";
        }

        private void SearchHit_Click(object? sender, RoutedEventArgs e)
        {
            var hit = (SearchHit)((Control)sender!).DataContext!;
            uiSearch.Text = "";
            uiTabControl.SelectedItem = hit.Item;
            Dispatcher.UIThread.Post(() => hit.Target.BringIntoView(), DispatcherPriority.Loaded);
        }

        private SettingsViewModel ViewModel { get; set; }
        private bool loaded = false;
        public SettingsUserControl()
        {
            InitializeComponent();
            ViewModel = SettingsViewModel.Instance;
            this.DataContext = ViewModel;
            uiForkLink.Tag = AppRepository.ReleasesPage.Replace("/releases", "");
            uiForkLinkText.Text = Loc.F("{0}/{1} (unofficial fork)", AppRepository.Owner, AppRepository.Name);
            Loaded += UserControl_Loaded;
        }
        private void ClearImageCache_Clicked(object sender, RoutedEventArgs e)
        {

            try
            {
                Directory.Delete(LoginManager.Instance.GetUserProfile().ImageCacheDir, true);
                Directory.CreateDirectory(LoginManager.Instance.GetUserProfile().ImageCacheDir);
                // The retro covers and screenshots too: nothing else ever empties them
                if (Directory.Exists(RetroService.MediaDirectory))
                    Directory.Delete(RetroService.MediaDirectory, true);
                // The chat's pictures: the service sends them again when a conversation shows them
                if (Directory.Exists(ChatService.PicturesDirectory))
                    Directory.Delete(ChatService.PicturesDirectory, true);
                ViewModel.ImageCacheSize = 0;
                MainWindowViewModel.Instance.AppBarText = Loc.T("Image cache cleared");
            }
            catch
            {
                MainWindowViewModel.Instance.AppBarText = Loc.T("Something went wrong while the image cache was cleared");
            }

        }
        private async void ClearOfflineCache_Clicked(object sender, RoutedEventArgs e)
        {
            MessageDialogResult result = await App.Instance.MainWindow.ShowMessageAsync(Loc.T("Are you sure you want delete the offline cache? \nThis can lead to games not being displayed correctly when you are offline."), "", MessageDialogStyle.AffirmativeAndNegative, new MetroDialogSettings() { AffirmativeButtonText = Loc.T("Yes"), NegativeButtonText = Loc.T("No") });
            if (result == MessageDialogResult.Affirmative)
            {
                try
                {
                    if (File.Exists(LoginManager.Instance.GetUserProfile().IgnoreList))
                    {
                        File.Delete(LoginManager.Instance.GetUserProfile().IgnoreList);
                    }
                    if (File.Exists(LoginManager.Instance.GetUserProfile().OfflineCache))
                    {
                        File.Delete(LoginManager.Instance.GetUserProfile().OfflineCache);
                    }
                    ViewModel.OfflineCacheSize = 0;
                    MainWindowViewModel.Instance.AppBarText = Loc.T("Offline cache cleared");
                }
                catch
                {
                    MainWindowViewModel.Instance.AppBarText = Loc.T("Something went wrong while the offline cache was cleared");
                }
            }
        }
        private void UserControl_Loaded(object? sender, RoutedEventArgs e)
        {
            if (loaded)
                return;

            loaded = true;
            uiAutostartToggle.IsChecked = AutostartHelper.IsEnabled();
            uiAutostartToggle.IsCheckedChanged += AppAutostart_Toggled;
            LoadThemes();
            uiPwExtraction.Text = Preferences.Get(AppConfigKey.ExtractionPassword, LoginManager.Instance.GetUserProfile().UserConfigFile, true);
        }
        private void AppAutostart_Toggled(object? sender, RoutedEventArgs e)
        {
            try
            {
                if (uiAutostartToggle.IsChecked == true)
                    AutostartHelper.Enable();
                else
                    AutostartHelper.Disable();
            }
            catch (Exception ex)
            {
                MainWindowViewModel.Instance.AppBarText = Loc.F("Unable to change autostart: {0}", WebExceptionHelper.TryGetServerMessage(ex));
            }
        }

        private async void TabControl_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (e.Source != uiTabControl)
                return;
            if (uiTabControl.SelectedIndex == 5)
            {
                // Tools may have been installed meanwhile
                uiDetectedTools.Text = ViewModel.DetectedCompatibilityTools;
            }
            if (uiTabControl.SelectedIndex == 3)
            {
                ViewModel.ImageCacheSize = await CalculateDirectorySize(new DirectoryInfo(LoginManager.Instance.GetUserProfile().ImageCacheDir))
                    + await CalculateDirectorySize(new DirectoryInfo(RetroService.MediaDirectory))
                    + await CalculateDirectorySize(new DirectoryInfo(ChatService.PicturesDirectory));
                ViewModel.OfflineCacheSize = (File.Exists(LoginManager.Instance.GetUserProfile().OfflineCache) ? new FileInfo(LoginManager.Instance.GetUserProfile().OfflineCache).Length : 0);
            }
        }
        private async Task<long> CalculateDirectorySize(DirectoryInfo d)
        {
            return await Task<long>.Run(async () =>
            {
                long size = 0;
                try
                {
                    FileInfo[] fis = d.GetFiles();
                    foreach (FileInfo fi in fis)
                    {
                        size += fi.Length;
                    }
                    DirectoryInfo[] dis = d.GetDirectories();
                    foreach (DirectoryInfo di in dis)
                    {
                        size += await CalculateDirectorySize(di);
                    }
                }
                catch (Exception ignored) { Log.Ignored(ignored); }
                return size;
            });
        }

        private void ChangeUserProfile_Click(object sender, RoutedEventArgs e)
        {
            ((Control)sender).IsEnabled = false;
            Preferences.DeleteKey(AppConfigKey.LastUserProfile, ProfileManager.ProfileConfigFile);
            SwitchToLoginWindow();
            ((Control)sender).IsEnabled = true;
        }
        private static void SwitchToLoginWindow()
        {
            var mainWindow = (MainWindow)App.Instance.MainWindow!;
            var loginWindow = new LoginWindow(true);
            App.Instance.MainWindow = loginWindow;
            loginWindow.Show();
            mainWindow.Dispose();
        }
        private async void Logout_Click(object sender, RoutedEventArgs e)
        {
            ((Control)sender).IsEnabled = false;
            MessageDialogResult result = await App.Instance.MainWindow.ShowMessageAsync(Loc.T("Are you sure you want to log out?"), "", MessageDialogStyle.AffirmativeAndNegative, new MetroDialogSettings() { AffirmativeButtonText = Loc.T("Yes"), NegativeButtonText = Loc.T("No") });
            if (result == MessageDialogResult.Affirmative)
            {
                try
                {
                    bool isLoggedInWithSSO = Preferences.Get(AppConfigKey.IsLoggedInWithSSO, LoginManager.Instance.GetUserProfile().UserConfigFile) == "1";
                    Preferences.DeleteKey(AppConfigKey.SessionToken, LoginManager.Instance.GetUserProfile().UserConfigFile);
                    // Offline or refused (an SSO sign-in turned down opens the library offline): this device is logged out all the same
                    try { await WebHelper.PostAsync($"{SettingsViewModel.Instance.ServerUrl}/api/auth/revoke", "{" + $"\"refresh_token\": \"{WebHelper.GetRefreshToken()}\"" + "}"); }
                    catch (Exception ex) { Log.Ignored(ex); }
                    if (!isLoggedInWithSSO)
                    {
                        Preferences.DeleteKey(AppConfigKey.Password, LoginManager.Instance.GetUserProfile().UserConfigFile);
                    }
                    Preferences.DeleteKey(AppConfigKey.LastUserProfile, ProfileManager.ProfileConfigFile);
                    SwitchToLoginWindow();
                }
                catch (Exception ex)
                {
                    MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex);
                }
            }
            ((Control)sender).IsEnabled = true;
        }
        private async void LogoutFromAllDevices_Click(object sender, RoutedEventArgs e)
        {
            ((Control)sender).IsEnabled = false;
            MessageDialogResult result = await App.Instance.MainWindow.ShowMessageAsync(Loc.T("Are you sure you want to log out from all devices?"), "", MessageDialogStyle.AffirmativeAndNegative, new MetroDialogSettings() { AffirmativeButtonText = Loc.T("Yes"), NegativeButtonText = Loc.T("No") });
            if (result == MessageDialogResult.Affirmative)
            {
                try
                {
                    bool isLoggedInWithSSO = Preferences.Get(AppConfigKey.IsLoggedInWithSSO, LoginManager.Instance.GetUserProfile().UserConfigFile) == "1";
                    Preferences.DeleteKey(AppConfigKey.SessionToken, LoginManager.Instance.GetUserProfile().UserConfigFile);
                    await WebHelper.PostAsync($"{SettingsViewModel.Instance.ServerUrl}/api/auth/revoke/all", "");
                    if (!isLoggedInWithSSO)
                    {
                        Preferences.DeleteKey(AppConfigKey.Password, LoginManager.Instance.GetUserProfile().UserConfigFile);
                    }
                    Preferences.DeleteKey(AppConfigKey.LastUserProfile, ProfileManager.ProfileConfigFile);
                    SwitchToLoginWindow();
                }
                catch (Exception ex)
                {
                    MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex);
                }
            }
            ((Control)sender).IsEnabled = true;
        }

        private void DownloadLimit_InputValidation(object? sender, TextChangedEventArgs e)
        {
            var box = (TextBox)sender!;
            string digits = new string((box.Text ?? "").Where(char.IsDigit).ToArray());
            if (string.IsNullOrEmpty(digits))
                digits = "0";
            if (digits != box.Text)
                box.Text = digits;
        }

        private void DownloadLimit_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
                DownloadLimit_Save(sender, e);
        }

        private void DownloadLimit_Save(object? sender, RoutedEventArgs e)
        {
            ViewModel.DownloadLimit = ViewModel.DownloadLimitUIValue;
            Preferences.Set(AppConfigKey.DownloadLimit, ViewModel.DownloadLimit, LoginManager.Instance.GetUserProfile().UserConfigFile);
            MainWindowViewModel.Instance.AppBarText = Loc.T("Successfully saved download limit");
        }

        private void EditUser_Click(object sender, RoutedEventArgs e)
        {
            if (LoginManager.Instance.IsLoggedIn())
            {
                MainWindowViewModel.Instance.OpenPopup(new UserSettingsUserControl(LoginManager.Instance.GetCurrentUser()) { Width = 1200, Height = 800, Margin = new Thickness(50) });
            }
            else { MainWindowViewModel.Instance.AppBarText = Loc.T("You are not logged in or offline"); }
        }
        #region THEMES
        private bool loadingThemes;
        private void Themes_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (loadingThemes || uiCbTheme.SelectedItem is not ThemeItem selectedTheme)
                return;

            ViewModel.IsCommunityThemeSelected = !ThemeManager.IsBuiltIn(selectedTheme.Path) && File.Exists(selectedTheme.Path);
            if (ThemeManager.CurrentThemePath == ThemeManager.NormalizePath(selectedTheme.Path))
                return;
            try
            {
                App.Instance.SetTheme(selectedTheme.Path);
                Preferences.Set(AppConfigKey.Theme, JsonSerializer.Serialize(selectedTheme), LoginManager.Instance.GetUserProfile().UserConfigFile, true);
            }
            catch (Exception ex) { MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex); }
        }
        private static ThemeItem CreateThemeItem(string path, ThemeManager.ThemeDefinition definition)
        {
            return new ThemeItem() { DisplayName = definition.DisplayName, Description = definition.Description, Author = definition.Author, Path = path };
        }
        private void LoadThemes()
        {
            loadingThemes = true;
            try
            {
                if (ViewModel.Themes == null)
                {
                    ViewModel.Themes = new ObservableCollection<ThemeItem>();
                }
                else
                {
                    ViewModel.Themes.Clear();
                }
                //Load embedded Themes
                foreach (string builtIn in ThemeManager.BuiltInThemes)
                {
                    string path = ThemeManager.BuiltInThemeBase + builtIn;
                    ViewModel.Themes.Add(CreateThemeItem(path, ThemeManager.Load(path)));
                }

                if (Directory.Exists(LoginManager.Instance.GetUserProfile().ThemesLoadDir))
                {
                    foreach (var file in Directory.GetFiles(LoginManager.Instance.GetUserProfile().ThemesLoadDir, "*.xaml", SearchOption.AllDirectories))
                    {
                        try
                        {
                            ViewModel.Themes.Add(CreateThemeItem(file, ThemeManager.Load(file)));
                        }
                        catch (Exception ignored) { Log.Ignored(ignored); }
                    }
                }
                string current = ThemeManager.CurrentThemePath ?? ThemeManager.DefaultTheme;
                int themeIndex = ViewModel.Themes.ToList().FindIndex(i => ThemeManager.NormalizePath(i.Path) == current);
                uiCbTheme.SelectedIndex = themeIndex != -1 ? themeIndex : 0;
                ViewModel.IsCommunityThemeSelected = uiCbTheme.SelectedItem is ThemeItem item && !ThemeManager.IsBuiltIn(item.Path) && File.Exists(item.Path);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Loading themes");
                uiCbTheme.SelectedIndex = 0;
            }
            loadingThemes = false;
        }

        private void OpenThemeFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(LoginManager.Instance.GetUserProfile().ThemesLoadDir);
                PlatformInfo.OpenFolder(LoginManager.Instance.GetUserProfile().ThemesLoadDir);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private async void ReloadThemeList_Click(object sender, RoutedEventArgs e)
        {
            ((Control)sender).IsEnabled = false;
            LoadThemes();
            await Task.Delay(500);
            ((Control)sender).IsEnabled = true;
        }
        private void UninstallTheme_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (File.Exists(((ThemeItem)uiCbTheme.SelectedItem)?.Path))
                {
                    File.Delete(((ThemeItem)uiCbTheme.SelectedItem).Path);
                    uiCbTheme.SelectedIndex = 0;
                    LoadThemes();
                }
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        #endregion
        private void Hyperlink_RequestNavigate(object? sender, RoutedEventArgs e)
        {
            try
            {
                if (((Control)sender!).Tag is string url)
                    PlatformInfo.OpenUrl(url);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }

        private void ExtractionPasswordSave_Click(object sender, RoutedEventArgs e)
        {
            Preferences.Set(AppConfigKey.ExtractionPassword, uiPwExtraction.Text ?? "", LoginManager.Instance.GetUserProfile().UserConfigFile, true);
            MainWindowViewModel.Instance.AppBarText = Loc.T("Successfully saved extraction password");
        }
        private async void IgnoredExecutablesReset_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (File.Exists(LoginManager.Instance.GetUserProfile().IgnoreList))
                    File.Delete(LoginManager.Instance.GetUserProfile().IgnoreList);

                await SettingsViewModel.Instance.InitIgnoreList();
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        private void IgnoredExecutablesSave_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Preferences.Set("IL", SettingsViewModel.Instance.IgnoreList, LoginManager.Instance.GetUserProfile().IgnoreList);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }

        private int devModeCount = 0;
        private void DevMode_Click(object? sender, PointerPressedEventArgs e)
        {
            devModeCount++;
            if (devModeCount == 5)
            {
                ViewModel.DevModeEnabled = true;
            }
        }
        private void RemoveCustomCloudSaveManifest_Click(object sender, RoutedEventArgs e)
        {
            int index = ViewModel.CustomCloudSaveManifests.IndexOf(((DirectoryEntry)((Control)sender).DataContext));
            if (index >= 0)
            {
                ViewModel.CustomCloudSaveManifests.RemoveAt(index);
            }
        }

        private void AddCustomCloudSaveManifest_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.CustomCloudSaveManifests.Add(new DirectoryEntry());
        }

        private void SaveCustomCloudSaveManifests_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string result = string.Join(";", ViewModel.CustomCloudSaveManifests.Where(entry => !string.IsNullOrWhiteSpace(entry.Uri)).Select(entry => entry.Uri));
                Preferences.Set(AppConfigKey.CustomCloudSaveManifests, result, LoginManager.Instance.GetUserProfile().UserConfigFile);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
            MainWindowViewModel.Instance.AppBarText = Loc.T("Successfully saved custom Ludusavi Manifests");
        }
        private async void AddRootDirectory_Click(object sender, RoutedEventArgs e)
        {
            ((Control)sender).IsEnabled = false;
            try
            {
                string selectedDirectory = await SettingsViewModel.Instance.SelectDownloadPath();
                if (Directory.Exists(selectedDirectory))
                {
                    await ViewModel.AddRootDirectoryAsync(selectedDirectory);
                    if (InstallViewModel.Instance.InstalledGamesDuplicates.Any())
                    {
                        await ShowInstalledGameDuplicates();
                    }
                }
            }
            catch (Exception ex)
            {
                MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex);
            }
            ((Control)sender).IsEnabled = true;
        }
        private async Task ShowInstalledGameDuplicates()
        {
            string duplicateMessage = "";
            foreach (var duplicate in InstallViewModel.Instance.InstalledGamesDuplicates)
            {
                var matchingGame = InstallViewModel.Instance.InstalledGames?.FirstOrDefault(game => game.Key.ID == duplicate.Key);
                if (string.IsNullOrEmpty(matchingGame?.Key?.Title))
                    continue;

                duplicateMessage += Loc.F("\n\n'{0}' is already installed at:\n{1}", matchingGame?.Key?.Title, duplicate.Value);
            }
            await App.Instance.MainWindow.ShowMessageAsync(Loc.T("Duplicate game installation detected"), duplicateMessage, MessageDialogStyle.Affirmative, new MetroDialogSettings() { AffirmativeButtonText = Loc.T("Ok"), DialogTitleFontSize = 20 });
        }
        private async void RemoveRootDirectory_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int index = ViewModel.RootDirectories.IndexOf(((DirectoryEntry)((Control)sender).DataContext));
                if (index >= 0)
                {
                    ViewModel.RootDirectories.RemoveAt(index);
                    string result = string.Join(";", ViewModel.RootDirectories.Select(entry => entry.Uri));
                    Preferences.Set(AppConfigKey.RootDirectories, result, LoginManager.Instance.GetUserProfile().UserConfigFile);

                    ((Control)sender).IsEnabled = false;//Disable the add button to block async restoring installed games
                    await MainWindowViewModel.Instance.Library.GetGameInstalls().RestoreInstalledGames();
                    await MainWindowViewModel.Instance.Downloads.RestoreDownloadedGames();
                }
            }
            catch (Exception ex)
            {
                MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex);
            }
            ((Control)sender).IsEnabled = true;
        }
        private void OpenUserCacheFolder_Click(object sender, RoutedEventArgs e)
        {
            if (Directory.Exists(LoginManager.Instance.GetUserProfile().RootDir))
            {
                PlatformInfo.OpenFolder(LoginManager.Instance.GetUserProfile().RootDir);
            }
        }
        private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
        {
            if (Directory.Exists(ProfileManager.ErrorLogDir))
                PlatformInfo.OpenFolder(ProfileManager.ErrorLogDir);
        }
        private async void BrowseWinePrefix_Click(object sender, RoutedEventArgs e)
        {
            string? folder = await StorageHelper.PickFolderAsync("Select the Wine prefix", ViewModel.EffectiveWinePrefix);
            if (!string.IsNullOrEmpty(folder))
                ViewModel.WinePrefix = folder;
        }
        #region Storage cleanup
        private async void AnalyzeStorage_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.IsStorageCleanupRunning = true;
            ViewModel.StorageCleanupSummary = "Analyzing...";
            try
            {
                // The installation folders on disk count, not only the list shown: it is empty when the server
                // could not be reached at startup, and nothing of an installed game may be offered then
                var installed = InstallViewModel.Instance.InstalledGames.Select(g => (g.Key.ID, Directory: g.Value)).ToList();
                installed.AddRange(GameVault.Core.Storage.StorageCleanup.FindInstallations(ViewModel.RootDirectories.Select(r => r.Uri))
                    .Where(found => installed.All(i => i.ID != found.Id))
                    .Select(found => (found.Id, found.Directory)));
                var installedIds = installed.Select(g => g.ID).ToHashSet();
                var activeDownloads = DownloadsViewModel.Instance.DownloadedGames
                    .Where(d => d.IsBusy() || DownloadQueue.IsWaiting(d) || d.IsPaused() || d.PlayWhenInstalled)
                    .Select(d => d.GetGameId()).ToHashSet();
                var usedTools = new HashSet<string>();
                if (OperatingSystem.IsLinux())
                {
                    foreach (string id in installed.Select(g => GameCompatibility.ForInstallation(g.Directory).ToolId).Append(CompatibilitySettings.DefaultToolId))
                    {
                        if (CompatibilityToolId.IsProton(id, out string dir) || CompatibilityToolId.IsWineBuild(id, out dir))
                            usedTools.Add(dir);
                    }
                }
                var inputs = new GameVault.Core.Storage.CleanupInputs
                {
                    RootDirectories = ViewModel.RootDirectories.Select(r => r.Uri).ToList(),
                    InstalledGameIds = installedIds,
                    ActiveDownloadIds = activeDownloads,
                    PrefixesDirectory = OperatingSystem.IsLinux() ? CompatibilityManager.PrefixesDirectory : null,
                    ManagedToolsDirectory = OperatingSystem.IsLinux() ? CompatibilityManager.ManagedToolsDirectory : null,
                    UsedToolDirectories = usedTools,
                };
                var candidates = await Task.Run(() => GameVault.Core.Storage.StorageCleanup.Scan(inputs));
                ViewModel.StorageCleanupItems.Clear();
                foreach (var candidate in candidates)
                    ViewModel.StorageCleanupItems.Add(new StorageCleanupItem(candidate, ViewModel.RefreshStorageCleanupSummary));
                ViewModel.RefreshStorageCleanupSummary();
            }
            catch (Exception ex)
            {
                ViewModel.StorageCleanupSummary = Loc.F("Analysis failed: {0}", WebExceptionHelper.TryGetServerMessage(ex));
            }
            ViewModel.IsStorageCleanupRunning = false;
        }

        private async void CleanStorage_Click(object sender, RoutedEventArgs e)
        {
            var selected = ViewModel.StorageCleanupItems.Where(i => i.IsSelected).ToList();
            if (selected.Count == 0)
                return;
            long total = selected.Sum(i => i.Candidate.Size);
            if (!await DialogService.ConfirmAsync(Loc.Plural(selected.Count, "Delete {0} item and free {1}?\n\nDeleted archives must be downloaded again to reinstall a game. Saves inside deleted Wine prefixes are lost unless they are in the cloud.", "Delete {0} items and free {1}?\n\nDeleted archives must be downloaded again to reinstall a game. Saves inside deleted Wine prefixes are lost unless they are in the cloud.", selected.Count, gamevault.Converter.GameSizeConverter.Text(total)), Loc.T("Free up disk space")))
                return;
            ViewModel.IsStorageCleanupRunning = true;
            var failed = new List<string>();
            await Task.Run(() =>
            {
                foreach (var item in selected)
                {
                    try { Directory.Delete(item.Candidate.Path, true); }
                    catch (Exception ex)
                    {
                        Log.Error(ex, $"Could not delete {item.Candidate.Path}");
                        failed.Add(item.Candidate.Title);
                    }
                }
            });
            await MainWindowViewModel.Instance.Downloads.RestoreDownloadedGames();
            if (OperatingSystem.IsLinux())
                ViewModel.RefreshCompatibilityTools();
            MainWindowViewModel.Instance.AppBarText = failed.Count == 0
                ? Loc.F("Freed {0}", gamevault.Converter.GameSizeConverter.Text(total))
                : Loc.F("Could not delete: {0}", string.Join(", ", failed));
            ViewModel.IsStorageCleanupRunning = false;
            AnalyzeStorage_Click(sender, e);
        }
        #endregion
        #region Compatibility tools (Linux)
        private void RefreshCompatibilityTools_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.RefreshCompatibilityTools();
        }
        private void OpenManagedToolsFolder_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(CompatibilityManager.ManagedToolsDirectory);
            PlatformInfo.OpenFolder(CompatibilityManager.ManagedToolsDirectory);
        }
        private void OpenToolFolder_Click(object sender, RoutedEventArgs e)
        {
            if (((Control)sender).Tag is CompatibilityTool { Path: string path } && Directory.Exists(path))
                PlatformInfo.OpenFolder(path);
        }
        private async void DeleteTool_Click(object sender, RoutedEventArgs e)
        {
            if (((Control)sender).Tag is not CompatibilityTool tool)
                return;
            int users = InstallViewModel.Instance.InstalledGames
                .Count(g => GameCompatibility.ForInstallation(g.Value).ToolId == tool.Id);
            string warning = users > 0 ? Loc.Plural(users, "\n\n{0} installed game uses it and will fall back to the default tool.", "\n\n{0} installed games use it and will fall back to the default tool.") : "";
            if (CompatibilitySettings.DefaultToolId == tool.Id)
                warning += "\n\nIt is the default tool, the default goes back to \"Automatic\".";
            if (!await DialogService.ConfirmAsync(Loc.F("Delete {0}?{1}", tool.Name, warning), Loc.T("Delete compatibility tool")))
                return;
            try
            {
                CompatibilityManager.Delete(tool);
                foreach (var game in InstallViewModel.Instance.InstalledGames)
                {
                    var compatibility = GameCompatibility.ForInstallation(game.Value);
                    if (compatibility.ToolId == tool.Id)
                        compatibility.SetTool(CompatibilityToolId.Default);
                }
                if (CompatibilitySettings.DefaultToolId == tool.Id)
                    ViewModel.DefaultCompatibilityTool = CompatibilityManager.GetTools().First(t => t.Id == CompatibilityToolId.Auto);
                MainWindowViewModel.Instance.AppBarText = Loc.F("Deleted {0}", tool.Name);
            }
            catch (Exception ex)
            {
                MainWindowViewModel.Instance.AppBarText = WebExceptionHelper.TryGetServerMessage(ex);
            }
            ViewModel.RefreshCompatibilityTools();
        }
        private async void LoadToolVersions_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ViewModel.ToolDownloadStatus = Loc.F("Loading {0} versions...", ToolCatalog.DisplayName(ViewModel.SelectedToolFlavor));
                var versions = await ToolCatalog.GetAvailableAsync(ViewModel.SelectedToolFlavor);
                var installed = ViewModel.InstalledCompatibilityBuilds.Where(t => t.Path != null).Select(t => Path.GetFileName(t.Path!)).ToHashSet();
                ViewModel.AvailableToolDownloads = versions;
                ViewModel.ToolDownloadStatus = versions.Count == 0
                    ? Loc.T("No version found.")
                    : Loc.F("{0} versions available, {1} already installed.", versions.Count, versions.Count(v => installed.Contains(v.FolderName)));
            }
            catch (Exception ex)
            {
                ViewModel.ToolDownloadStatus = Loc.F("Could not load the versions: {0}", WebExceptionHelper.TryGetServerMessage(ex));
            }
        }
        private async void InstallTool_Click(object sender, RoutedEventArgs e)
        {
            DownloadableTool? tool = ViewModel.SelectedToolDownload;
            if (tool == null)
                return;
            if (Directory.Exists(Path.Combine(CompatibilityManager.ManagedToolsDirectory, tool.FolderName))
                && !await DialogService.ConfirmAsync(Loc.F("{0} is already installed. Install it again?", tool.Version), Loc.T("Compatibility tools")))
                return;
            ViewModel.IsToolDownloadRunning = true;
            ViewModel.ToolDownloadProgress = 0;
            ViewModel.ToolDownloadStatus = Loc.F("Downloading {0} {1} ({2})...", ToolCatalog.DisplayName(tool.Flavor), tool.Version, tool.SizeText);
            try
            {
                var progress = new Progress<double>(value =>
                {
                    // Progress callbacks are posted, a late one must not overwrite the final status
                    if (!ViewModel.IsToolDownloadRunning)
                        return;
                    ViewModel.ToolDownloadProgress = value;
                    if (value >= 0.9)
                        ViewModel.ToolDownloadStatus = Loc.F("Verifying and extracting {0}...", tool.Version);
                });
                string installed = await ToolCatalog.InstallAsync(tool, CompatibilityManager.ManagedToolsDirectory, progress);
                ViewModel.IsToolDownloadRunning = false;
                ViewModel.RefreshCompatibilityTools();
                ViewModel.ToolDownloadStatus = Loc.F("{0} installed in {1}", tool.Version, installed);
                MainWindowViewModel.Instance.AppBarText = Loc.F("{0} {1} installed", ToolCatalog.DisplayName(tool.Flavor), tool.Version);
            }
            catch (Exception ex)
            {
                ViewModel.IsToolDownloadRunning = false;
                ViewModel.ToolDownloadStatus = Loc.F("Installing {0} failed: {1}", tool.Version, WebExceptionHelper.TryGetServerMessage(ex));
            }
            ViewModel.IsToolDownloadRunning = false;
        }
        #endregion
    
        /// <summary>The folders Defender may take files away from, and the latest removals.</summary>
        private void LoadAntivirus()
        {
            var folders = Antivirus.LibraryFolders().Select(folder => new AntivirusFolder(Loc.T("Games folder"), folder, Antivirus.IsAllowed(folder))).ToList();
            folders.Add(new AntivirusFolder(Loc.T("Emulators folder"), Antivirus.EmulatorsFolder, Antivirus.IsAllowed(Antivirus.EmulatorsFolder)));
            uiAntivirusFolders.ItemsSource = folders;
            var history = Antivirus.History.Take(5).ToList();
            uiAntivirusHistory.ItemsSource = history;
            uiAntivirusHistoryRow.IsVisible = history.Count > 0;
        }

        private void Antivirus_Attached(object? sender, Avalonia.VisualTreeAttachmentEventArgs e) => LoadAntivirus();

        private async void AllowFolder_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: AntivirusFolder folder } button)
                return;
            button.IsEnabled = false;
            try
            {
                await Antivirus.AllowAndRestoreAsync(new[] { folder.Path }, Array.Empty<string>());
                MainWindowViewModel.Instance.AppBarText = Loc.F("{0} is allowed in Microsoft Defender", folder.Path);
            }
            catch (InvalidOperationException ex) { MainWindowViewModel.Instance.AppBarText = ex.Message; }
            button.IsEnabled = true;
            LoadAntivirus();
        }
    }

    /// <summary>A folder of the Antivirus section: allowed in Defender by SanctuaryVault, or not yet.</summary>
    public sealed record AntivirusFolder(string Title, string Path, bool Allowed);
}
