using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GameVault.Core;
using GameVault.Core.Retro;
using gamevault.Helper;
using gamevault.Helper.Integrations;
using gamevault.Helper.Platform;
using gamevault.Localization;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    /// <summary>What the mods are installed for: a Switch game played with Eden, or a PC game's folder.</summary>
    internal abstract class ModTarget
    {
        public abstract string Name { get; }
        /// <summary>The game's version here ("1.2.1"), for the file made for it; null when none says it.</summary>
        public abstract string? Version { get; }
        /// <summary>The game runs: its mods do not change now.</summary>
        public abstract bool Busy { get; }
        /// <summary>The sites its mods come from, the first shown first.</summary>
        public virtual IReadOnlyList<ModSource> Sources() => new ModSource[] { new GameBananaSource() };
        /// <summary>The site's mods installed, as the site names them.</summary>
        public abstract IEnumerable<string> InstalledIds(ModSource source);
        public abstract Task InstallAsync(ModSource source, ModDetail mod, ModFileItem file, IProgress<double> progress, CancellationToken ct);
        /// <summary>A file made for another mod manager, which may not work.</summary>
        public virtual bool ForAnotherManager(ModFileItem file) => false;
    }

    internal sealed class SwitchModTarget(RetroGame game) : ModTarget
    {
        public override string Name => game.Name;
        public override string? Version => SwitchModsService.VersionOf(game);
        public override bool Busy => game.Busy;
        public override IEnumerable<string> InstalledIds(ModSource source) => SwitchModsService.Installed(game).Select(m => m.ModId).OfType<int>().Select(id => id.ToString());
        public override Task InstallAsync(ModSource source, ModDetail mod, ModFileItem file, IProgress<double> progress, CancellationToken ct) =>
            SwitchModsService.InstallAsync(game, (GameBananaModPage)mod.Raw!, (GameBananaFile)file.Raw!, progress, ct);
        public override bool ForAnotherManager(ModFileItem file) => file.Raw is GameBananaFile own && SwitchMods.NeedsAnotherManager(own.AsModFile);
    }

    internal sealed class PcModTarget(Models.Game game, string installation) : ModTarget
    {
        public override string Name => game.Title ?? "";
        public override string? Version => InstalledGameState.Read(installation).Version;
        public override bool Busy => GameTimeTracker.IsRunning(game.ID, installation);
        public override IReadOnlyList<ModSource> Sources() => new ModSource[] { new GameBananaSource(), new ThunderstoreSource(), new NexusSource() };
        public override IEnumerable<string> InstalledIds(ModSource source) => PcModsService.Installed(installation).Where(m => m.Source == source.Id).Select(source.KeyOf);
        public override Task InstallAsync(ModSource source, ModDetail mod, ModFileItem file, IProgress<double> progress, CancellationToken ct) =>
            PcModsService.InstallAsync(game, installation, source, mod, file, progress, ct);
    }

    /// <summary>
    /// A game's mods on GameBanana (and, for a PC game, Thunderstore and Nexus Mods), the most downloaded first, or
    /// found by words; a mod's file for the game's version chosen, installed in one click.
    /// </summary>
    public partial class ModsPopup : UserControl
    {
        private readonly ModTarget game;
        private readonly IReadOnlyList<ModSource> sources;
        private readonly CancellationTokenSource closing = new();
        private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
        private readonly List<ModItem> mods = new();
        private ModSource source;
        private int page = 1, listing, showing;
        private ModDetail? shown;
        /// <summary>What installs a Nexus Mods file once its "Slow download" link comes.</summary>
        private Func<NexusLink, Task>? expecting;
        /// <summary>Not the browser nor the PC's links in the tests.</summary>
        internal static Action<string> OpenPage = PlatformInfo.OpenUrl;
        internal static Func<bool> TakeNexusLinks = PipeServiceHandler.RegisterNexusLinks;

        public ModsPopup() : this(new RetroGame()) { }

        internal ModsPopup(RetroGame game) : this(new SwitchModTarget(game)) { }

        internal ModsPopup(ModTarget game)
        {
            InitializeComponent();
            this.game = game;
            sources = game.Sources();
            source = sources[0];
            uiTitle.Text = Loc.F("Mods for {0}", game.Name);
            uiSources.IsVisible = sources.Count > 1;
            foreach (ModSource each in sources)
            {
                var chip = new ToggleButton { Content = each.Name, Tag = each, Margin = new Avalonia.Thickness(0, 0, 8, 0) };
                chip.Classes.Add("chip");
                chip.Click += async (_, _) => await ChooseAsync(each);
                uiSources.Children.Add(chip);
            }
            ShowSource();
            searchTimer.Tick += async (_, _) =>
            {
                searchTimer.Stop();
                await ListAsync(reset: true);
            };
            uiSearch.TextChanged += (_, _) =>
            {
                searchTimer.Stop();
                searchTimer.Start();
            };
            uiList.SelectionChanged += async (_, _) =>
            {
                if (uiList.SelectedItem is ModItem mod)
                    await ShowAsync(mod);
            };
            uiFiles.SelectionChanged += (_, _) => DescribeFile();
            AttachedToVisualTree += async (_, _) => await ListAsync(reset: true);
            DetachedFromVisualTree += (_, _) =>
            {
                closing.Cancel();
                if (expecting != null)
                    NexusSource.StopExpecting(expecting);
            };
        }

        private void ShowSource()
        {
            foreach (ToggleButton chip in uiSources.Children.OfType<ToggleButton>())
                chip.IsChecked = chip.Tag == source;
            uiNotice.Text = Loc.F("These mods come from {0}: players made them, SanctuaryVault did not test them. If the game no longer starts, turn the mod off or remove it on the game page.", source.Name);
            uiPage.Content = Loc.F("See it on {0}", source.Name);
        }

        /// <summary>Another site's mods for the game.</summary>
        internal async Task ChooseAsync(ModSource chosen)
        {
            source = chosen;
            ShowSource();
            shown = null;
            uiDetail.IsVisible = false;
            uiHint.IsVisible = true;
            uiHint.Text = Loc.T("Choose a mod in the list.");
            await ListAsync(reset: true);
        }

        /// <summary>The game's mods, a page more or from the first.</summary>
        internal async Task ListAsync(bool reset)
        {
            int mine = ++listing;
            ModSource from = source;
            if (reset)
            {
                page = 1;
                mods.Clear();
                uiList.ItemsSource = null;
            }
            uiMore.IsVisible = false;
            try
            {
                bool known = await from.FindGameAsync(game.Name);
                if (mine != listing)
                    return;
                if (!known)
                {
                    uiHint.Text = Loc.F("{0} has no mods for this game.", from.Name);
                    uiList.ItemsSource = null;
                    return;
                }
                var (found, more) = await from.ModsAsync(uiSearch.Text, page);
                if (mine != listing)
                    return;
                var installed = game.InstalledIds(from).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (ModItem mod in found.Where(f => mods.All(m => m.Id != f.Id)))
                {
                    mod.Installed = installed.Contains(mod.Id);
                    mods.Add(mod);
                }
                uiList.ItemsSource = mods.ToList();
                uiMore.IsVisible = more;
                if (mods.Count == 0)
                    uiHint.Text = Loc.T("No mod found.");
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                if (mine == listing)
                    uiHint.Text = Loc.F("{0} could not be reached. Try again later.", from.Name);
            }
        }

        private async void More_Click(object? sender, RoutedEventArgs e)
        {
            page++;
            await ListAsync(reset: false);
        }

        /// <summary>A mod's description and its files, the one for the game's version chosen.</summary>
        internal async Task ShowAsync(ModItem mod)
        {
            int mine = ++showing;
            ModSource from = source;
            uiHint.IsVisible = false;
            uiDetail.IsVisible = true;
            uiNexusKey.IsVisible = false;
            uiName.Text = mod.Name;
            uiDescription.Text = "";
            uiFiles.ItemsSource = null;
            uiFileNote.Text = "";
            uiStatus.Text = Loc.T("Loading...");
            uiInstall.IsEnabled = false;
            shown = null;
            try
            {
                ModDetail? page = await from.ModAsync(mod);
                if (mine != showing)
                    return;
                shown = page;
                uiDescription.Text = page?.Description ?? "";
                var files = page?.Files ?? new();
                uiFiles.ItemsSource = files;
                uiStatus.Text = files.Count == 0 ? from.NoFile : "";
                if (files.Count > 0)
                    uiFiles.SelectedItem = files[SwitchMods.BestFile(files.Select((f, i) => f.AsModFile(i)).ToList(), game.Version)!.Id];
                uiInstall.Content = Loc.T(mod.Installed ? "Install again" : "Install");
                uiInstall.IsEnabled = Installable;
                if (game.Busy)
                    uiStatus.Text = Loc.T("The mods change once the game is closed.");
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                if (mine == showing)
                    uiStatus.Text = Loc.F("{0} could not be reached. Try again later.", from.Name);
            }
        }

        private void DescribeFile()
        {
            if (uiFiles.SelectedItem is not ModFileItem file)
            {
                uiFileNote.Text = "";
                return;
            }
            string? version = game.Version;
            uiInstall.IsEnabled = Installable;
            if (SwitchMods.MadeForAnother(file.AsModFile(0), version) is string other)
            {
                uiFileNote.Text = Loc.F("This file is made for version {0} of the game and yours is in {1}: the game would no longer start. Look on the mod's page for a file for {1}.", other, version!);
                return;
            }
            var notes = new List<string>();
            if (version != null)
                notes.Add(SwitchMods.Names(file.Name + " " + file.Description, version)
                    ? Loc.F("Made for your version of the game ({0}).", version)
                    : Loc.F("Your game is in version {0}: check on the mod's page that this file works with it.", version));
            if (game.ForAnotherManager(file))
                notes.Add(Loc.T("This file is made for another mod manager: it may not work."));
            uiFileNote.Text = string.Join(" ", notes);
        }

        /// <summary>A file chosen, the game closed, and the file not made for another version of the game.</summary>
        private bool Installable => shown != null && uiFiles.SelectedItem is ModFileItem file && !game.Busy
            && SwitchMods.MadeForAnother(file.AsModFile(0), game.Version) == null;

        private async void Install_Click(object? sender, RoutedEventArgs e) => await InstallAsync();

        internal async Task InstallAsync()
        {
            if (!Installable || uiFiles.SelectedItem is not ModFileItem file || shown == null)
                return;
            if (source is NexusSource nexus)
            {
                if (NexusSource.ApiKey.Length == 0)
                {
                    uiNexusKey.IsVisible = true;
                    uiStatus.Text = "";
                    return;
                }
                try
                {
                    if (!await NexusSource.IsPremiumAsync())
                    {
                        WaitForNexus(nexus, shown, file);
                        return;
                    }
                }
                catch (UnauthorizedAccessException refused)
                {
                    uiNexusKey.IsVisible = true;
                    uiStatus.Text = refused.Message;
                    return;
                }
                catch (Exception ex)
                {
                    Log.Ignored(ex);
                    uiStatus.Text = Loc.F("{0} could not be reached. Try again later.", source.Name);
                    return;
                }
            }
            await InstallFileAsync(source, shown, file);
        }

        /// <summary>
        /// A free Nexus Mods account: the file's page opened, its "Slow download" gives the link that installs it. The
        /// browser hands "nxm://" links to SanctuaryVault from now on (as it does to Vortex).
        /// </summary>
        private void WaitForNexus(NexusSource nexus, ModDetail mod, ModFileItem file)
        {
            if (!TakeNexusLinks())
            {
                uiStatus.Text = Loc.T("Nexus Mods gives a file in one click to its Premium members only: download it from its page.");
                OpenPage(nexus.FilePage(mod, file));
                return;
            }
            if (expecting != null)
                NexusSource.StopExpecting(expecting);
            expecting = link => InstallFileAsync(nexus, mod, new ModFileItem
            {
                Id = link.FileId.ToString(),
                Name = mod.Files.FirstOrDefault(f => f.Id == link.FileId.ToString())?.Name ?? file.Name,
                Raw = link,
            });
            NexusSource.Expect(nexus.Domain!, int.Parse(mod.Id), expecting);
            OpenPage(nexus.FilePage(mod, file));
            uiStatus.Text = Loc.T("On the Nexus Mods page, click \"Slow download\": the mod then installs by itself.");
        }

        internal async Task InstallFileAsync(ModSource from, ModDetail mod, ModFileItem file)
        {
            uiInstall.IsEnabled = uiFiles.IsEnabled = false;
            uiProgress.IsVisible = true;
            uiProgress.Value = 0;
            uiStatus.Text = Loc.T("Downloading...");
            try
            {
                await game.InstallAsync(from, mod, file, new Progress<double>(p => uiProgress.Value = p), closing.Token);
                uiStatus.Text = Loc.T("Installed: it is on the next time the game starts.");
                var installed = game.InstalledIds(from).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (from == source)
                {
                    foreach (ModItem item in mods)
                        item.Installed = installed.Contains(item.Id);
                    uiList.ItemsSource = mods.ToList();
                }
                MainWindowViewModel.Instance.AppBarText = Loc.F("{0} installed for {1}", mod.Name, game.Name);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                uiStatus.Text = ex.Message;
            }
            finally
            {
                uiProgress.IsVisible = false;
                uiFiles.IsEnabled = true;
                uiInstall.IsEnabled = Installable;
            }
        }

        private async void NexusKey_Click(object? sender, RoutedEventArgs e) => await SaveNexusKeyAsync();

        internal async Task SaveNexusKeyAsync()
        {
            string key = uiNexusKeyBox.Text ?? "";
            if (key.Trim().Length == 0)
                return;
            try
            {
                if (await NexusSource.SetKeyAsync(key) is string problem)
                {
                    uiStatus.Text = problem;
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                uiStatus.Text = Loc.F("{0} could not be reached. Try again later.", "Nexus Mods");
                return;
            }
            uiNexusKeyBox.Text = "";
            uiNexusKey.IsVisible = false;
            await InstallAsync();
        }

        private void NexusKeyPage_Click(object? sender, RoutedEventArgs e) => PlatformInfo.OpenUrl(NexusSource.KeyPage);

        private void Page_Click(object? sender, RoutedEventArgs e)
        {
            if (shown?.Url is string url)
                PlatformInfo.OpenUrl(url);
        }

        private void Close_Click(object? sender, RoutedEventArgs e) => MainWindowViewModel.Instance.ClosePopup();
    }
}
