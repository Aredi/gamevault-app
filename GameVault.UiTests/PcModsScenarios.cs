using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using GameVault.Core;
using GameVault.Core.Library;
using gamevault.Helper;
using gamevault.Helper.Integrations;
using gamevault.Models;
using gamevault.UserControls;

namespace GameVault.UiTests
{
    /// <summary>A PC game's mods: found on GameBanana, put in its folder over the game's files, taken away with them put back.</summary>
    public class PcModsScenarios
    {
        [AvaloniaFact]
        public async Task APcGamesMod_LandsInTheGamesFolders_AndTakenAway_PutsTheGamesFileBack()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            GameBanana.Api = session.Server.Url + "/gb";
            byte[] zipBefore = session.Server.GameBananaZip;
            string root = Path.Combine(Path.GetTempPath(), $"gv-pcmods-{Guid.NewGuid():N}");
            string installation = Path.Combine(root, "(9701) Skyrim Special Edition");
            string sky = Path.Combine(installation, "Files", "Data", "Textures", "sky.dds");
            Directory.CreateDirectory(Path.GetDirectoryName(sky)!);
            File.WriteAllText(sky, "the game's sky");
            File.WriteAllText(Path.Combine(installation, "Files", "SkyrimSE.exe"), "exe");
            Preferences.Set(AppConfigKey.Executable, Path.Combine(installation, "Files", "SkyrimSE.exe"), Path.Combine(installation, "gamevault-exec"));
            session.Server.GameBananaZip = FakeGameVaultServer.Zip(("Better Sky/Data/Textures/sky.dds", "a better sky"), ("Better Sky/Data/Textures/clouds.dds", "clouds"), ("Better Sky/readme.txt", "read me"));
            var game = new Game { ID = 9701, Title = "Skyrim Special Edition" };
            var panel = new PcModsPanel();
            var window = new Window { Width = 1000, Height = 760, Content = panel };
            try
            {
                window.Show();
                panel.Show(game, installation);
                Assert.True(panel.IsVisible);
                Assert.True(panel.FindControl<TextBlock>("uiEmpty")!.IsVisible);
                // Not installed here: no mods
                var hidden = new PcModsPanel();
                hidden.Show(game, null);
                Assert.False(hidden.IsVisible);

                var popup = new ModsPopup(new PcModTarget(game, installation));
                window.Content = popup;
                Dispatcher.UIThread.RunJobs();
                await popup.ListAsync(reset: true);
                var list = popup.FindControl<ListBox>("uiList")!;
                GameBananaMod mod = Assert.Single((IEnumerable<GameBananaMod>)list.ItemsSource!, m => m.Id == 7);
                Assert.False(mod.Installed);
                list.SelectedItem = mod;
                await popup.ShowAsync(mod);
                var files = popup.FindControl<ComboBox>("uiFiles")!;
                files.SelectedItem = ((IEnumerable<GameBananaFile>)files.ItemsSource!).Single(f => f.Id == 71);
                Assert.True(popup.FindControl<Button>("uiInstall")!.IsEnabled);

                await popup.InstallAsync();
                Assert.True(session.Server.GameBananaDownloads.TryDequeue(out string? downloaded));
                Assert.Equal("/gb/dl/71", downloaded);
                // Where the game has the same folders, its own file kept aside; not the read-me
                Assert.Equal("a better sky", File.ReadAllText(sky));
                Assert.Equal("clouds", File.ReadAllText(Path.Combine(installation, "Files", "Data", "Textures", "clouds.dds")));
                Assert.False(File.Exists(Path.Combine(installation, "Files", "readme.txt")));
                Assert.False(Directory.Exists(Path.Combine(installation, PcMods.FolderName, "tmp")) && Directory.EnumerateFileSystemEntries(Path.Combine(installation, PcMods.FolderName, "tmp")).Any());
                Assert.True(((IEnumerable<GameBananaMod>)list.ItemsSource!).Single(m => m.Id == 7).Installed);

                // On the game's page, then taken away: the game's sky comes back
                window.Content = panel;
                Dispatcher.UIThread.RunJobs();
                PcModRow row = Assert.Single((IEnumerable<PcModRow>)panel.FindControl<ItemsControl>("uiMods")!.ItemsSource!);
                Assert.Equal("Cool Mod", row.Name);
                Assert.Contains(gamevault.Localization.Loc.F("{0} files", 2), row.Detail);
                PcModsService.Remove(game, installation, row.Mod.ModId);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("the game's sky", File.ReadAllText(sky));
                Assert.False(File.Exists(Path.Combine(installation, "Files", "Data", "Textures", "clouds.dds")));
                Assert.Empty((IEnumerable<PcModRow>)panel.FindControl<ItemsControl>("uiMods")!.ItemsSource!);

                // A mod that says nothing of where it goes: not put at random, the player is told
                session.Server.GameBananaZip = FakeGameVaultServer.Zip(("Weird/thing.bin", "x"));
                popup = new ModsPopup(new PcModTarget(game, installation));
                window.Content = popup;
                Dispatcher.UIThread.RunJobs();
                await popup.ShowAsync(mod);
                files = popup.FindControl<ComboBox>("uiFiles")!;
                files.SelectedItem = ((IEnumerable<GameBananaFile>)files.ItemsSource!).Single(f => f.Id == 71);
                await popup.InstallAsync();
                session.Server.GameBananaDownloads.TryDequeue(out _);
                Assert.Equal(gamevault.Localization.Loc.T("SanctuaryVault can not tell where this mod goes in the game's folder: its page says how to install it."), popup.FindControl<TextBlock>("uiStatus")!.Text);
                Assert.Empty(PcModsService.Installed(installation));
                Assert.False(Directory.Exists(Path.Combine(installation, "Files", "Weird")));
            }
            finally
            {
                window.Content = null;
                window.Close();
                session.Server.GameBananaZip = zipBefore;
                GameBanana.Api = "https://gamebanana.com/apiv11";
                SanctuaryService.Current = SanctuaryService.Url;
                try { Directory.Delete(root, true); } catch { }
            }
        }
    }
}
