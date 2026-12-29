using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GameVault.Core;
using GameVault.Core.Couch;
using gamevault.Helper;
using gamevault.Helper.Platform;
using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    /// <summary>The menus of the living-room mode.</summary>
    internal enum CouchMenu { Main, Quick, Filter, Settings, Stats, Achievements, Custom, Downloads, Challenge, Friends, News, InstallLocation, Updates, Handoff, States, Tonight, Chats, Chat, QuickReply, Journey, Captures }

    /// <summary>
    /// The menu shown over a game (Start + Back, Windows): a small window always in front, moved through with the
    /// gamepad as it is read whatever window has the keyboard.
    /// </summary>
    internal sealed class CouchOverlay : Window
    {
        private readonly List<(Border Frame, Action Run)> lines = new();
        private int selected;

        public CouchOverlay(string title, IEnumerable<(string Text, Action Run)> actions)
        {
            SystemDecorations = SystemDecorations.None;
            Topmost = true;
            ShowInTaskbar = false;
            CanResize = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.Parse("#0B1018"));
            var panel = new StackPanel { Width = 520, Margin = new Thickness(34, 30), Spacing = 12 };
            panel.Children.Add(new TextBlock
            {
                Text = title, FontSize = 26, FontWeight = FontWeight.ExtraBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 8),
            });
            foreach (var (text, run) in actions)
            {
                var frame = new Border
                {
                    CornerRadius = new CornerRadius(14), Padding = new Thickness(22, 15),
                    Child = new TextBlock { Text = text, FontSize = 21, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center },
                };
                int index = lines.Count;
                frame.PointerPressed += (_, _) => { Select(index); Accept(); };
                lines.Add((frame, run));
                panel.Children.Add(frame);
            }
            Content = new Border { BorderBrush = new SolidColorBrush(Color.Parse("#40FFFFFF")), BorderThickness = new Thickness(1), Child = panel };
            Select(0);
        }

        internal int Selected => selected;

        private void Select(int line)
        {
            selected = Math.Clamp(line, 0, lines.Count - 1);
            for (int i = 0; i < lines.Count; i++)
                lines[i].Frame.Background = new SolidColorBrush(Color.Parse(i == selected ? "#7C6BFF" : "#1FFFFFFF"));
        }

        private void Accept() => lines[selected].Run();

        internal void Handle(CouchCommand command)
        {
            switch (command)
            {
                case CouchCommand.Up: Select(selected - 1); break;
                case CouchCommand.Down: Select(selected + 1); break;
                case CouchCommand.Accept: Accept(); break;
                // The first line gives the game back
                case CouchCommand.Back: lines[0].Run(); break;
            }
        }
    }

    public partial class CouchUserControl
    {
        private readonly Stopwatch idle = Stopwatch.StartNew();
        private List<string> genres = new();
        private CouchSettings? settings;
        private CouchMenu menu = CouchMenu.Main;
        private CouchOverlay? overlay;

        private static string SettingsFile => Path.Combine(Path.GetDirectoryName(ProfileManager.ProfileConfigFile) ?? "", "couch.json");

        /// <summary>How this mode looks and behaves, as the player set it.</summary>
        internal CouchSettings Settings
        {
            get
            {
                if (settings == null)
                {
                    try { settings = CouchSettings.Load(SettingsFile); }
                    catch (Exception ex) { Log.Ignored(ex); settings = new CouchSettings(); }
                }
                return settings;
            }
            set
            {
                settings = value;
                ApplyLook();
            }
        }

        internal void SaveSettings()
        {
            try { Settings.Save(SettingsFile); }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        private void InitMore()
        {
            // The client's messages, whose bar the mode hides: shown in it while it is on the screen
            AttachedToVisualTree += (_, _) => MainWindowViewModel.Instance.PropertyChanged += ClientSaid;
            DetachedFromVisualTree += (_, _) => MainWindowViewModel.Instance.PropertyChanged -= ClientSaid;
            AttachedToVisualTree += (_, _) => RetroService.InstallChanged += RetroInstallChanged;
            DetachedFromVisualTree += (_, _) => RetroService.InstallChanged -= RetroInstallChanged;
            AttachedToVisualTree += (_, _) => { ListenToChat(true); Resume.Changed += HandoffChanged; };
            DetachedFromVisualTree += (_, _) => { ListenToChat(false); Resume.Changed -= HandoffChanged; };
            // A library game's color comes when its cover is read
            uiAccentProbe.PropertyChanged += (_, e) =>
            {
                if (e.Property == CacheImage.AccentColorProperty && shownBack?.Pc != null && ReferenceEquals(uiAccentProbe.Data, shownBack.Pc))
                    ShowAccent(shownBack);
            };
            PointerMoved += (_, _) =>
            {
                idle.Restart();
                if (curtain == Curtain.Saver)
                    HideCurtain();
            };
        }

        // --- The order and the filters of the games ---

        private static CouchEntry EntryOf(CouchItem item)
        {
            if (item.Retro is RetroGame retro)
                return new CouchEntry(retro.Name, item.Installed, retro.MinutesPlayed, null, retro.Genres);
            Game game = item.Pc!;
            InstallViewModel.Instance.PlayRecords.TryGetValue(game.ID, out var record);
            return new CouchEntry(game.Title ?? "", item.Installed, record?.MinutesPlayed ?? 0, record?.LastPlayedAt,
                game.Metadata?.Genres?.Select(g => g.Name).Where(n => !string.IsNullOrEmpty(n)).ToList() ?? new List<string>());
        }

        /// <summary>The games of a list (given by name) the filters keep, in the order chosen.</summary>
        private List<CouchItem> Filtered(List<CouchItem> items) =>
            Settings.IsFiltered ? CouchFilter.Apply(items.Select(EntryOf).ToList(), Settings).Select(i => items[i]).ToList() : items;

        /// <summary>The games shown again after a filter or a favorite changed.</summary>
        private void Reshow() => Show(all.Where(i => i.Pc != null).Select(i => i.Pc!), all.Where(i => i.Retro != null).Select(i => i.Retro!));

        // --- The home: tiles instead of games ---

        private readonly Dictionary<string, CouchTile> tiles = new();
        private string challengeText = "";

        private CouchItem? homeArt;

        private List<CouchItem> HomeTiles(CouchItem? lastPlayed)
        {
            homeArt = lastPlayed;
            tiles.Clear();
            var home = new List<CouchItem>();
            void Add(string id, string title, string subtitle, Func<Task> run)
            {
                var tile = new CouchTile { Id = id, Title = title, Subtitle = subtitle, Run = run };
                tiles[id] = tile;
                home.Add(new CouchItem { Tile = tile, Installed = true });
            }
            Task Do(Action action)
            {
                action();
                return Task.CompletedTask;
            }
            if (lastPlayed != null)
                Add("resume", Loc.T("Resume"), lastPlayed.Title, () => Do(() => OpenGame(lastPlayed.Key)));
            // A retro game left on another device
            handoffShown = HandoffKey;
            if (Handoff is { } session)
                Add("handoff", Loc.T("Resume where you left off"), $"{session.Name} · {session.DeviceName}", () => Do(OpenHandoff));
            Add("random", Loc.T("What to play tonight?"), Loc.T("Short, forgotten, never played: you choose"), OpenTonightAsync);
            // Read here, with the gamepad: the desktop's pages are not left for
            Add("challenge", Loc.T("Challenge of the week"), challengeText, OpenChallengeAsync);
            Add("friends", Loc.T("Friends"), FriendsText(), OpenFriendsAsync);
            if (ChatService.Instance.IsAvailable)
                Add("chat", Loc.T("Messages"), ChatText(), OpenChatsAsync);
            if (updates.Count > 0)
                Add("updates", Loc.T("Updates"), Loc.Plural(updates.Count, "{0} game to update", "{0} games to update"), () => Do(() => ShowMenu(CouchMenu.Updates)));
            Add("downloads", Loc.T("Downloads"), DownloadsText(), () => Do(() => ShowMenu(CouchMenu.Downloads)));
            Add("news", Loc.T("News"), Loc.T("What is new on the server"), OpenNewsAsync);
            Add("stats", Loc.T("Statistics"), Loc.T("Your games and your play time"), () => Do(() => ShowMenu(CouchMenu.Stats)));
            foreach (CouchApp app in Settings.Apps)
                Add("app:" + app.Path, app.Name, Loc.T("Application"), () => Do(() => CouchSystem.Open(app)));
            return home;
        }

        /// <summary>A game's screen, from wherever: its tab is shown, the recent ones first.</summary>
        private void OpenGame(string key)
        {
            for (int tab = 0; tab < Tabs.Count; tab++)
            {
                int index = Tabs[tab].Items.FindIndex(i => i.Key == key);
                if (index < 0)
                    continue;
                Navigator.Select(tab, index);
                ShowTab();
                Navigator.Apply(CouchCommand.Accept);
                ShowScreen();
                return;
            }
        }

        private static string FriendsText()
        {
            try
            {
                int me = LoginManager.Instance.GetCurrentUser()?.ID ?? -1;
                var others = ActivityService.Instance.All.Where(a => a.UserId != me).ToList();
                int playing = others.Count(a => a.IsPlaying);
                return playing > 0 ? Loc.Plural(playing, "{0} friend is playing", "{0} friends are playing")
                    : others.Count > 0 ? Loc.Plural(others.Count, "{0} friend online", "{0} friends online")
                    : Loc.T("Nobody is online");
            }
            catch (Exception ex) { Log.Ignored(ex); return ""; }
        }

        private static string DownloadsText()
        {
            try
            {
                int running = DownloadsViewModel.Instance.DownloadedGames.Count(d => d.IsBusy()) + DownloadsViewModel.Instance.RetroDownloads.Count(d => d.IsRunning);
                return running > 0 ? Loc.Plural(running, "{0} in progress", "{0} in progress") : Loc.T("None in progress");
            }
            catch (Exception ex) { Log.Ignored(ex); return ""; }
        }

        /// <summary>The challenge of the week on its tile, asked once the games are shown.</summary>
        internal async Task LoadChallengeAsync()
        {
            try
            {
                ChallengeState? state = await ChallengesService.GetAsync();
                int me = LoginManager.Instance.GetCurrentUser()?.ID ?? -1;
                ChallengeRank? mine = state?.Board.FirstOrDefault(r => r.UserId == me);
                challengeText = state == null ? Loc.T("Not available on this server")
                    : mine?.DoneAt != null ? $"{state.Challenge.Text} · {Loc.T("Completed")}"
                    : $"{state.Challenge.Text} · {Loc.F("{0} of {1}", state.Challenge.Amount(mine?.Value ?? 0), state.Challenge.Amount(state.Challenge.Goal))}";
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                challengeText = "";
            }
            if (tiles.TryGetValue("challenge", out CouchTile? tile))
                tile.Subtitle = challengeText;
        }

        // --- The menus ---

        internal CouchMenu Menu => menu;
        private string MenuTitle => menu switch
        {
            CouchMenu.Quick => Loc.T("Quick access"),
            CouchMenu.Filter => Loc.T("Order and filters"),
            CouchMenu.Settings => Loc.T("Settings"),
            CouchMenu.Stats => Loc.T("Statistics"),
            CouchMenu.Achievements => Loc.T("Achievements"),
            CouchMenu.Custom => PageName,
            CouchMenu.Downloads => Loc.T("Downloads"),
            CouchMenu.Challenge => Loc.T("Challenge of the week"),
            CouchMenu.Friends => Loc.T("Friends"),
            CouchMenu.News => Loc.T("News"),
            CouchMenu.InstallLocation => Loc.T("Where should the game be installed?"),
            CouchMenu.Updates => Loc.T("Updates"),
            CouchMenu.Handoff => Loc.T("Resume where you left off"),
            CouchMenu.States => Loc.T("Save states"),
            CouchMenu.Tonight => Loc.T("What to play tonight?"),
            CouchMenu.Chats => Loc.T("Messages"),
            CouchMenu.Chat => ChatTitle(chatOpen ?? ""),
            CouchMenu.QuickReply => Loc.T("A quick answer"),
            CouchMenu.Journey => Loc.T("My journey"),
            _ => Loc.T("Living-room mode"),
        };

        internal void ShowMenu(CouchMenu kind)
        {
            menu = kind;
            BuildMenu();
            Navigator.OpenMenu();
            ShowScreen();
        }

        private void CloseMenu()
        {
            Navigator.CloseMenu();
            ShowScreen();
        }

        /// <summary>The commands of the menus and of the home, before the games' ones; true when it was one of them.</summary>
        private bool HandleMore(CouchCommand command)
        {
            bool inMenu = Navigator.Screen == CouchScreen.Menu;
            if (!inMenu && command is CouchCommand.Menu or CouchCommand.Quick)
            {
                Play(CouchSound.Panel);
                ShowMenu(command == CouchCommand.Menu ? CouchMenu.Main : CouchMenu.Quick);
                return true;
            }
            if (command is CouchCommand.Quick)
                return true;
            if (command is CouchCommand.Filter)
            {
                if (Navigator.Screen == CouchScreen.Home)
                {
                    Play(CouchSound.Panel);
                    ShowMenu(CouchMenu.Filter);
                }
                return true;
            }
            // The settings and the statistics are opened from the menu: back to it
            // No folder chosen: the download is not started
            if (inMenu && command == CouchCommand.Back && menu == CouchMenu.InstallLocation)
            {
                Play(CouchSound.Back);
                AnswerInstallLocation(string.Empty);
                return true;
            }
            // The takeover of a game is called off: it goes on there
            if (inMenu && command is CouchCommand.Back or CouchCommand.Menu && menu == CouchMenu.Handoff && takingOver != null)
            {
                Play(CouchSound.Back);
                takingOver.Cancel();
                return true;
            }
            if (inMenu && command == CouchCommand.Back && menu == CouchMenu.Captures)
            {
                Play(CouchSound.Back);
                LeaveCaptures();
                return true;
            }
            if (inMenu && command == CouchCommand.Back && menu is CouchMenu.Chat or CouchMenu.QuickReply)
            {
                Play(CouchSound.Back);
                ShowMenu(menu == CouchMenu.Chat ? CouchMenu.Chats : CouchMenu.Chat);
                return true;
            }
            if (inMenu && command == CouchCommand.Back && menu is CouchMenu.Settings or CouchMenu.Stats or CouchMenu.Custom)
            {
                Play(CouchSound.Back);
                // A page of the settings goes back to their pages, on the one it was
                if (menu == CouchMenu.Custom)
                {
                    ShowMenu(CouchMenu.Settings);
                    Navigator.SelectLine(Array.FindIndex(Pages, p => p.Page == SettingsPage));
                    ShowScreen(false);
                }
                else
                    ShowMenu(CouchMenu.Main);
                return true;
            }
            if (Navigator.Screen == CouchScreen.Home && command == CouchCommand.Accept && Current?.Tile is CouchTile tile)
            {
                Play(CouchSound.Accept);
                _ = RunAsync(new CouchLine { Text = tile.Title, Run = tile.Run });
                return true;
            }
            return false;
        }

        private void BuildMenu()
        {
            MenuLines = menu switch
            {
                CouchMenu.Quick => QuickLines(),
                CouchMenu.Filter => FilterLines(),
                CouchMenu.Settings => SettingsPagesLines(),
                CouchMenu.Custom => CustomLines(),
                CouchMenu.Stats => StatsLines(),
                CouchMenu.Achievements => AchievementLines(),
                CouchMenu.Downloads => DownloadsLines(),
                CouchMenu.Challenge => ChallengeLines(),
                CouchMenu.Friends => FriendsLines(),
                CouchMenu.News => NewsLines(),
                CouchMenu.InstallLocation => InstallLocationLines(),
                CouchMenu.Updates => UpdatesLines(),
                CouchMenu.Handoff => HandoffLines(),
                CouchMenu.States => StatesLines(),
                CouchMenu.Tonight => TonightLines(),
                CouchMenu.Chats => ChatsLines(),
                CouchMenu.Chat => ChatLines(),
                CouchMenu.QuickReply => QuickReplyLines(),
                CouchMenu.Journey => JourneyLines(),
                CouchMenu.Captures => captureLines.ToList<CouchLine>(),
                _ => MainLines(),
            };
            Navigator.MenuCount = MenuLines.Count;
            // The downloads and the installation have their own screens; the others are a list of lines
            foreach (ItemsControl lines in new ItemsControl[] { uiMenuLines, uiDownloadLines, uiPlaceLines, uiCaptureLines })
                lines.ItemsSource = lines == MenuItems ? MenuLines : null;
            uiMenuBox.IsVisible = MenuPanel == uiMenuBox;
            uiDownloadsBoard.IsVisible = MenuPanel == uiDownloadsBoard;
            uiPlaceBoard.IsVisible = MenuPanel == uiPlaceBoard;
            uiCapturesBoard.IsVisible = MenuPanel == uiCapturesBoard;
            // A list of achievements needs the width of their descriptions
            PlaceMenu();
            uiMenuScroll.Offset = default;
        }

        /// <summary>Where the menu shown is drawn: its own screen, or the box of lines.</summary>
        private Control MenuPanel => menu switch
        {
            CouchMenu.Downloads => uiDownloadsBoard,
            CouchMenu.InstallLocation => uiPlaceBoard,
            CouchMenu.Captures => uiCapturesBoard,
            _ => uiMenuBox,
        };

        internal ItemsControl MenuItems => menu switch
        {
            CouchMenu.Downloads => uiDownloadLines,
            CouchMenu.InstallLocation => uiPlaceLines,
            CouchMenu.Captures => uiCaptureLines,
            _ => uiMenuLines,
        };

        /// <summary>What the buttons do in the menu shown: the chosen download's own actions, the installation's switch.</summary>
        private CouchStat[] MenuHints()
        {
            if (menu == CouchMenu.InstallLocation)
                return new[] { new CouchStat("A", Loc.T("Install here")), new CouchStat("Y", Loc.T("Ask each time")), new CouchStat("B", Loc.T("Cancel")) };
            if (menu == CouchMenu.Captures)
            {
                var hints = new List<CouchStat> { new("LB RB", Loc.T("Other captures")), new("B", Loc.T("Back")) };
                if (Navigator.MenuLine < captureLines.Count && captureLines[Navigator.MenuLine].OpensOutside)
                    hints.Insert(0, new CouchStat("A", Loc.T("Open")));
                return hints.ToArray();
            }
            if (menu == CouchMenu.Downloads)
            {
                var hints = new List<CouchStat>();
                if (Navigator.MenuLine < MenuLines.Count && MenuLines[Navigator.MenuLine] is CouchDownloadLine card)
                {
                    var (main, second) = DownloadActions(card.Download);
                    if (main != null)
                        hints.Add(new CouchStat("A", main));
                    if (second != null)
                        hints.Add(new CouchStat("X", second));
                }
                hints.Add(new CouchStat("B", Loc.T("Back")));
                return hints.ToArray();
            }
            return new[] { new CouchStat("A", Loc.T("Choose")), new CouchStat("B", Loc.T("Back")) };
        }

        private static CouchLine Line(string text, Action run) => new() { Text = text, Run = () => { run(); return Task.CompletedTask; } };

        /// <summary>A line that changes a setting: kept, and the menu shown again with its new text.</summary>
        private CouchLine Setting(string text, Action change, bool games = false) => Line(text, () =>
        {
            change();
            SaveSettings();
            if (games)
                Reshow();
            else
            {
                BuildMenu();
                ShowScreen(false);
                ShowHero(Current);
            }
        });

        private static string YesNo(bool value) => value ? Loc.T("Yes") : Loc.T("No");

        private List<CouchLine> MainLines()
        {
            var lines = new List<CouchLine>
            {
                Line(Loc.T("Back to the games"), CloseMenu),
                Line(Loc.T("A game at random"), () => OpenRandom()),
                new() { Text = Loc.T("Read the games again"), Run = async () => { CloseMenu(); await LoadAsync(); } },
                Line(Loc.T("Settings"), () => ShowMenu(CouchMenu.Settings)),
                Line(Loc.T("Statistics"), () => ShowMenu(CouchMenu.Stats)),
                // In the Gaming Mode, "the desktop" would be SteamOS's own
                Line(PlatformInfo.IsGamingMode ? Loc.T("Leave the living-room mode") : Loc.T("Back to the desktop"), () => { CloseMenu(); LeaveRequested?.Invoke(); }),
                Line(Loc.T("Change of profile"), () => { CloseMenu(); ShowLogin(); }),
                new() { Text = Loc.T("Quit SanctuaryVault"), Run = () => App.Instance.ExitApp() },
            };
            // A game left running behind: going back to it comes first
            if (GameBehind is string game)
                lines.Insert(0, Line(Loc.F("Back to {0}", game), BackToGameBehind));
            return lines;
        }

        private List<CouchLine> QuickLines()
        {
            var lines = new List<CouchLine>
            {
                Line(Loc.T("Volume +"), () => CouchSystem.Volume(1)),
                Line(Loc.T("Volume −"), () => CouchSystem.Volume(-1)),
                Line(Loc.T("Sound on or off"), () => CouchSystem.Volume(0)),
            };
            if (OperatingSystem.IsWindows())
                lines.Add(Setting(Loc.F("Mouse with the right stick: {0}", YesNo(Settings.Mouse)), () => Settings.Mouse = !Settings.Mouse));
            lines.Add(Power(Loc.T("Sleep"), Loc.T("Put this PC to sleep?"), CouchPower.Sleep));
            lines.Add(Power(Loc.T("Restart"), Loc.T("Restart this PC?"), CouchPower.Restart));
            lines.Add(Power(Loc.T("Shut down"), Loc.T("Shut this PC down?"), CouchPower.ShutDown));
            // From a game's screen too, without going back to the home
            if (ChatService.Instance.IsAvailable)
                lines.Add(new CouchLine { Text = Loc.T("Messages"), Run = OpenChatsAsync });
            lines.Add(Line(Loc.T("Close"), CloseMenu));
            return lines;
        }

        /// <summary>The PC's sleep or power, after its question.</summary>
        private static CouchLine Power(string text, string question, CouchPower power) => new()
        {
            Text = text,
            Run = async () =>
            {
                if (await DialogService.ConfirmAsync(question))
                    CouchSystem.Power(power);
            },
        };

        private List<CouchLine> FilterLines()
        {
            string order = Settings.Sort switch { CouchSettings.ByRecent => Loc.T("played last"), CouchSettings.ByTime => Loc.T("most played"), _ => Loc.T("name") };
            var choices = new List<string?> { null };
            choices.AddRange(genres);
            return new List<CouchLine>
            {
                Setting(Loc.F("Order: {0}", order), () => Settings.Sort = CouchSettings.Next(new[] { CouchSettings.ByName, CouchSettings.ByRecent, CouchSettings.ByTime }, Settings.Sort), games: true),
                Setting(Loc.F("Installed only: {0}", YesNo(Settings.InstalledOnly)), () => Settings.InstalledOnly = !Settings.InstalledOnly, games: true),
                Setting(Loc.F("Never played only: {0}", YesNo(Settings.NeverPlayed)), () => Settings.NeverPlayed = !Settings.NeverPlayed, games: true),
                Setting(Loc.F("Genre: {0}", Settings.Genre ?? Loc.T("all")), () => Settings.Genre = CouchSettings.Next(choices, Settings.Genre), games: true),
                Setting(Loc.T("Show everything"), () => (Settings.Sort, Settings.InstalledOnly, Settings.NeverPlayed, Settings.Genre) = (CouchSettings.ByName, false, false, null), games: true),
                Line(Loc.T("Close"), CloseMenu),
            };
        }

        /// <summary>A program chosen on the disk (with the mouse or the keyboard, once) becomes a tile of the home.</summary>
        private async Task AddAppAsync()
        {
            if (TopLevel.GetTopLevel(this) is not TopLevel top)
                return;
            var chosen = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Loc.T("Add an application to the home..."), AllowMultiple = false });
            if (chosen.FirstOrDefault()?.TryGetLocalPath() is string path)
                AddApp(new CouchApp(Path.GetFileNameWithoutExtension(path), path));
        }

        internal void AddApp(CouchApp app)
        {
            Settings.Apps.RemoveAll(a => a.Path == app.Path);
            Settings.Apps.Add(app);
            SaveSettings();
            Reshow();
        }

        private List<CouchLine> StatsLines()
        {
            var games = all.Where(i => !i.IsTile).ToList();
            int minutes = games.Sum(MinutesOf);
            var lines = new List<string>
            {
                Loc.F("Library: {0} · Consoles and retro: {1}", games.Count(i => i.Pc != null), games.Count(i => i.Retro != null)),
                Loc.F("Installed here: {0}", games.Count(i => i.Installed)),
                Loc.F("Played: {0} · Never played: {1}", games.Count(i => MinutesOf(i) > 0), games.Count(i => MinutesOf(i) == 0)),
                Loc.F("Play time: {0}", minutes > 0 ? Minutes(minutes) : "0 min"),
            };
            lines.AddRange(games.Where(i => MinutesOf(i) > 0).OrderByDescending(MinutesOf).Take(3).Select((i, place) => $"{place + 1}. {i.Title} · {Minutes(MinutesOf(i))}"));
            var shown = lines.Select(text => Line(text, () => { })).ToList();
            shown.Add(Line(Loc.T("Back"), () => ShowMenu(CouchMenu.Main)));
            return shown;
        }

        // --- The achievements of a retro game ---

        /// <summary>The achievements of the game whose screen is shown, once RomM gave them.</summary>
        internal IReadOnlyList<GameVault.Core.Retro.RommProgress.Achievement> ShownAchievements { get; private set; } = Array.Empty<GameVault.Core.Retro.RommProgress.Achievement>();

        /// <summary>The earned ones first (the last earned on top), then the others; their badges a few at a time.</summary>
        private List<CouchLine> AchievementLines()
        {
            var achievements = ShownAchievements;
            int earned = achievements.Count(a => a.Earned);
            var lines = new List<CouchLine>
            {
                Line(Loc.F("Earned: {0} of {1} · {2} of {3} points", earned, achievements.Count, achievements.Where(a => a.Earned).Sum(a => a.Points), achievements.Sum(a => a.Points)), () => { }),
            };
            var shown = achievements.OrderByDescending(a => a.Earned).ThenByDescending(a => a.EarnedAt ?? DateTime.MinValue).ToList();
            var withBadges = new List<(string Url, Action<Avalonia.Media.Imaging.Bitmap> Show)>();
            foreach (var a in shown)
            {
                string detail = a.Description + " · " + Loc.F("{0} pts", a.Points);
                if (a.EarnedAt is DateTime at)
                    detail += " · " + Loc.F("earned on {0}", at.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture));
                var line = new CouchLine { Text = a.Title, Detail = detail, Opacity = a.Earned ? 1 : 0.5 };
                lines.Add(line);
                if ((a.Earned ? a.Badge : a.LockedBadge ?? a.Badge) is string url)
                    withBadges.Add((url, badge => line.Picture = badge));
            }
            lines.Add(Line(Loc.T("Back"), CloseMenu));
            _ = RetroService.LoadBadgesAsync(withBadges);
            return lines;
        }

        // --- The trailer in a game's screen ---

        private CouchPlayer? trailer;
        /// <summary>The video of the game whose screen is shown, its address once YouTube gave it.</summary>
        private string? trailerVideo;
        private Tuple<string, string>? trailerUrl;
        private int trailerGeneration = -1;
        private readonly Stopwatch trailerWait = new();

        /// <summary>The trailer is playing in the game's screen.</summary>
        internal bool TrailerShown => uiTrailerBox.IsVisible;

        /// <summary>The first trailer of a game (else its first gameplay video); none when the setting is off.</summary>
        internal string? TrailerOf(CouchItem item)
        {
            if (!Settings.Trailers || Settings.Performance)
                return null;
            if (item.Retro is RetroGame retro)
                return retro.HasVideo ? $"https://www.youtube.com/watch?v={Uri.EscapeDataString(retro.Video!)}" : null;
            GameMetadata? metadata = item.Pc?.Metadata;
            return metadata?.Trailers?.FirstOrDefault() ?? metadata?.Gameplays?.FirstOrDefault();
        }

        /// <summary>A game's screen is shown: its trailer starts if the player stays on it a moment.</summary>
        private void QueueTrailer(CouchItem item)
        {
            StopTrailer();
            trailerVideo = TrailerOf(item);
            trailerUrl = null;
            trailerGeneration = detailGeneration;
            trailerWait.Restart();
        }

        /// <summary>
        /// The web player is drawn over everything of the window: it plays only on a game's screen with nothing over it
        /// (a menu, a question, the keyboard, the screensaver), and stops as soon as something comes.
        /// </summary>
        private bool TrailerMayPlay => IsVisible && trailerVideo != null && trailerGeneration == detailGeneration
            && Navigator.Screen == CouchScreen.Details && MainWindowViewModel.Instance.Popup == null && DialogService.Current == null
            && curtain == Curtain.None && Editing == null && playing == null && TopLevel.GetTopLevel(this) is Window { IsActive: true };

        /// <summary>
        /// Twice a second: started after two seconds on the screen, stopped when something comes over it. Played to its
        /// end, or never come: the game's picture again, and it is not started again for this game.
        /// </summary>
        internal void KeepTrailer()
        {
            if (FullTrailerShown)
            {
                _ = WatchFullTrailerAsync();
                return;
            }
            if (!TrailerMayPlay)
            {
                if (TrailerShown)
                    StopTrailer();
                return;
            }
            if (!TrailerShown)
            {
                if (trailerWait.Elapsed >= TimeSpan.FromSeconds(2))
                    _ = StartTrailerAsync(trailerGeneration);
                return;
            }
            _ = WatchTrailerAsync();
        }

        private bool trailerStarting;
        private readonly Stopwatch trailerShownFor = new();

        /// <summary>The trailer is heard (its sound plays): the menu's music and the game's theme are quiet meanwhile.</summary>
        internal bool TrailerHeard => (TrailerShown && trailer?.Now == CouchPlayer.State.Heard) || FullTrailerShown;

        // --- "Watch the trailer": the whole screen ---

        private CouchPlayer? fullTrailer;
        internal bool FullTrailerShown => uiTrailerFull.IsVisible;

        /// <summary>The game's video on the whole screen, in the mode's player (not the desktop's, with its side bar).</summary>
        internal async Task OpenFullTrailerAsync(string video)
        {
            StopTrailer();
            uiTrailerFull.IsVisible = true;
            fullTrailer ??= new CouchPlayer();
            uiTrailerFull.Child = fullTrailer;
            Tuple<string, string>? url = await TrailerPopup.PlayableUrl(video, maxHeight: 1080);
            if (!FullTrailerShown)
                return;
            if (url == null)
            {
                CloseFullTrailer();
                return;
            }
            fullTrailer.Play(url.Item1, url.Item2, volume: 1);
        }

        internal void CloseFullTrailer()
        {
            if (!FullTrailerShown)
                return;
            fullTrailer?.Stop();
            uiTrailerFull.Child = null;
            fullTrailer = null;
            uiTrailerFull.IsVisible = false;
            // Just seen: the small one does not start again over the game's screen
            trailerVideo = null;
        }

        /// <summary>Twice a second: played to its end, or never come, the game's screen comes back.</summary>
        private async Task WatchFullTrailerAsync()
        {
            if (fullTrailer == null)
                return;
            // Watched, not idle: no screensaver over it
            idle.Restart();
            if (await fullTrailer.ReadStateAsync() is CouchPlayer.State.Ended or CouchPlayer.State.Failed)
                CloseFullTrailer();
        }

        private async Task WatchTrailerAsync()
        {
            if (trailer == null)
                return;
            CouchPlayer.State state = await trailer.ReadStateAsync();
            bool gaveUp = state == CouchPlayer.State.Loading && trailerShownFor.Elapsed > TimeSpan.FromSeconds(15);
            if (TrailerShown && (state is CouchPlayer.State.Ended or CouchPlayer.State.Failed || gaveUp))
            {
                StopTrailer();
                trailerVideo = null;
            }
        }

        private async Task StartTrailerAsync(int generation)
        {
            if (trailerStarting || !PlatformInfo.HasWebView)
                return;
            trailerStarting = true;
            try
            {
                // Shown 880 pixels wide: 720p is plenty
                trailerUrl ??= await TrailerPopup.PlayableUrl(trailerVideo!, maxHeight: 720);
                if (trailerUrl == null)
                {
                    // Not playable: not asked again for this game
                    trailerVideo = null;
                    return;
                }
                if (generation != detailGeneration || !TrailerMayPlay)
                    return;
                if (trailer == null)
                {
                    trailer = new CouchPlayer();
                    uiTrailerHost.Child = trailer;
                }
                uiTrailerBox.IsVisible = true;
                trailerShownFor.Restart();
                trailer.Play(trailerUrl.Item1, trailerUrl.Item2, volume: 0.9);
            }
            catch (Exception ex) { Log.Ignored(ex); }
            finally { trailerStarting = false; }
        }

        /// <summary>
        /// The game's screen left: the web player itself goes (it keeps its own processes and their memory while it
        /// exists); the next trailer makes another.
        /// </summary>
        private void DropTrailer()
        {
            if (trailer == null)
                return;
            StopTrailer();
            uiTrailerHost.Child = null;
            trailer = null;
        }

        internal bool HasTrailerPlayer => trailer != null;

        private void StopTrailer()
        {
            if (!uiTrailerBox.IsVisible)
                return;
            trailer?.Stop();
            uiTrailerBox.IsVisible = false;
        }

        // --- The logo of the selected game ---

        /// <summary>The selected game's logo is shown instead of its name.</summary>
        internal bool LogoShown => uiLogo.IsVisible;

        /// <summary>The name is shown when the logo did not come by then, and stays: no logo in its place under the player's eyes.</summary>
        internal static TimeSpan LogoWait = TimeSpan.FromSeconds(1.5);

        /// <summary>
        /// A game's logo, else its name. A logo already read shows at once; while it is asked for, neither: the name in
        /// letters replaced by the logo a moment later looked like a fault.
        /// </summary>
        private async Task ShowNameAsync(CouchItem? item, Image logo, TextBlock name, Func<bool> isCurrent, TimeSpan delay)
        {
            void Shown(Avalonia.Media.Imaging.Bitmap? picture)
            {
                logo.Source = picture;
                logo.IsVisible = picture != null;
                name.IsVisible = picture == null;
                name.Opacity = 1;
            }
            Avalonia.Media.Imaging.Bitmap? known = null;
            if (item == null || item.IsTile || !Settings.Logos || GameLogoService.TryGet(item.Retro, item.Pc, out known))
            {
                Shown(known);
                return;
            }
            Shown(null);
            name.Opacity = 0;
            try
            {
                // A held direction passes many games
                await Task.Delay(delay);
                if (!isCurrent())
                    return;
                Task<Avalonia.Media.Imaging.Bitmap?> asking = LogoOf(item);
                await Task.WhenAny(asking, Task.Delay(LogoWait));
                if (isCurrent())
                    Shown(asking.IsCompletedSuccessfully && Settings.Logos ? asking.Result : null);
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        private static Task<Avalonia.Media.Imaging.Bitmap?> LogoOf(CouchItem item) => item.Retro != null ? GameLogoService.OfAsync(item.Retro) : GameLogoService.OfAsync(item.Pc!);

        /// <summary>The logos of the games around the selected one, the nearest first: there when they are selected.</summary>
        private async Task PrepareLogosAsync(int generation)
        {
            if (!Settings.Logos || Navigator.Tab >= Tabs.Count)
                return;
            List<CouchItem> items = Tabs[Navigator.Tab].Items;
            int index = Navigator.Index;
            try
            {
                for (int away = 1; away <= 8 && generation == backGeneration; away += 2)
                    await Task.WhenAll(new[] { index + away, index - away, index + away + 1, index - away - 1 }
                        .Where(i => i >= 0 && i < items.Count && !items[i].IsTile).Select(i => LogoOf(items[i])));
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        // --- The color of the selected game ---

        /// <summary>The accent color shown; null: the theme's.</summary>
        internal Color? AccentShown { get; private set; }

        private void ShowAccent(CouchItem? item)
        {
            Color? color = null;
            if (Settings.DynamicColors && !Settings.Performance && item != null && !item.IsTile)
            {
                if (item.Pc != null)
                {
                    if (!ReferenceEquals(uiAccentProbe.Data, item.Pc))
                        uiAccentProbe.Data = item.Pc;
                    color = uiAccentProbe.AccentColor;
                }
                else
                    color = item.Retro?.Accent;
            }
            if (color == null && Settings.Accent.Length > 0 && Color.TryParse(Settings.Accent, out Color chosen))
                color = chosen;
            if (color is Color dark)
            {
                // Read on a dark screen: a color too dark is made lighter
                double light = (0.299 * dark.R + 0.587 * dark.G + 0.114 * dark.B) / 255;
                if (light < 0.45)
                {
                    double mix = Math.Min(0.6, 0.45 - light + 0.15);
                    color = Color.FromRgb((byte)(dark.R + (255 - dark.R) * mix), (byte)(dark.G + (255 - dark.G) * mix), (byte)(dark.B + (255 - dark.B) * mix));
                }
            }
            if (color == AccentShown)
                return;
            AccentShown = color;
            if (color is Color accent)
                Resources["Brush.Accent"] = new SolidColorBrush(accent);
            else
                Resources.Remove("Brush.Accent");
        }

        // --- Over everything: the welcome, a game that starts, the screensaver ---

        internal enum Curtain { None, Splash, Saver }
        private Curtain curtain;
        private int curtainGeneration, saverTicks;
        internal Curtain CurtainShown => curtain;
        internal string CurtainTitle => uiCurtainTitle.Text ?? "";

        private void ShowCurtain(Curtain kind, CouchItem? item, string title, string text)
        {
            curtain = kind;
            curtainGeneration++;
            uiCurtainPc.IsVisible = item?.Pc != null;
            if (item?.Pc != null)
                uiCurtainPc.Data = item.Pc;
            uiCurtainRetro.IsVisible = item?.Retro != null;
            // The screenshot of the background when it was read for this game, not its small cover stretched over the TV
            uiCurtainRetro.Source = item?.Retro is RetroGame retro && retroShot is { } known
                && known.Game.Id == retro.Id && known.Game.Platform.Slug == retro.Platform.Slug ? known.Shot : item?.Retro?.Banner;
            uiCurtainTitle.Text = title;
            uiCurtainText.Text = text;
            uiCurtainClock.Text = kind == Curtain.Saver ? DateTime.Now.ToString("t", CultureInfo.CurrentCulture) : "";
            uiCurtain.IsVisible = true;
        }

        private void HideCurtain()
        {
            curtain = Curtain.None;
            uiCurtain.IsVisible = false;
            idle.Restart();
        }

        /// <summary>The game's picture while it starts: it goes when the game's window comes, or after a moment.</summary>
        internal void ShowSplash(CouchItem item)
        {
            if (!Settings.Splash)
                return;
            ShowCurtain(Curtain.Splash, item, item.Title, Loc.T("Starting..."));
            int generation = curtainGeneration;
            DispatcherTimer.RunOnce(() =>
            {
                if (curtain == Curtain.Splash && generation == curtainGeneration)
                    HideCurtain();
            }, TimeSpan.FromSeconds(8));
        }

        /// <summary>Nothing touched for the time set: the games are shown one after the other.</summary>
        internal void CheckIdle(TimeSpan idleFor, Random? random = null)
        {
            if (curtain == Curtain.Saver)
            {
                // Another game every 8 seconds
                if (++saverTicks % 16 == 0)
                    ShowSaverGame(random);
                else
                    uiCurtainClock.Text = DateTime.Now.ToString("t", CultureInfo.CurrentCulture);
                return;
            }
            if (Settings.ScreenSaverMinutes <= 0 || curtain != Curtain.None || LoginShown || idleFor < TimeSpan.FromMinutes(Settings.ScreenSaverMinutes) || all.Count == 0
                || MainWindowViewModel.Instance.Popup != null || DialogService.Current != null || Editing != null || overlay != null)
                return;
            saverTicks = 0;
            ShowSaverGame(random);
        }

        private void ShowSaverGame(Random? random)
        {
            if (Settings.SaverShows != "captures")
            {
                ShowSaverItem(random);
                return;
            }
            // The clock alone while the first one is read, then the one before
            if (curtain != Curtain.Saver)
                ShowCurtain(Curtain.Saver, null, "", "");
            _ = ShowSaverCaptureAsync(random);
        }

        private void ShowSaverItem(Random? random)
        {
            // The library's games have a large picture; the retro ones when there are no others
            var pool = all.Where(i => i.Pc != null).ToList();
            if (pool.Count == 0)
                pool = all;
            CouchItem item = pool[(random ?? Random.Shared).Next(pool.Count)];
            ShowCurtain(Curtain.Saver, item, item.Title, item.Retro?.Platform.Name ?? MetaOf(item));
        }

        private int refreshesMore;

        /// <summary>Twice a second: the screensaver, and what the home's tiles tell.</summary>
        private void RefreshMore()
        {
            RefreshDownloads();
            bool front = TopLevel.GetTopLevel(this) is Window { IsActive: true };
            if (front && !ActivityService.Instance.IsPlayingHere)
                CheckIdle(idle.Elapsed);
            else if (curtain != Curtain.Saver)
                idle.Restart();
            if (++refreshesMore % 6 != 0)
                return;
            // Each half minute, as the desktop's card: a game left on another device meanwhile
            if (refreshesMore % 60 == 0 && front && playing == null)
                _ = Resume.RefreshAsync();
            if (tiles.TryGetValue("friends", out CouchTile? friends))
                friends.Subtitle = FriendsText();
            if (tiles.TryGetValue("downloads", out CouchTile? downloads))
                downloads.Subtitle = DownloadsText();
        }

        // --- The friends who played the game ---

        private async Task ShowFriendsAsync(CouchItem item, int generation)
        {
            try
            {
                Game? game = JsonSerializer.Deserialize<Game>(await WebHelper.GetAsync($"{SettingsViewModel.Instance.ServerUrl}/api/games/{item.Pc!.ID}"));
                int me = LoginManager.Instance.GetCurrentUser()?.ID ?? -1;
                var played = (game?.Progresses ?? new List<Progress>()).Where(p => p.User != null && p.User.ID != me && (p.MinutesPlayed ?? 0) > 0)
                    .OrderByDescending(p => p.MinutesPlayed ?? 0).Take(3).Select(p => $"{p.User!.Username} {Minutes(p.MinutesPlayed ?? 0)}").ToList();
                if (played.Count == 0 || generation != detailGeneration)
                    return;
                var shown = (uiDetailStats.ItemsSource as IEnumerable<CouchStat> ?? StatsOf(item)).ToList();
                shown.Add(new CouchStat(Loc.T("Friends"), string.Join(", ", played)));
                uiDetailStats.ItemsSource = shown;
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        // --- Windows: the mouse with the right stick, and the menu over a game ---

        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        private (double X, double Y) mouseRest;
        private bool mouseDown, comboHeld;
        // When Start and Back were last seen held: pressed together in a hurry, they are seldom both down at one reading
        private readonly Stopwatch comboClock = Stopwatch.StartNew();
        private TimeSpan startSeen = TimeSpan.FromDays(-1), backSeen = TimeSpan.FromDays(-1);
        /// <summary>
        /// Start and Back count as pressed together when each was held within this time of the other: some readings (33 ms
        /// apart) for two buttons pressed a little out of step, too little for two presses one after the other (Start to
        /// pause the game, then Select in its menu).
        /// </summary>
        internal static readonly TimeSpan ComboWindow = TimeSpan.FromMilliseconds(100);

        /// <summary>How far the mouse goes for where the stick points: slow near its rest, fast at its end; what is under a pixel is kept for the next time.</summary>
        internal static (int X, int Y) MouseStep((double X, double Y) stick, ref (double X, double Y) rest)
        {
            double pushed = Math.Sqrt(stick.X * stick.X + stick.Y * stick.Y);
            const double dead = 0.18;
            if (pushed < dead)
            {
                rest = default;
                return (0, 0);
            }
            double strength = Math.Min(1, (pushed - dead) / (1 - dead));
            double speed = 1.5 + 22 * strength * strength;
            double x = stick.X / pushed * speed + rest.X, y = stick.Y / pushed * speed + rest.Y;
            (int X, int Y) step = ((int)Math.Truncate(x), (int)Math.Truncate(y));
            rest = (x - step.X, y - step.Y);
            return step;
        }

        private void ApplyMouse(CouchButtons held, (double X, double Y) stick)
        {
            if (!OperatingSystem.IsWindows())
                return;
            try
            {
                var (x, y) = MouseStep(stick, ref mouseRest);
                if (x != 0 || y != 0)
                    mouse_event(0x0001, x, y, 0, UIntPtr.Zero);
                bool down = held.HasFlag(CouchButtons.RightStick);
                if (down != mouseDown)
                {
                    mouseDown = down;
                    mouse_event(down ? 0x0002u : 0x0004u, 0, 0, 0, UIntPtr.Zero);
                }
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <summary>At each reading of the gamepads, whatever window is in front.</summary>
        private void TickMore(CouchButtons held, bool listen)
        {
            bool mouse = MouseOn(listen);
            if (mouse || mouseDown)
                ApplyMouse(mouse ? held : CouchButtons.None, mouse ? gamepad!.RightStick : default);
            bool combo = IsCombo(held);
            if (combo && !comboHeld && OperatingSystem.IsWindows() && Settings.Overlay)
            {
                if (overlay != null)
                    CloseOverlay();
                else if (!listen)
                    OpenOverlayOverGame();
                // Here after "Show SanctuaryVault": the same buttons go back to the game
                else if (GameBehind != null)
                    BackToGameBehind();
            }
            comboHeld = combo;
        }

        /// <summary>
        /// The right stick is the mouse: in the mode and over the other windows, but not while a game started from here
        /// runs or was left behind (its camera moved twice, and the stick's click shot).
        /// </summary>
        internal bool MouseOn(bool inMode) => Settings.Mouse && (inMode || (playing == null && GameBehind == null));

        /// <summary>
        /// Start and Back together: both held now, or one held now and the other a moment ago (read every 33 ms behind a
        /// game, a quick press of both is seldom seen at once).
        /// </summary>
        internal bool IsCombo(CouchButtons held)
        {
            TimeSpan now = comboClock.Elapsed;
            if (held.HasFlag(CouchButtons.Start))
                startSeen = now;
            if (held.HasFlag(CouchButtons.Back))
                backSeen = now;
            return (held.HasFlag(CouchButtons.Start) || held.HasFlag(CouchButtons.Back))
                && now - startSeen <= ComboWindow && now - backSeen <= ComboWindow;
        }

        /// <summary>The window in front is a game's: the menu over it gives it back, closes it, or shows SanctuaryVault.</summary>
        private void OpenOverlayOverGame()
        {
            try
            {
                IntPtr window = GetForegroundWindow();
                // Each press over a game is written down: the diagnostic tells why a menu did not come
                if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out uint id) == 0 || id == 0)
                {
                    Log.Info("Start + Back over a game: no window in front");
                    return;
                }
                if (id == Environment.ProcessId)
                {
                    Log.Info("Start + Back over a game: SanctuaryVault's own window is in front");
                    return;
                }
                string name, process;
                string? program = null;
                using (Process game = Process.GetProcessById((int)id))
                {
                    process = game.ProcessName;
                    try { program = game.MainModule?.FileName; }
                    catch (Exception ex) { Log.Ignored(ex); }// an administrator's program: it could not be closed from here either
                    name = string.IsNullOrWhiteSpace(game.MainWindowTitle) ? game.ProcessName : game.MainWindowTitle;
                }
                // Never the desktop itself
                if (process.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                {
                    Log.Info("Start + Back over a game: the desktop is in front");
                    return;
                }
                Log.Info($"Start + Back over a game: the menu over {process} ({name})");
                // Another program came in front of the game (a browser): named as itself, and never quit from here
                bool isGame = IsGameProgram(program);
                string title = isGame ? OverlayTitle(name) : name;
                Action? quit = isGame ? new Action(() => _ = QuitGameAsync((int)id)) : null;
                // Back to the game the strong way: a game in exclusive full screen is minimized while the menu is shown
                OpenOverlay(title, () => CouchSystem.ToFront(window), quit, () => KeepGameBehind(window, title));
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <summary>
        /// The program is a game's: in the folder of an installed game, or one of the client's emulators. Any other may
        /// hold something not saved, and is killed when it asks about it: "Quit the game" is not offered over it.
        /// </summary>
        internal static bool IsGameProgram(string? program) => program != null
            && (GameTimeTracker.IsInside(program, Antivirus.EmulatorsFolder) || InstallViewModel.Instance.InstalledGames.Any(g => GameTimeTracker.IsInside(program, g.Value)));

        /// <summary>The menu over a game names the game started from this mode, not its emulator's window ("RetroArch mGBA 0.10…").</summary>
        internal string OverlayTitle(string window) => playing?.Title is { Length: > 0 } title ? title : window;

        /// <summary>
        /// Asked to close as its own window's cross does (RetroArch writes the game's save then), killed only when it is
        /// still there a few seconds later.
        /// </summary>
        private static Task QuitGameAsync(int id) => Task.Run(() =>
        {
            try
            {
                using Process game = Process.GetProcessById(id);
                if (game.CloseMainWindow() && game.WaitForExit(6000))
                    return;
                game.Kill(entireProcessTree: true);
            }
            catch (Exception ex) { Log.Ignored(ex); }
        });

        internal CouchOverlay? Overlay => overlay;

        // The game left running by "Show SanctuaryVault": its window and its name
        private (IntPtr Window, string Title)? gameBehind;

        /// <summary>The name of the game left running behind the mode, while its window is open; null otherwise.</summary>
        internal string? GameBehind => gameBehind is { } behind && CouchSystem.Exists(behind.Window) ? behind.Title : null;

        /// <summary>"Show SanctuaryVault" over a game: the mode offers to go back to it (menu, hint, Start + Back).</summary>
        internal void KeepGameBehind(IntPtr window, string title)
        {
            gameBehind = (window, title);
            BuildMenu();
            ShowScreen(false);
        }

        internal void BackToGameBehind()
        {
            if (gameBehind is not { } behind || !CouchSystem.Exists(behind.Window))
                return;
            CloseMenu();
            try { CouchSystem.ToFront(behind.Window); }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <param name="quit">Null when what is in front is not a game: not offered.</param>
        internal void OpenOverlay(string title, Action resume, Action? quit, Action? stayHere = null)
        {
            CloseOverlay();
            void Then(Action action, bool here)
            {
                CloseOverlay();
                try { action(); }
                catch (Exception ex) { Log.Ignored(ex); }
                if (here && TopLevel.GetTopLevel(this) is Window window)
                    window.Activate();
            }
            var lines = new List<(string, Action)> { (Loc.T("Back to the game"), () => Then(resume, false)) };
            if (quit != null)
                lines.Add((Loc.T("Quit the game"), () => Then(quit, true)));
            lines.Add((Loc.T("Show SanctuaryVault"), () => Then(stayHere ?? (() => { }), true)));
            overlay = new CouchOverlay(title, lines);
            overlay.Closed += (_, _) => overlay = null;
            overlay.Show();
            overlay.Activate();
            // Windows keeps the foreground for the game (a gamepad's press is not the player's for it): taken the strong way
            if (OperatingSystem.IsWindows() && overlay.TryGetPlatformHandle()?.Handle is IntPtr handle && handle != IntPtr.Zero)
            {
                try { CouchSystem.ToFront(handle); }
                catch (Exception ex) { Log.Ignored(ex); }
            }
            repeater.Reset(CouchButtons.Start | CouchButtons.Back);
        }

        private void CloseOverlay()
        {
            CouchOverlay? open = overlay;
            overlay = null;
            open?.Close();
        }
    }
}
