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
                ModItem mod = Assert.Single((IEnumerable<ModItem>)list.ItemsSource!, m => m.Id == "7");
                Assert.False(mod.Installed);
                list.SelectedItem = mod;
                await popup.ShowAsync(mod);
                var files = popup.FindControl<ComboBox>("uiFiles")!;
                files.SelectedItem = ((IEnumerable<ModFileItem>)files.ItemsSource!).Single(f => f.Id == "71");
                Assert.True(popup.FindControl<Button>("uiInstall")!.IsEnabled);

                await popup.InstallAsync();
                Assert.True(session.Server.GameBananaDownloads.TryDequeue(out string? downloaded));
                Assert.Equal("/gb/dl/71", downloaded);
                // Where the game has the same folders, its own file kept aside; not the read-me
                Assert.Equal("a better sky", File.ReadAllText(sky));
                Assert.Equal("clouds", File.ReadAllText(Path.Combine(installation, "Files", "Data", "Textures", "clouds.dds")));
                Assert.False(File.Exists(Path.Combine(installation, "Files", "readme.txt")));
                Assert.False(Directory.Exists(Path.Combine(installation, PcMods.FolderName, "tmp")) && Directory.EnumerateFileSystemEntries(Path.Combine(installation, PcMods.FolderName, "tmp")).Any());
                Assert.True(((IEnumerable<ModItem>)list.ItemsSource!).Single(m => m.Id == "7").Installed);

                // On the game's page, then taken away: the game's sky comes back
                window.Content = panel;
                Dispatcher.UIThread.RunJobs();
                PcModRow row = Assert.Single((IEnumerable<PcModRow>)panel.FindControl<ItemsControl>("uiMods")!.ItemsSource!);
                Assert.Equal("Cool Mod", row.Name);
                Assert.Contains(gamevault.Localization.Loc.F("{0} files", 2), row.Detail);
                PcModsService.Remove(game, installation, row.Mod.Id);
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
                files.SelectedItem = ((IEnumerable<ModFileItem>)files.ItemsSource!).Single(f => f.Id == "71");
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
    
        private static ModSource Source(ModsPopup popup, string name) =>
            (ModSource)popup.FindControl<StackPanel>("uiSources")!.Children.OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(c => (string?)c.Content == name).Tag!;

        [AvaloniaFact]
        public async Task AThunderstoreMod_ComesWithBepInEx_InItsFolders_AndBepInExIsNotTakenTwice()
        {
            var session = await TestSession.GetAsync();
            ThunderstoreSource.Api = session.Server.Url + "/ts";
            ThunderstoreSource.Forget();
            string root = Path.Combine(Path.GetTempPath(), $"gv-tsmods-{Guid.NewGuid():N}");
            string installation = Path.Combine(root, "(9702) Valheim");
            string program = Path.Combine(installation, "Files");
            Directory.CreateDirectory(Path.Combine(program, "valheim_Data"));
            File.WriteAllText(Path.Combine(program, "valheim.exe"), "exe");
            Preferences.Set(AppConfigKey.Executable, Path.Combine(program, "valheim.exe"), Path.Combine(installation, "gamevault-exec"));
            var game = new Game { ID = 9702, Title = "Valheim" };
            var popup = new ModsPopup(new PcModTarget(game, installation));
            var window = new Window { Width = 1000, Height = 760, Content = popup };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.True(popup.FindControl<StackPanel>("uiSources")!.IsVisible);
                await popup.ChooseAsync(Source(popup, "Thunderstore"));
                Assert.Contains("Thunderstore", popup.FindControl<TextBlock>("uiNotice")!.Text);
                var list = popup.FindControl<ListBox>("uiList")!;
                var items = (IEnumerable<ModItem>)list.ItemsSource!;
                Assert.DoesNotContain(items, m => m.Id == "Old-Gone");
                ModItem mod = items.Single(m => m.Id == "Azumatt-Config_Manager");
                Assert.Equal("Config Manager", mod.Name);
                Assert.StartsWith("⬇ 1", mod.Score);

                await popup.ShowAsync(mod);
                Assert.Equal("Configure your mods in the game", popup.FindControl<TextBlock>("uiDescription")!.Text);
                Assert.True(popup.FindControl<Button>("uiInstall")!.IsEnabled);
                await popup.InstallAsync();
                Assert.Equal(gamevault.Localization.Loc.T("Installed: it is on the next time the game starts."), popup.FindControl<TextBlock>("uiStatus")!.Text);
                // BepInEx's pack first, beside the game's program, then the mod in its own plugins folder
                Assert.Equal(new[] { "/ts/package/download/denikson/BepInExPack_Valheim/5.4.2333/", "/ts/package/download/Azumatt/Config_Manager/1.2.0/" }, session.Server.ModSiteDownloads.ToArray());
                session.Server.ModSiteDownloads.Clear();
                Assert.Equal("loader", File.ReadAllText(Path.Combine(program, "winhttp.dll")));
                Assert.True(File.Exists(Path.Combine(program, "BepInEx", "core", "BepInEx.dll")));
                Assert.False(File.Exists(Path.Combine(program, "icon.png")));
                Assert.Equal("cm", File.ReadAllText(Path.Combine(program, "BepInEx", "plugins", "Azumatt-Config_Manager", "ConfigurationManager.dll")));
                Assert.Equal("cfg", File.ReadAllText(Path.Combine(program, "BepInEx", "config", "cm.cfg")));
                items = (IEnumerable<ModItem>)list.ItemsSource!;
                Assert.True(items.Single(m => m.Id == "Azumatt-Config_Manager").Installed);
                Assert.True(items.Single(m => m.Id == "denikson-BepInExPack_Valheim").Installed);

                // Again: BepInEx is there already, the mod alone comes
                await popup.InstallAsync();
                Assert.Equal(new[] { "/ts/package/download/Azumatt/Config_Manager/1.2.0/" }, session.Server.ModSiteDownloads.ToArray());
                session.Server.ModSiteDownloads.Clear();

                var panel = new PcModsPanel();
                window.Content = panel;
                panel.Show(game, installation);
                Dispatcher.UIThread.RunJobs();
                var rows = ((IEnumerable<PcModRow>)panel.FindControl<ItemsControl>("uiMods")!.ItemsSource!).ToList();
                Assert.Equal(2, rows.Count);
                Assert.All(rows, row => Assert.Contains("Thunderstore", row.Detail));
                Assert.Contains("1.2.0", rows.Single(r => r.Name == "Config Manager").Detail);
                PcModsService.Remove(game, installation, rows.Single(r => r.Name == "Config Manager").Mod.Id);
                Assert.False(Directory.Exists(Path.Combine(program, "BepInEx", "plugins", "Azumatt-Config_Manager")));
                Assert.True(File.Exists(Path.Combine(program, "winhttp.dll")));
            }
            finally
            {
                window.Content = null;
                window.Close();
                ThunderstoreSource.Api = "https://thunderstore.io";
                ThunderstoreSource.Forget();
                session.Server.ModSiteDownloads.Clear();
                try { Directory.Delete(root, true); } catch { }
            }
        }

        [AvaloniaFact]
        public async Task ANexusModsFile_AsksTheKeyOnce_AFreeAccountsSlowDownloadInstallsIt_APremiumOneInOneClick()
        {
            var session = await TestSession.GetAsync();
            NexusSource.Api = session.Server.Url + "/nx";
            NexusSource.ForgetKey();
            var opened = new List<string>();
            ModsPopup.OpenPage = opened.Add;
            ModsPopup.TakeNexusLinks = () => true;
            string root = Path.Combine(Path.GetTempPath(), $"gv-nxmods-{Guid.NewGuid():N}");
            string installation = Path.Combine(root, "(9703) Skyrim Special Edition");
            string sky = Path.Combine(installation, "Files", "Data", "Textures", "sky.dds");
            Directory.CreateDirectory(Path.GetDirectoryName(sky)!);
            File.WriteAllText(sky, "the game's sky");
            File.WriteAllText(Path.Combine(installation, "Files", "SkyrimSE.exe"), "exe");
            Preferences.Set(AppConfigKey.Executable, Path.Combine(installation, "Files", "SkyrimSE.exe"), Path.Combine(installation, "gamevault-exec"));
            var game = new Game { ID = 9703, Title = "Skyrim Special Edition" };
            var popup = new ModsPopup(new PcModTarget(game, installation));
            var window = new Window { Width = 1000, Height = 760, Content = popup };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await popup.ChooseAsync(Source(popup, "Nexus Mods"));
                var list = popup.FindControl<ListBox>("uiList")!;
                ModItem mod = Assert.Single((IEnumerable<ModItem>)list.ItemsSource!);
                Assert.Equal("266", mod.Id);
                Assert.Equal("Visuals", mod.CategoryName);
                await popup.ShowAsync(mod);
                Assert.Equal("A better sky", popup.FindControl<TextBlock>("uiDescription")!.Text);
                // Not the old versions
                var files = popup.FindControl<ComboBox>("uiFiles")!;
                Assert.Equal("555", Assert.Single((IEnumerable<ModFileItem>)files.ItemsSource!).Id);

                // No key yet: asked, a wrong one refused
                await popup.InstallAsync();
                Assert.True(popup.FindControl<StackPanel>("uiNexusKey")!.IsVisible);
                var box = popup.FindControl<TextBox>("uiNexusKeyBox")!;
                box.Text = "wrong";
                await popup.SaveNexusKeyAsync();
                Assert.Equal(gamevault.Localization.Loc.T("Nexus Mods does not know this key: copy it again from your account's page."), popup.FindControl<TextBlock>("uiStatus")!.Text);
                Assert.Equal("", NexusSource.ApiKey);

                // A free account: the file's page opened, its "Slow download" link installs it
                box.Text = "free-key";
                await popup.SaveNexusKeyAsync();
                Assert.False(popup.FindControl<StackPanel>("uiNexusKey")!.IsVisible);
                Assert.Equal("https://www.nexusmods.com/skyrimspecialedition/mods/266?tab=files&file_id=555&nmm=1", Assert.Single(opened));
                Assert.Empty(session.Server.ModSiteDownloads);
                Assert.Null(NexusLink.Parse("nxm://skyrimspecialedition/mods/266/files/555"));
                await NexusSource.ReceivedAsync("nxm://skyrimspecialedition/mods/266/files/555?key=link-key&expires=1900000000&user_id=1");
                Assert.True(session.Server.ModSiteDownloads.TryDequeue(out string? asked));
                Assert.Contains("key=link-key", asked);
                Assert.Equal("nexus sky", File.ReadAllText(sky));
                Assert.True(((IEnumerable<ModItem>)list.ItemsSource!).Single().Installed);
                PcMod installed = Assert.Single(PcModsService.Installed(installation));
                Assert.Equal("nexus-skyrimspecialedition-266", installed.Id);

                // The link again, not expected now: the player is told where to start
                await NexusSource.ReceivedAsync("nxm://skyrimspecialedition/mods/266/files/555?key=link-key&expires=1900000000&user_id=1");
                Assert.Empty(session.Server.ModSiteDownloads);
                Assert.Equal(gamevault.Localization.Loc.T("Open the game's mods in SanctuaryVault, then click Install on the Nexus Mods file."), gamevault.ViewModels.MainWindowViewModel.Instance.AppBarText);

                // A Premium member: in one click, no page opened
                PcModsService.Remove(game, installation, installed.Id);
                Assert.Equal("the game's sky", File.ReadAllText(sky));
                Assert.Null(await NexusSource.SetKeyAsync("premium-key"));
                opened.Clear();
                await popup.InstallAsync();
                Assert.Empty(opened);
                Assert.True(session.Server.ModSiteDownloads.TryDequeue(out _));
                Assert.Equal("nexus sky", File.ReadAllText(sky));

                // A key taken back on the site: forgotten and asked again
                NexusSource.ForgetKey();
                Preferences.Set(AppConfigKey.NexusApiKey, "taken-back", gamevault.Helper.LoginManager.Instance.GetUserProfile().UserConfigFile, true);
                await popup.InstallAsync();
                Assert.True(popup.FindControl<StackPanel>("uiNexusKey")!.IsVisible);
                Assert.Equal("", NexusSource.ApiKey);
            }
            finally
            {
                window.Content = null;
                window.Close();
                NexusSource.ForgetKey();
                NexusSource.Api = "https://api.nexusmods.com";
                ModsPopup.OpenPage = gamevault.Helper.Platform.PlatformInfo.OpenUrl;
                ModsPopup.TakeNexusLinks = gamevault.PipeServiceHandler.RegisterNexusLinks;
                session.Server.ModSiteDownloads.Clear();
                try { Directory.Delete(root, true); } catch { }
            }
        }
}
}
