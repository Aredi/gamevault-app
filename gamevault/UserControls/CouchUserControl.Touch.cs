using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GameVault.Core.Couch;
using gamevault.Helper;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;

namespace gamevault.UserControls
{
    /// <summary>
    /// The living-room mode by touch (a phone, a handheld): a tap selects, a second one opens; the buttons' hints become
    /// buttons; a swipe goes to the next tab or the next game; a tap beside a menu closes it.
    /// </summary>
    public partial class CouchUserControl
    {
        /// <summary>The player touches the screen: the hints are buttons to press, without the gamepad's names. The gamepad used again gives them back.</summary>
        internal bool TouchMode { get; private set; }

        private (Point At, ulong Time)? touchStart;
        /// <summary>The lists slide to the selected game; under a finger, that slide would drag behind it.</summary>
        private readonly Dictionary<ScrollViewer, Transitions?> slides = new();

        private void InitTouch()
        {
            foreach (ScrollViewer list in new[] { uiStrip, uiGrid, uiList })
                slides[list] = list.Transitions;
            AddHandler(PointerPressedEvent, Touch_Pressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(PointerReleasedEvent, Touch_Released, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        internal void UseTouch(bool on)
        {
            if (TouchMode == on)
                return;
            TouchMode = on;
            uiHints.Classes.Set("touch", on);
            uiHints.IsVisible = on || Settings.Hints;
            ShowHints();
            if (LoginShown)
                ShowLoginSelection();
        }

        private void Touch_Pressed(object? sender, PointerPressedEventArgs e)
        {
            touchStart = null;
            if (e.Pointer.Type != PointerType.Touch)
                return;
            idle.Restart();
            foreach (ScrollViewer list in slides.Keys)
                list.Transitions = null;
            RevealTopBar();
            // The strip and the tabs slide under the finger: not a swipe
            if (!Within(e.Source, uiStrip) && !Within(e.Source, uiTabsScroll))
                touchStart = (e.GetPosition(this), e.Timestamp);
        }

        private void Touch_Released(object? sender, PointerReleasedEventArgs e)
        {
            if (e.Pointer.Type != PointerType.Touch)
                return;
            // After the tap itself: what is under the finger changes with it
            Dispatcher.UIThread.Post(() => UseTouch(true), DispatcherPriority.Background);
            if (touchStart is not var (start, time))
                return;
            touchStart = null;
            Vector moved = e.GetPosition(this) - start;
            if (Math.Abs(moved.X) >= 60 && Math.Abs(moved.X) > 2 * Math.Abs(moved.Y) && e.Timestamp - time < 700)
                Swiped(next: moved.X < 0);
        }

        /// <summary>The next tab on the list, the next game on a game's screen (as the shoulders), the next profile on the login screen.</summary>
        internal void Swiped(bool next)
        {
            if (LoginShown)
            {
                if (!PinAsked)
                    Handle(next ? CouchCommand.Right : CouchCommand.Left);
            }
            else if (!uiCurtain.IsVisible && !FullTrailerShown && !Searching && (Navigator.Screen != CouchScreen.Menu || menu == CouchMenu.Captures))
                Handle(next ? CouchCommand.NextTab : CouchCommand.PreviousTab);
        }

        private static bool Within(object? source, Visual container) => (source as Visual)?.GetSelfAndVisualAncestors().Contains(container) == true;

        /// <summary>What a button does, by its name on an Xbox gamepad ("LB RB": the second).</summary>
        internal static CouchCommand? CommandOf(string button) => button switch
        {
            "A" => CouchCommand.Accept, "B" => CouchCommand.Back, "X" => CouchCommand.View, "Y" => CouchCommand.Search,
            "LB RB" => CouchCommand.NextTab, "LT RT" => CouchCommand.NextLetter,
            "START" => CouchCommand.Menu, "BACK" => CouchCommand.Quick, "L3" => CouchCommand.Filter,
            _ => null,
        };

        /// <summary>The hints of the screen shown; by touch, without what a tap or a swipe does already.</summary>
        private void ShowHints()
        {
            string style = ButtonStyle;
            // (A pauses or opens the chosen download or capture: a tap on it only chooses it)
            bool downloads = MenuShown(CouchMenu.Downloads) || MenuShown(CouchMenu.Captures);
            Hints = screenHints.Where(h => !TouchMode || h.Label is not ("A" or "LB RB" or "LT RT") || (downloads && h.Label == "A"))
                .Select(h => h with { Label = CouchGlyphs.Label(style, h.Label), Command = CommandOf(h.Label) }).ToArray();
            uiHints.ItemsSource = Hints;
        }

        /// <summary>
        /// A finger, a mouse or a remote that points: selects, then opens what is selected; the hints, the shoulders beside
        /// the tabs and the player are buttons.
        /// </summary>
        private void Pointed(object? sender, TappedEventArgs e)
        {
            idle.Restart();
            if (MainWindowViewModel.Instance.Popup != null || DialogService.Current != null)
                return;
            // Any tap takes these away, as any button
            if (FullTrailerShown || uiCurtain.IsVisible && !LoginShown || spinning)
            {
                Handle(CouchCommand.Back);
                return;
            }
            List<object?> under = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.DataContext).ToList() ?? new();
            if (LoginShown && PinAsked)
            {
                PointedPin(e.Source);
                return;
            }
            if (LoginShown)
            {
                if (under.OfType<LoginProfile>().FirstOrDefault() is LoginProfile profile && LoginProfiles.IndexOf(profile) is >= 0 and int chosen)
                {
                    LoginSelected = chosen;
                    ShowLoginSelection();
                }
                Handle(CouchCommand.Accept);
                return;
            }
            if (under.OfType<CouchStat>().FirstOrDefault(s => s.Command != null) is { Command: CouchCommand command })
            {
                Handle(command);
                return;
            }
            bool inMenu = Navigator.Screen == CouchScreen.Menu;
            if (!inMenu && Within(e.Source, uiTabLeft))
                Handle(CouchCommand.PreviousTab);
            else if (!inMenu && Within(e.Source, uiTabRight))
                Handle(CouchCommand.NextTab);
            else if (!inMenu && !Searching && Within(e.Source, uiPlayerBox))
                Handle(CouchCommand.Menu);
            else if (inMenu && menu == CouchMenu.InstallLocation && Within(e.Source, uiPlaceAskSwitch))
                Handle(CouchCommand.Search);
            else if (MenuShown(CouchMenu.Captures) && Within(e.Source, uiCapturePlay))
                Handle(CouchCommand.Accept);
            // Beside a menu: closed (the installation's question is answered with its buttons)
            else if (inMenu && MenuPanel == uiMenuBox && Within(e.Source, uiMenu) && !Within(e.Source, uiMenuBox))
                Handle(CouchCommand.Back);
            else
                PointedAt(under.FirstOrDefault(d => d is CouchItem or CouchLine or CouchTab));
        }

        private void PointedAt(object? data)
        {
            if (data is CouchItem item && Navigator.Screen == CouchScreen.Home && Navigator.Tab < Tabs.Count && Tabs[Navigator.Tab].Items.IndexOf(item) is >= 0 and int index)
            {
                // A game found by the search: the keyboard gives its place to the game's name
                bool searched = Searching;
                if (searched)
                    CloseSearch();
                if (index == Navigator.Index && !searched)
                {
                    Handle(CouchCommand.Accept);
                    return;
                }
                CouchItem? before = Current;
                Navigator.Select(Navigator.Tab, index);
                Play(CouchSound.Move);
                ShowSelection(before);
            }
            else if (data is CouchTab tab && Navigator.Screen == CouchScreen.Home && Tabs.IndexOf(tab) is >= 0 and int to && to != Navigator.Tab)
            {
                if (Searching)
                    CloseSearch();
                Navigator.SelectTab(to);
                Play(CouchSound.Tab);
                ShowTab();
            }
            else if (data is CouchLine line && (Navigator.Screen == CouchScreen.Menu ? MenuLines : Actions).IndexOf(line) is >= 0 and int at)
            {
                Navigator.SelectLine(at);
                // A download: its own buttons, once selected (a tap on it must not pause it); a capture: shown large
                if (line is CouchDownloadLine or CouchCaptureLine)
                    ShowScreen(false);
                else
                    Handle(CouchCommand.Accept);
            }
        }
    }
}
