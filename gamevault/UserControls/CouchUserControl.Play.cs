using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using GameVault.Core;
using GameVault.Core.Library;
using gamevault.Converter;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    /// <summary>
    /// What to play, and from where: the games' updates, the game left on another device, a retro game's save states,
    /// and "what to play tonight?".
    /// </summary>
    public partial class CouchUserControl
    {
        private bool MenuShown(CouchMenu kind) => Navigator.Screen == GameVault.Core.Couch.CouchScreen.Menu && menu == kind;

        /// <summary>The menu shown written again, on the same line.</summary>
        private void RebuildMenu()
        {
            int line = Navigator.MenuLine;
            BuildMenu();
            Navigator.SelectLine(line);
            ShowScreen(false);
        }

        // --- The updates ---

        /// <summary>The library's games installed here whose server build changed.</summary>
        private HashSet<int> updates = new();

        /// <summary>Looked for once the games are read, away from the screen's thread (a file of each installed game).</summary>
        internal async Task LookForUpdatesAsync()
        {
            var known = all.Where(i => i.Pc != null).ToDictionary(i => i.Pc!.ID, i => i.Pc!);
            var installs = InstallViewModel.Instance.InstalledGames.Where(g => g.Key != null && known.ContainsKey(g.Key.ID)).Select(g => (Game: known[g.Key.ID], Folder: g.Value)).ToList();
            HashSet<int> found;
            try { found = await Task.Run(() => installs.Where(i => InstalledGameState.HasUpdate(i.Game, i.Folder)).Select(i => i.Game.ID).ToHashSet()); }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return;
            }
            if (found.SetEquals(updates))
                return;
            updates = found;
            Reshow();
        }

        private static string UpdateText(Game game) => string.IsNullOrEmpty(game.Version) ? Loc.T("Update") : Loc.F("Update to {0}", game.Version);

        private async Task StartUpdateAsync(Game game)
        {
            // Not queued (offline, no space...): said by the client, and still offered
            if (!await MainWindowViewModel.Instance.Downloads.UpdateGame(game))
                return;
            updates.Remove(game.ID);
            Reshow();
        }

        private List<CouchLine> UpdatesLines()
        {
            var games = all.Where(i => i.Pc != null && updates.Contains(i.Pc.ID)).Select(i => i.Pc!).ToList();
            var lines = games.Select(game => new CouchLine
            {
                Text = game.Metadata?.Title ?? game.Title ?? "",
                Detail = string.Join(" · ", new[] { UpdateText(game), long.TryParse(game.Size, out long size) && size > 0 ? GameSizeConverter.Text(size) : "" }.Where(t => t.Length > 0)),
                Run = () => StartUpdateAsync(game),
            }).ToList();
            if (games.Count > 1)
                lines.Insert(0, new CouchLine
                {
                    Text = Loc.T("Update all"),
                    Run = async () =>
                    {
                        foreach (Game game in games)
                            await StartUpdateAsync(game);
                    },
                });
            if (games.Count == 0)
                lines.Add(Line(Loc.T("Your games are up to date"), () => { }));
            lines.Add(Line(Loc.T("Close"), CloseMenu));
            return lines;
        }

        // --- The game left on another device ---

        private CancellationTokenSource? takingOver;
        private string takingStep = "";
        /// <summary>The session the home's tile tells; null: no tile.</summary>
        private string? handoffShown;

        private static Resume.Session? Handoff
        {
            get
            {
                try { return Resume.Offered; }
                catch (Exception ex) { Log.Ignored(ex); return null; }
            }
        }

        private static string? HandoffKey => Handoff is { } session ? $"{session.Key}:{session.Running}" : null;

        private void HandoffChanged()
        {
            if (!IsVisible || all.Count == 0 || takingOver != null)
                return;
            if (HandoffKey != handoffShown)
                Reshow();
            else if (MenuShown(CouchMenu.Handoff))
                RebuildMenu();
        }

        private void OpenHandoff()
        {
            ShowMenu(CouchMenu.Handoff);
            // On what to do, under the game's name
            Navigator.SelectLine(1);
            ShowScreen(false);
        }

        private List<CouchLine> HandoffLines()
        {
            var lines = new List<CouchLine>();
            if (Handoff is not { } session)
                lines.Add(Line(Loc.T("No game left on another device"), () => { }));
            else
            {
                bool live = session.Running;
                bool exact = session.Exact && Resume.ResumesExactly(session.Platform);
                lines.Add(new CouchLine
                {
                    Text = session.Name,
                    Detail = live
                        ? Loc.F("{0} · running on {1} for {2} min", session.PlatformName, session.DeviceName, Math.Max(1, (int)(DateTimeOffset.UtcNow - session.Since).TotalMinutes))
                        : Loc.F("{0} · stopped on {1} {2}", session.PlatformName, session.DeviceName, RelativeDate.FormatMoment(session.At.UtcDateTime)),
                });
                if (takingOver != null)
                {
                    lines.Add(Line(takingStep, () => { }));
                    lines.Add(Line(Loc.T("Cancel"), () => takingOver?.Cancel()));
                    return lines;
                }
                lines.Add(live && !session.CanHandOff ? Line(Loc.F("Close the game on {0} to resume it here.", session.DeviceName), () => { })
                    : new CouchLine { Text = live ? Loc.T("Continue here") : exact ? Loc.T("Resume here") : Loc.T("Resume from the last save"), Run = () => ResumeAsync(session) });
                lines.Add(Line(Loc.T("Ignore"), () =>
                {
                    Resume.Dismiss(session);
                    CloseMenu();
                }));
            }
            lines.Add(Line(Loc.T("Back"), CloseMenu));
            return lines;
        }

        private async Task ResumeAsync(Resume.Session session)
        {
            if (takingOver != null)
                return;
            if (session.Running && !await TakeOverAsync(session))
                return;
            if (await Resume.FindAsync(session) is not RetroGame game)
                return;
            CloseMenu();
            OpenGame($"retro:{game.Platform.Slug}:{game.Id}");
            await Resume.PlayHereAsync(game);
        }

        /// <summary>The other device saves the game and closes it; false when it could not, or when it is called off (B).</summary>
        private async Task<bool> TakeOverAsync(Resume.Session session)
        {
            void Step(string text)
            {
                takingStep = text;
                if (MenuShown(CouchMenu.Handoff))
                    RebuildMenu();
            }
            var cancel = takingOver = new CancellationTokenSource();
            Step(Loc.F("Asking {0} to save the game...", session.DeviceName));
            try
            {
                var (result, why) = await Resume.TakeOverAsync(session, () => Dispatcher.UIThread.Post(() => Step(Loc.F("{0} saves the game and closes it...", session.DeviceName))), cancel.Token);
                if (result == Resume.TakeOver.Refused)
                {
                    MainWindowViewModel.Instance.AppBarText = why ?? "";
                    return false;
                }
                if (result == Resume.TakeOver.NotAnswered)
                    MainWindowViewModel.Instance.AppBarText = Loc.F("{0} did not answer: the game starts from the last saves sent.", session.DeviceName);
                return !cancel.IsCancellationRequested;
            }
            catch (OperationCanceledException) { return false; }
            finally
            {
                takingOver = null;
                if (MenuShown(CouchMenu.Handoff))
                    RebuildMenu();
            }
        }

        // --- A retro game's save states ---

        private sealed record ShownState(int Slot, DateTime Saved, Bitmap? Picture);
        private List<ShownState> states = new();

        /// <summary>The save states of the retro game whose screen is shown, among its actions once they are read.</summary>
        private async Task ShowStatesAsync(CouchItem item, RetroGame retro, int generation)
        {
            if (!item.Installed || StandaloneEmulator.Of(retro) != null)
                return;
            try
            {
                List<ShownState> found = await Task.Run(() => retro.RomFile is not string rom ? new List<ShownState>()
                    : RetroArchManager.Layout.SaveStates(RetroArchManager.Player, retro.Platform.System.Core, rom).Select(state => new ShownState(state.Slot, state.Saved, PictureOfState(state.Picture))).ToList());
                if (found.Count == 0 || generation != detailGeneration)
                    return;
                states = found;
                // Last: the line under the player's finger does not change
                Actions = Actions.Append(Line(Loc.F("Save states ({0})", found.Count), () => ShowMenu(CouchMenu.States))).ToList();
                Navigator.ActionCount = Actions.Count;
                uiActions.ItemsSource = Actions;
                ShowScreen(false);
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        private static Bitmap? PictureOfState(string? file)
        {
            if (file == null)
                return null;
            try
            {
                using FileStream stream = File.OpenRead(file);
                return Bitmap.DecodeToWidth(stream, 160);
            }
            catch (Exception ex) { Log.Ignored(ex); return null; }
        }

        private List<CouchLine> StatesLines()
        {
            var lines = new List<CouchLine>();
            if (Current is CouchItem { Retro: RetroGame retro } item)
                lines.AddRange(states.Select(state => new CouchLine
                {
                    Text = Loc.F("Slot {0}", state.Slot), Detail = RelativeDate.Format(state.Saved), Picture = state.Picture,
                    Run = () =>
                    {
                        CloseMenu();
                        ShowSplash(item);
                        return RetroPlay.PlayAsync(retro, state.Slot);
                    },
                }));
            lines.Add(Line(Loc.T("Back"), CloseMenu));
            return lines;
        }

        // --- What to play tonight? ---

        private TonightFilter tonight = new(true, false, true, false, null);
        /// <summary>The player's states of the library's games (completed...), once the server gave them.</summary>
        private Dictionary<int, string?> progressStates = new();
        private readonly List<string> drawn = new();

        private static DateTime? LastPlayedOf(CouchItem item) => item.Retro != null ? RetroLibrary.LastPlayedOf(item.Retro)
            : item.Pc != null && InstallViewModel.Instance.PlayRecords.TryGetValue(item.Pc.ID, out var record) ? record.LastPlayedAt : null;

        private async Task OpenTonightAsync()
        {
            // The installed ones first when there are some: they start at once
            tonight = tonight with { InstalledOnly = tonight.InstalledOnly && all.Any(i => i.Installed) };
            ShowMenu(CouchMenu.Tonight);
            try
            {
                User? me = JsonSerializer.Deserialize<User>(await WebHelper.GetAsync($"{SettingsViewModel.Instance.ServerUrl}/api/users/me"));
                progressStates = (me?.Progresses ?? Enumerable.Empty<Progress>()).Where(p => p.Game != null).GroupBy(p => p.Game!.ID).ToDictionary(g => g.Key, g => g.First().State);
            }
            catch (Exception ex) { Log.Ignored(ex); }// offline: every game counts as not finished
            if (MenuShown(CouchMenu.Tonight))
                RebuildMenu();
        }

        /// <summary>The games matching the choices, the retro ones too; their number is their place among all.</summary>
        internal List<TonightCandidate> TonightPool() => TonightPicker.Filter(all.Select((item, place) => new TonightCandidate(place, item.Installed, MinutesOf(item), LastPlayedOf(item)?.ToUniversalTime(),
            item.Pc != null ? progressStates.GetValueOrDefault(item.Pc.ID) : null, item.Pc != null ? item.Pc.Metadata?.AveragePlaytime : (int?)(item.Retro!.MainStory / 60), EntryOf(item).Genres)), tonight);

        private List<CouchLine> TonightLines()
        {
            var choices = new List<string?> { null };
            choices.AddRange(genres);
            CouchLine Choose(string text, Func<TonightFilter> next) => Line(text, () =>
            {
                tonight = next();
                RebuildMenu();
            });
            int count = TonightPool().Count;
            return new List<CouchLine>
            {
                Line(Loc.F("Draw a game ({0})", count), () => DrawTonight()),
                Choose(Loc.F("Installed only: {0}", YesNo(tonight.InstalledOnly)), () => tonight with { InstalledOnly = !tonight.InstalledOnly }),
                Choose(Loc.F("Never played only: {0}", YesNo(tonight.NeverPlayed)), () => tonight with { NeverPlayed = !tonight.NeverPlayed }),
                Choose(Loc.F("Not finished only: {0}", YesNo(tonight.NotFinished)), () => tonight with { NotFinished = !tonight.NotFinished }),
                Choose(Loc.F("Less than 10 h only: {0}", YesNo(tonight.Short)), () => tonight with { Short = !tonight.Short }),
                Choose(Loc.F("Genre: {0}", tonight.Genre ?? Loc.T("all")), () => tonight with { Genre = GameVault.Core.Couch.CouchSettings.Next(choices, tonight.Genre) }),
                Line(Loc.T("Close"), CloseMenu),
            };
        }

        /// <summary>A game drawn among them, the forgotten ones more likely, the last ones drawn left aside; the roulette stops on it.</summary>
        internal void DrawTonight(Random? random = null, bool spin = true)
        {
            // Only the games of a tab: a filter of the lists hides the others
            var pool = TonightPool().Where(c => PlaceOf(all[c.Id].Key) != null).ToList();
            var aside = drawn.TakeLast(Math.Clamp(pool.Count - 1, 0, 5)).Select(key => all.FindIndex(i => i.Key == key)).ToList();
            if (TonightPicker.Pick(pool, random ?? Random.Shared, aside, DateTime.UtcNow) is not { } pick || PlaceOf(all[pick.Id].Key) is not var (tab, index))
            {
                MainWindowViewModel.Instance.AppBarText = Loc.T("No game matches these filters.");
                return;
            }
            drawn.Add(all[pick.Id].Key);
            Reveal(tab, index, spin);
        }

        /// <summary>The tab and the place of a game: among the installed ones, else in the library or its console.</summary>
        private (int Tab, int Index)? PlaceOf(string key)
        {
            int installed = Tabs.FindIndex(t => t.Name == Loc.T("Installed games"));
            foreach (int tab in Enumerable.Range(0, Tabs.Count).OrderByDescending(t => t == installed))
                if (Tabs[tab].Items.FindIndex(i => i.Key == key) is >= 0 and int index)
                    return (tab, index);
            return null;
        }
    }
}
