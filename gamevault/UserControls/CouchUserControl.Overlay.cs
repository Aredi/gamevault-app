using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using GameVault.Core;
using GameVault.Core.Couch;
using gamevault.Helper;
using gamevault.Localization;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    /// <summary>
    /// The menu shown over a game (Start + Back, Windows): a small window always in front, moved through with the
    /// gamepad as it is read whatever window has the keyboard. A page of lines at a time.
    /// </summary>
    internal sealed class CouchOverlay : Window
    {
        private readonly TextBlock heading = Text(26, FontWeight.ExtraBold), status = Text(18, FontWeight.SemiBold), notice = Text(16, FontWeight.Normal);
        private readonly StackPanel list = new() { Spacing = 10 };
        private readonly ScrollViewer scroll;
        private Action back = () => { };

        private static TextBlock Text(double size, FontWeight weight) => new()
        {
            FontSize = size, FontWeight = weight, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };

        public CouchOverlay()
        {
            SystemDecorations = SystemDecorations.None;
            Topmost = true;
            ShowInTaskbar = false;
            CanResize = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.Parse("#0B1018"));
            status.Opacity = 0.75;
            notice.TextWrapping = TextWrapping.Wrap;
            notice.IsVisible = false;
            scroll = new ScrollViewer { Content = list, MaxHeight = 640, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Content = new Border
            {
                BorderBrush = new SolidColorBrush(Color.Parse("#40FFFFFF")), BorderThickness = new Thickness(1),
                Child = new StackPanel { Width = 580, Margin = new Thickness(34, 28), Spacing = 14, Children = { heading, status, scroll, notice } },
            };
            // Another page is taller or shorter
            SizeChanged += (_, _) => Center();
        }

        internal IReadOnlyList<CouchLine> Lines { get; private set; } = Array.Empty<CouchLine>();
        internal int Selected { get; private set; }
        internal CouchLine Current => Lines[Selected];
        /// <summary>Changes with the page shown: what comes late for one is not put on another.</summary>
        internal int Page { get; private set; }
        internal string Heading => heading.Text ?? "";
        internal string Status { get => status.Text ?? ""; set => status.Text = value; }
        /// <summary>Under the lines: what went wrong.</summary>
        internal string Notice
        {
            get => notice.Text ?? "";
            set
            {
                notice.Text = value;
                notice.IsVisible = value.Length > 0;
            }
        }

        /// <param name="previous">B: the page before, or the game.</param>
        /// <returns>The page's number.</returns>
        internal int Show(string title, IReadOnlyList<CouchLine> lines, Action previous, int select = 0)
        {
            heading.Text = title;
            Notice = "";
            Lines = lines;
            back = previous;
            list.Children.Clear();
            for (int i = 0; i < lines.Count; i++)
                list.Children.Add(Frame(lines[i], i));
            Select(select);
            return ++Page;
        }

        private Border Frame(CouchLine line, int index)
        {
            var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            TextBlock text = Text(20, FontWeight.SemiBold);
            text.Text = line.Text;
            texts.Children.Add(text);
            Control content = texts;
            if (line.HasDetail)
            {
                text.HorizontalAlignment = HorizontalAlignment.Left;
                text.TextWrapping = TextWrapping.Wrap;
                texts.Children.Add(new TextBlock { Text = line.Detail, FontSize = 15, Opacity = 0.75, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap });
                var picture = new Image { Width = 44, Height = 44, Margin = new Thickness(0, 0, 14, 0), [!IsVisibleProperty] = new Binding(nameof(CouchLine.Picture)) { Source = line, Converter = Avalonia.Data.Converters.ObjectConverters.IsNotNull } };
                picture.Bind(Image.SourceProperty, new Binding(nameof(CouchLine.Picture)) { Source = line });
                Grid.SetColumn(texts, 1);
                content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { picture, texts } };
            }
            content.Opacity = line.Opacity;
            var frame = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 12), Child = content };
            frame.PointerPressed += (_, _) => { Select(index); Accept(); };
            return frame;
        }

        private void Select(int line)
        {
            Selected = Math.Clamp(line, 0, Math.Max(0, Lines.Count - 1));
            for (int i = 0; i < list.Children.Count; i++)
                ((Border)list.Children[i]).Background = new SolidColorBrush(Color.Parse(i == Selected ? "#7C6BFF" : "#1FFFFFFF"));
            int shown = Selected;
            Dispatcher.UIThread.Post(() =>
            {
                if (shown < list.Children.Count)
                    list.Children[shown].BringIntoView();
            }, DispatcherPriority.Background);
        }

        private void Center()
        {
            try
            {
                if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen)
                    return;
                scroll.MaxHeight = Math.Max(200, screen.Bounds.Height / screen.Scaling * 0.66);
                Position = new PixelPoint(screen.Bounds.X + (screen.Bounds.Width - (int)(Bounds.Width * screen.Scaling)) / 2,
                    screen.Bounds.Y + (screen.Bounds.Height - (int)(Bounds.Height * screen.Scaling)) / 2);
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        private async void Accept()
        {
            if (Lines.Count == 0)
                return;
            int page = Page;
            try { await Current.Run(); }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                if (page == Page)
                    Notice = WebExceptionHelper.TryGetServerMessage(ex);
            }
        }

        internal void Handle(CouchCommand command)
        {
            switch (command)
            {
                case CouchCommand.Up: Select(Selected - 1); break;
                case CouchCommand.Down: Select(Selected + 1); break;
                case CouchCommand.Left when Lines.Count > 0: Current.Adjust?.Invoke(-1); break;
                case CouchCommand.Right when Lines.Count > 0: Current.Adjust?.Invoke(1); break;
                case CouchCommand.Accept: Accept(); break;
                case CouchCommand.Back: back(); break;
            }
        }
    }

    /// <summary>What the menu over a game does: the way back, the volume, a screenshot, the achievements, the messages, the end of the game.</summary>
    public partial class CouchUserControl
    {
        /// <summary>The game under the menu, and since when; null when it was not started from here.</summary>
        private (CouchItem Item, DateTime Since)? overlayGame;

        /// <summary>Takes a screenshot of the screen (the tests count them instead).</summary>
        internal static Action TakeScreenshot { get; set; } = () =>
        {
            if (OperatingSystem.IsWindows())
                ScreenCapture.Take();
        };
        /// <summary>The time a game takes to be back on the screen (from its minimized window, for an exclusive full screen) before it is taken.</summary>
        internal static TimeSpan ScreenshotAfter { get; set; } = TimeSpan.FromMilliseconds(800);

        /// <param name="quit">Null when what is in front is not a game: not offered.</param>
        /// <param name="game">The game started from here under the menu.</param>
        internal void OpenOverlay(string title, Action resume, Action? quit, Action? stayHere = null, (CouchItem Item, DateTime Since)? game = null)
        {
            CloseOverlay();
            overlayGame = game;
            var open = new CouchOverlay();
            void Then(Action action, bool here)
            {
                CloseOverlay();
                try { action(); }
                catch (Exception ex) { Log.Ignored(ex); }
                if (here && TopLevel.GetTopLevel(this) is Window window)
                    window.Activate();
            }
            void ShowMain(string? from = null)
            {
                var lines = new List<CouchLine> { Line(Loc.T("Back to the game"), () => Then(resume, false)) };
                lines.Add(new CouchLine
                {
                    Text = $"◀  {Loc.T("Volume")}  ▶", Adjust = CouchSystem.Volume,
                    Run = () => { CouchSystem.Volume(0); return Task.CompletedTask; },
                });
                if (quit != null)
                    lines.Add(new CouchLine
                    {
                        Text = Loc.T("Take a screenshot"),
                        Run = async () =>
                        {
                            Then(resume, false);
                            await Task.Delay(ScreenshotAfter);
                            await Task.Run(TakeScreenshot);
                        },
                    });
                if (game?.Item.Retro is { IsLocal: false } retro && RommAccount.IsLinked)
                    lines.Add(new CouchLine { Text = Loc.T("Achievements"), Run = () => ShowOverlayAchievementsAsync(open, retro, () => ShowMain(Loc.T("Achievements"))) });
                if (ChatService.Instance.IsAvailable)
                {
                    int unread = ChatService.Instance.TotalUnread;
                    string messages = Loc.T("Messages");
                    lines.Add(new CouchLine { Text = unread > 0 ? $"{messages} ({unread})" : messages, Run = () => ShowOverlayChatsAsync(open, () => ShowMain(messages)) });
                }
                if (quit != null)
                    lines.Add(Line(Loc.T("Quit the game"), () => Then(quit, true)));
                lines.Add(Line(Loc.T("Show SanctuaryVault"), () => Then(stayHere ?? (() => { }), true)));
                // B gives the game back, or the menu from one of its pages, on its line
                open.Show(title, lines, () => Then(resume, false), from == null ? 0 : lines.FindIndex(l => l.Text.StartsWith(from, StringComparison.Ordinal)));
            }
            ShowMain();
            overlay = open;
            ShowOverlayStatus();
            open.Closed += (_, _) =>
            {
                if (ReferenceEquals(overlay, open))
                    overlay = null;
            };
            open.Show();
            open.Activate();
            // Windows keeps the foreground for the game (a gamepad's press is not the player's for it): taken the strong way
            if (OperatingSystem.IsWindows() && open.TryGetPlatformHandle()?.Handle is IntPtr handle && handle != IntPtr.Zero)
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

        /// <summary>Twice a second: the time, and how long the game is played.</summary>
        private void ShowOverlayStatus()
        {
            if (overlay == null)
                return;
            string status = DateTime.Now.ToString("t", CultureInfo.CurrentCulture);
            if (overlayGame is var (_, since) && (int)(DateTime.UtcNow - since).TotalMinutes is > 0 and int minutes)
                status += " · " + Loc.F("Playing for {0}", Minutes(minutes));
            overlay.Status = status;
        }

        /// <summary>The achievements left to earn first: what to look for in the game.</summary>
        private async Task ShowOverlayAchievementsAsync(CouchOverlay open, RetroGame game, Action previous)
        {
            CouchLine Back() => Line(Loc.T("Back"), previous);
            string title = Loc.T("Achievements");
            int page = open.Show(title, new[] { Line(Loc.T("Loading..."), () => { }), Back() }, previous);
            IReadOnlyList<GameVault.Core.Retro.RommProgress.Achievement> achievements;
            try { achievements = await AchievementsNowAsync(game); }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                if (open.Page == page)
                    open.Show(title, new[] { Line(WebExceptionHelper.TryGetServerMessage(ex), () => { }), Back() }, previous, 1);
                return;
            }
            if (open.Page != page)
                return;
            var badges = new List<(string Url, Action<Bitmap> Show)>();
            var lines = new List<CouchLine>
            {
                new()
                {
                    Text = achievements.Count == 0 ? Loc.T("No achievement for this game") : Loc.F("{0} of {1}", achievements.Count(a => a.Earned), achievements.Count),
                    Detail = achievements.Count == 0 ? null : Loc.T("The ones you earn now are counted once the game is closed."),
                },
            };
            lines.AddRange(achievements.OrderBy(a => a.Earned).Select(a => AchievementLine(a, badges)));
            lines.Add(Back());
            open.Show(title, lines, previous);
            await RetroService.LoadBadgesAsync(badges);
        }

        /// <summary>The conversations in which something was said, those to read first.</summary>
        private async Task ShowOverlayChatsAsync(CouchOverlay open, Action previous)
        {
            void Again() => _ = ShowOverlayChatsAsync(open, previous);
            List<CouchLine> Lines()
            {
                var lines = Conversations().Where(c => c.Last != null).Take(8).Select(c => ConversationLine(c, () => ShowOverlayChatAsync(open, c.Id, Again))).ToList();
                if (lines.Count == 0)
                    lines.Add(Line(Loc.T("No message yet. Say hello!"), () => { }));
                lines.Add(Line(Loc.T("Back"), previous));
                return lines;
            }
            int page = open.Show(Loc.T("Messages"), Lines(), previous);
            if (users != null)
                return;
            // The names of the players, not read yet
            await LoadPlayersAsync();
            if (open.Page == page)
                open.Show(Loc.T("Messages"), Lines(), previous, open.Selected);
        }

        /// <summary>The last messages of a conversation, then the answers ready made: nothing is typed over a game.</summary>
        private async Task ShowOverlayChatAsync(CouchOverlay open, string id, Action previous)
        {
            int page = open.Show(ChatTitle(id), new[] { Line(Loc.T("Loading..."), () => { }), Line(Loc.T("Back"), previous) }, previous);
            List<ChatMessage> messages = await ChatService.Instance.MessagesAsync(id);
            if (open.Page != page)
                return;
            // The last one just over the answers
            var lines = messages.OrderBy(m => m.SentAt).TakeLast(4).Select(m => new CouchLine { Text = ChatPanelModel.Preview(m), Detail = SaidBy(m), Opacity = m.SenderId == ChatService.Me ? 0.75 : 1 }).ToList();
            int first = lines.Count;
            if (id != ChatService.NewsId)
                lines.AddRange(QuickReplies.Select(text => new CouchLine
                {
                    Text = text,
                    Run = async () =>
                    {
                        await ChatService.Instance.SendTextAsync(id, text);
                        await ShowOverlayChatAsync(open, id, previous);
                    },
                }));
            lines.Add(Line(Loc.T("Back"), previous));
            open.Show(ChatTitle(id), lines, previous, first);
            await ChatService.Instance.MarkReadAsync(id);
        }
    }
}
