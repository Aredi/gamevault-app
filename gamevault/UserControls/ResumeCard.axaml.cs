using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GameVault.Core;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.ViewModels;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    /// <summary>
    /// "Resume where you left off" above the library: the retro game played last on another of the player's devices,
    /// resumed here (downloaded first when missing), or taken over while it still runs there.
    /// </summary>
    public partial class ResumeCard : UserControl
    {
        private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(30) };
        private CancellationTokenSource? taking;

        public ResumeCard()
        {
            InitializeComponent();
            timer.Tick += async (_, _) => await Resume.RefreshAsync();
            AttachedToVisualTree += async (_, _) =>
            {
                Resume.Changed += Show;
                RetroPlay.Closed += GameClosed;
                timer.Start();
                Show();
                await Resume.RefreshAsync();
            };
            DetachedFromVisualTree += (_, _) =>
            {
                Resume.Changed -= Show;
                RetroPlay.Closed -= GameClosed;
                timer.Stop();
            };
        }

        // A game here ended: the service hears of it once its saves are sent
        private void GameClosed(RetroGame game) => _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => Resume.RefreshAsync());

        internal Resume.Session? Shown { get; private set; }

        internal void Show()
        {
            if (taking != null)
                return;
            Resume.Session? session = Resume.Offered;
            Shown = session;
            IsVisible = session != null;
            if (session == null)
                return;
            bool live = session.Running;
            bool exact = live ? session.CanHandOff && Resume.ResumesExactly(session.Platform) : session.Exact && Resume.ResumesExactly(session.Platform);
            uiLive.IsVisible = live;
            uiKicker.Text = live ? Loc.T("on another device") : Loc.T("Resume where you left off");
            uiName.Text = session.Name;
            uiInfo.Text = live
                ? Loc.F("{0} · running on {1} for {2} min", session.PlatformName, session.DeviceName, Math.Max(1, (int)(DateTimeOffset.UtcNow - session.Since).TotalMinutes))
                : Loc.F("{0} · stopped on {1} {2}", session.PlatformName, session.DeviceName, Converter.RelativeDate.FormatMoment(session.At.UtcDateTime));
            uiGo.IsVisible = !live || session.CanHandOff;
            uiGo.Content = live ? Loc.T("Continue here") : exact ? Loc.T("Resume here") : Loc.T("Resume from the last save");
            uiNote.Text = live && !session.CanHandOff ? Loc.F("Close the game on {0} to resume it here.", session.DeviceName)
                : live ? Loc.F("{0} saves the game and closes it, then it opens here. About 10 seconds.", session.DeviceName)
                : exact ? Loc.F("You start again at the exact moment you quit it on {0}.", session.DeviceName)
                : Loc.T("The exact moment does not go from one device to another for this game: you start from your last save in the game.");
            ShowCover(session);
        }

        private async void ShowCover(Resume.Session session)
        {
            uiCover.Source = null;
            try
            {
                var games = await MainWindowViewModel.Instance.Retro.AllGamesAsync();
                if (Shown == session)
                    uiCover.Source = games.FirstOrDefault(g => g.Id == session.RomId && g.Platform.Slug == session.Platform)?.CoverImage;
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        private async void Go_Click(object? sender, RoutedEventArgs e)
        {
            if (Shown is not Resume.Session session)
                return;
            if (!session.Running)
            {
                await Resume.ResumeHereAsync(session);
                return;
            }
            var cancel = taking = new CancellationTokenSource();
            uiButtons.IsVisible = false;
            uiWaiting.IsVisible = true;
            uiStep.Text = Loc.F("Asking {0} to save the game...", session.DeviceName);
            try
            {
                var (result, why) = await Resume.TakeOverAsync(session, () => Dispatcher.UIThread.Post(() => uiStep.Text = Loc.F("{0} saves the game and closes it...", session.DeviceName)), cancel.Token);
                if (result == Resume.TakeOver.Refused)
                {
                    uiNote.Text = why;
                    return;
                }
                if (result == Resume.TakeOver.NotAnswered)
                    MainWindowViewModel.Instance.AppBarText = Loc.F("{0} did not answer: the game starts from the last saves sent.", session.DeviceName);
                await Resume.ResumeHereAsync(session);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                uiNote.Text = WebExceptionHelper.TryGetServerMessage(ex);
            }
            finally
            {
                taking = null;
                uiButtons.IsVisible = true;
                uiWaiting.IsVisible = false;
                if (!cancel.IsCancellationRequested)
                    _ = Resume.RefreshAsync();
            }
        }

        private void Cancel_Click(object? sender, RoutedEventArgs e) => taking?.Cancel();

        private void Ignore_Click(object? sender, RoutedEventArgs e)
        {
            if (Shown is Resume.Session session)
                Resume.Dismiss(session);
        }
    }
}
