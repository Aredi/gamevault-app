using GameVault.Core;
using GameVault.Core.Couch;
using gamevault.Helper;
using gamevault.Helper.Platform;
using gamevault.Localization;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    /// <summary>The looks of the mode: the client's, and the files kept in a folder, to give and to receive.</summary>
    public partial class CouchUserControl
    {
        internal static string ThemesFolder => Path.Combine(PlatformInfo.LocalDataDirectory, "couch-themes");

        /// <summary>The themes of the folder, by name; a file that is not one is left out.</summary>
        internal static List<CouchTheme> KeptThemes()
        {
            var themes = new List<CouchTheme>();
            if (!Directory.Exists(ThemesFolder))
                return themes;
            foreach (string file in Directory.EnumerateFiles(ThemesFolder, "*" + CouchTheme.Extension))
            {
                try
                {
                    if (new FileInfo(file).Length <= CouchTheme.Largest && CouchTheme.Read(File.ReadAllText(file)) is CouchTheme theme)
                        themes.Add(theme);
                }
                catch (Exception ex) { Log.Ignored(ex); }
            }
            return themes.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private List<CouchLine> ThemesLines()
        {
            CouchLine Use(CouchTheme theme, string name, string help) => Changed(name, help, () =>
            {
                if (theme.On(Settings) is CouchSettings dressed)
                    Settings = dressed;
                else
                    MainWindowViewModel.Instance.AppBarText = Loc.F("The theme '{0}' can not be read", theme.Name);
            }, games: true);
            var lines = CouchTheme.Ready.Select(t => Use(t, Loc.T(t.Name), "A look that comes with SanctuaryVault: its colors, its backgrounds, its layout and its sounds.")).ToList();
            lines.AddRange(KeptThemes().Select(t => Use(t, t.Name, "A look of your folder of themes.")));
            lines.Add(new CouchLine { Text = Loc.T("Keep my look as a theme..."), Help = Loc.T("A small file with your colors, your layout and your sounds, to come back to or to give to a friend. Your applications and your pictures stay out of it."), Run = AskThemeNameAsync });
            if (!PlatformInfo.IsAndroid)
                lines.Add(new CouchLine
                {
                    Text = Loc.T("Open the folder of themes"),
                    Help = Loc.T("Give a file from here to a friend, or put theirs here: it comes in this list."),
                    Run = () =>
                    {
                        Directory.CreateDirectory(ThemesFolder);
                        PlatformInfo.OpenFolder(ThemesFolder);
                        return Task.CompletedTask;
                    },
                });
            return lines;
        }

        private async Task AskThemeNameAsync()
        {
            string? name = await App.Instance.Root.ShowInputAsync(Loc.T("Name of the theme"), "", new MetroDialogSettings { AffirmativeButtonText = "Save", NegativeButtonText = "Cancel" });
            if (string.IsNullOrWhiteSpace(name))
                return;
            string file = Path.Combine(ThemesFolder, CouchTheme.FileName(name));
            if (File.Exists(file) && !await DialogService.ConfirmAsync(Loc.F("Replace the theme '{0}'?", name.Trim())))
                return;
            SaveTheme(name);
            RebuildMenu();
        }

        internal void SaveTheme(string name)
        {
            Directory.CreateDirectory(ThemesFolder);
            string file = Path.Combine(ThemesFolder, CouchTheme.FileName(name));
            File.WriteAllText(file + ".part", CouchTheme.Of(name.Trim(), Settings).Write());
            File.Move(file + ".part", file, true);
            MainWindowViewModel.Instance.AppBarText = Loc.F("The theme '{0}' is kept", name.Trim());
        }
    }
}
