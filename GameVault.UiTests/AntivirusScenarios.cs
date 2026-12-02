using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using gamevault.Helper;
using gamevault.Helper.Platform;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.ViewModels;

namespace GameVault.UiTests
{
    /// <summary>Microsoft Defender took files of an installed game away (played here: the tests are not on Windows).</summary>
    public class AntivirusScenarios
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

        private static byte[] Noise(int size, int seed)
        {
            byte[] bytes = new byte[size];
            new Random(seed).NextBytes(bytes);
            return bytes;
        }

        private static byte[] Zip(params (string Path, byte[] Content)[] files)
        {
            using var memory = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, true))
                foreach (var (path, content) in files)
                    using (Stream entry = zip.CreateEntry(path, System.IO.Compression.CompressionLevel.Fastest).Open())
                        entry.Write(content);
            return memory.ToArray();
        }

        private static void Shot(TestSession session, string name)
        {
            if (Environment.GetEnvironmentVariable("SOCIAL_SHOTS") is not { Length: > 0 } folder)
                return;
            for (int i = 0; i < 40; i++)
            {
                Thread.Sleep(16);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(session.Window)!.Save(Path.Combine(folder, name + ".png"));
        }

        [AvaloniaFact]
        public async Task FilesTakenAway_AreToldOnTheGamePage_AndAtLaunch_ThenComeBackFromTheQuarantine_AndOnlyTheRestIsFetched()
        {
            var session = await TestSession.GetAsync();
            byte[] program = Noise(50_000, 1), level = Noise(120_000, 2), textures = Noise(9_000_000, 3);
            byte[] zip = Zip(("game.exe", program), ("data/level.pak", level), ("data/textures.pak", textures));
            Game game = session.Server.AddGame(230, "Elden Test", GameType.WINDOWS_PORTABLE, zip, "Elden Test (v1.0) (W_P).zip", "v1.0");
            await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
            string installation = session.InstallFolder(game);
            string files = Path.Combine(installation, "Files");
            await TestSession.WaitUntil(() => File.Exists(Path.Combine(files, "game.exe")) && InstallViewModel.Instance.InstalledGames.Any(g => g.Key.ID == game.ID),
                Timeout, "the game to be installed");
            // Its launch is the player's program, not something the test runs
            Preferences.Set(AppConfigKey.Executable, "/bin/true", Path.Combine(installation, "gamevault-exec"));

            // Defender takes the program into its quarantine and deletes the level
            File.Delete(Path.Combine(files, "game.exe"));
            File.Delete(Path.Combine(files, "data", "level.pak"));
            var scripts = new List<string>();
            Antivirus.DefenderForTests = true;
            Antivirus.RunAsAdministrator = script =>
            {
                scripts.Add(script);
                if (script.Contains("game.exe"))
                    File.WriteAllBytes(Path.Combine(files, "game.exe"), program);
                return Task.CompletedTask;
            };
            try
            {
                // The game page says it before Play fails
                var page = new GameViewUserControl(game, true);
                MainWindowViewModel.Instance.SetActiveControl(page);
                var banner = page.FindControl<Border>("uiRemoved")!;
                await TestSession.WaitUntil(() => banner.IsVisible, TimeSpan.FromSeconds(20), "the banner of the files taken away");
                Assert.Contains("2", page.FindControl<TextBlock>("uiRemovedTitle")!.Text);
                Shot(session, "antivirus-1-game-page");

                // Play: the popup, then "Repair and play"
                int rangesBefore = session.Server.RangeHeaders.Count;
                Task playing = InstallUserControl.PlayGame(game.ID);
                await TestSession.WaitUntil(() => MainWindowViewModel.Instance.Popup is AntivirusPopup, TimeSpan.FromSeconds(20), "the popup at the launch");
                var popup = (AntivirusPopup)MainWindowViewModel.Instance.Popup!;
                Assert.Equal(new[] { "data/level.pak", "game.exe" }, popup.FindControl<ItemsControl>("uiFiles")!.ItemsSource!.Cast<string>().OrderBy(f => f, StringComparer.Ordinal));
                Shot(session, "antivirus-2-launch");
                popup.Choose(AntivirusChoice.Allow);
                await playing;

                await TestSession.WaitUntil(() => File.Exists(Path.Combine(files, "data", "level.pak")), Timeout, "the missing file to be fetched again");
                Assert.Equal(level, File.ReadAllBytes(Path.Combine(files, "data", "level.pak")));
                Assert.Equal(program, File.ReadAllBytes(Path.Combine(files, "game.exe")));
                Assert.Equal(textures, File.ReadAllBytes(Path.Combine(files, "data", "textures.pak")));

                // One prompt: the library folder allowed, then both files asked back from the quarantine
                string script = Assert.Single(scripts);
                Assert.Contains($"Add-MpPreference -ExclusionPath '{Antivirus.LibraryFolderOf(installation)}'", script);
                Assert.Contains("game.exe'", script);
                Assert.Contains("level.pak'", script);
                // The zip was not downloaded: its end, then the level only (the textures are taken as they are)
                var ranges = session.Server.RangeHeaders.Skip(rangesBefore).ToList();
                Assert.Equal(2, ranges.Count);
                Assert.Contains(Antivirus.History, removal => removal.Game == game.Title && removal.Files == 2 && removal.Restored == 1);
                Assert.True(Antivirus.IsAllowed(installation));
                await TestSession.WaitUntil(() => MainWindowViewModel.Instance.AppBarText.Contains(game.Title!), TimeSpan.FromSeconds(10), "the repair to be told");

                // The settings show the folder allowed and the removal
                MainWindowViewModel.Instance.SetActiveControl(MainControl.Settings);
                MainWindowViewModel.Instance.Settings.FindControl<TabControl>("uiTabControl")!.SelectedIndex = 1;
                ItemsControl? folders = null;
                await TestSession.WaitUntil(() => (folders = session.Window.GetVisualDescendants().OfType<ItemsControl>().FirstOrDefault(c => c.Name == "uiAntivirusFolders"))?.ItemsSource != null, TimeSpan.FromSeconds(10), "the settings' antivirus section");
                Assert.Contains(folders!.ItemsSource!.Cast<AntivirusFolder>(), folder => folder.Allowed && folder.Path == Antivirus.LibraryFolderOf(installation));
            }
            finally
            {
                Antivirus.DefenderForTests = null;
                Antivirus.RunAsAdministrator = ProcessHelper.RunAsAdministratorAsync;
                MainWindowViewModel.Instance.ClosePopup();
                MainWindowViewModel.Instance.Settings.FindControl<TabControl>("uiTabControl")!.SelectedIndex = 0;
            }
        }

        [AvaloniaFact]
        public void ThePopupDuringAnInstallation_OffersToAllowAndGoOn()
        {
            Antivirus.DefenderForTests = true;
            try
            {
                var popup = new AntivirusPopup("Elden Test", new List<string> { "game.exe" }, true, @"D:\Jeux\GameVault");
                Assert.Equal(gamevault.Localization.Loc.F("Your antivirus took {0} of '{1}' away", gamevault.Localization.Loc.T("1 file"), "Elden Test"), popup.FindControl<TextBlock>("uiTitle")!.Text);
                Assert.True(popup.FindControl<Button>("uiAllow")!.IsVisible);
                Assert.Equal(gamevault.Localization.Loc.T("Install without them"), popup.FindControl<Button>("uiWithout")!.Content);
            }
            finally { Antivirus.DefenderForTests = null; }
        }

        [AvaloniaFact]
        public async System.Threading.Tasks.Task AtALaunch_ThePlayerCanPlayAnyway_ForFilesHeRemovedHimself()
        {
            Antivirus.DefenderForTests = true;
            try
            {
                System.Threading.Tasks.Task<AntivirusChoice> asked = AntivirusPopup.AskAsync("Elden Test", new List<string> { "_CommonRedist/vcredist.exe" }, false, @"D:\Jeux\GameVault");
                var popup = (AntivirusPopup)MainWindowViewModel.Instance.Popup!;
                Button cancel = popup.FindControl<Button>("uiCancel")!;
                Assert.Equal(gamevault.Localization.Loc.T("Play anyway"), cancel.Content);
                cancel.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(AntivirusChoice.PlayAnyway, await asked);
            }
            finally
            {
                Antivirus.DefenderForTests = null;
                MainWindowViewModel.Instance.ClosePopup();
            }
        }
    }
}
