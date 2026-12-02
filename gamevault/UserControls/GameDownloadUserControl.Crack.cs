using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GameVault.Core;
using GameVault.Core.Library;
using gamevault.Helper;
using gamevault.Helper.Platform;
using gamevault.Localization;
using gamevault.ViewModels;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    /// <summary>The crack folder of a release (Crack, RUNE, CODEX...): applied over the installed game's files.</summary>
    public partial class GameDownloadUserControl
    {
        /// <summary>The release's crack folder, relative to the extracted or mounted files; null when it has none.</summary>
        private string? crackFolder;

        private string ReleaseFolder => SettingsViewModel.Instance.MountIso && Directory.Exists(mountedDrive) ? mountedDrive : Path.Combine(m_DownloadPath, "Extract");

        /// <summary>Looks for the crack once the release is extracted or mounted, and offers it in the installation's options.</summary>
        private void FindCrack()
        {
            try { crackFolder = CrackFolder.Find(ReleaseFolder); }
            catch (Exception ex) { Log.Ignored(ex); crackFolder = null; }
            uiCrack.IsVisible = crackFolder != null;
            if (crackFolder == null)
                return;
            var files = CrackFolder.FilesOf(Path.Combine(ReleaseFolder, crackFolder));
            string name = Path.GetFileName(crackFolder);
            uiCrackTitle.Text = Loc.F("Apply the {0} crack at the end of the installation", name);
            uiCrackInfo.Text = Loc.F("Folder '{0}' found in the game's files · {1}. The files it replaces are kept: you can put them back from the game's settings.", crackFolder, Antivirus.Count(files.Count));
            uiCrackFiles.Text = string.Join("\n", files.Take(6)) + (files.Count > 6 ? "\n" + Loc.F("and {0} others", files.Count - 6) : "");
        }

        /// <summary>Whether the installation about to start applies the crack: offered and not unchecked.</summary>
        private bool CrackWanted()
        {
            if (!uiCrack.IsVisible)
                FindCrack();
            return crackFolder != null && uiCrackApply.IsChecked == true;
        }

        /// <summary>Copies the crack into the installation (its "gamevault-crack" folder); taken out of the game's files when it was moved there.</summary>
        private async Task<bool> KeepCrackAsync(string crack, bool takeOut)
        {
            string installation = ViewModel.InstallPath;
            try
            {
                await Task.Run(() =>
                {
                    CrackFolder.Keep(crack, installation);
                    if (takeOut)
                        Directory.Delete(crack, true);
                });
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Keeping the crack of {ViewModel.Game?.Title}");
                MainWindowViewModel.Instance.AppBarText = Loc.F("The crack of '{0}' could not be applied: {1}", ViewModel.Game?.Title, ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Puts the kept crack over the game's files: a new one (<paramref name="fresh"/>), else the one applied before
        /// (an update put the original files back). Where it goes is not known: the player picks the folder.
        /// </summary>
        private async Task ApplyCrackAsync(bool fresh)
        {
            string installation = ViewModel.InstallPath;
            CrackLedger? ledger = CrackFolder.Read(installation);
            if (ledger == null)
                return;
            try
            {
                if (await Task.Run(() => CrackFolder.Reapply(installation, evenIfRemoved: fresh)))
                {
                    if (CrackFolder.Read(installation) is { Applied: true })
                        MainWindowViewModel.Instance.AppBarText = Loc.F("'{0}' is installed, with the {1} crack", ViewModel.Game?.Title, ledger.Name);
                    return;
                }
                uiCrackManualTitle.Text = Loc.F("The {0} crack matches no file of the installed game", ledger.Name);
                uiCrackManualInfo.Text = Loc.T("None of its files was found in the game's folder: nothing was copied. Choose the folder of the game's program.");
                uiCrackManual.IsVisible = true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Applying the crack of {ViewModel.Game?.Title}");
                MainWindowViewModel.Instance.AppBarText = Loc.F("The crack of '{0}' could not be applied: {1}", ViewModel.Game?.Title, ex.Message);
            }
        }

        /// <summary>A portable game installed again without its crack: the crack kept for the files it replaced no longer applies to these.</summary>
        private void DropCrack()
        {
            try
            {
                string folder = Path.Combine(ViewModel.InstallPath, CrackFolder.FolderName);
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <summary>An installer run again with the release's crack unchecked: the crack applied before is taken off.</summary>
        private async Task RestoreCrackAsync()
        {
            string installation = ViewModel.InstallPath;
            try { await Task.Run(() => CrackFolder.Restore(installation)); }
            catch (Exception ex) { Log.Error(ex, $"Taking the crack of {ViewModel.Game?.Title} off"); }
        }

        private async void CrackChooseFolder_Click(object? sender, RoutedEventArgs e)
        {
            string installation = ViewModel.InstallPath;
            if (TopLevel.GetTopLevel(this) is not TopLevel top)
                return;
            var start = await top.StorageProvider.TryGetFolderFromPathAsync(installation);
            var chosen = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.T("The folder of the game's program"), SuggestedStartLocation = start, AllowMultiple = false });
            if (chosen.FirstOrDefault()?.TryGetLocalPath() is not string folder)
                return;
            if (CrackFolder.Plan(installation, folder) is not { } plan)
            {
                MainWindowViewModel.Instance.AppBarText = Loc.F("Choose a folder inside '{0}'", installation);
                return;
            }
            try
            {
                await Task.Run(() => CrackFolder.Apply(installation, plan));
                uiCrackManual.IsVisible = false;
                MainWindowViewModel.Instance.AppBarText = Loc.F("'{0}' is installed, with the {1} crack", ViewModel.Game?.Title, CrackFolder.Read(installation)?.Name);
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Applying the crack of {ViewModel.Game?.Title} into {folder}");
                MainWindowViewModel.Instance.AppBarText = Loc.F("The crack of '{0}' could not be applied: {1}", ViewModel.Game?.Title, ex.Message);
            }
        }

        private void CrackSkip_Click(object? sender, RoutedEventArgs e) => uiCrackManual.IsVisible = false;
    }
}
