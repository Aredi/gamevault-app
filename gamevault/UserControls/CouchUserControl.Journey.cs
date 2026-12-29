using Avalonia.Media.Imaging;
using GameVault.Core;
using GameVault.Core.Captures;
using GameVault.Core.Library;
using gamevault.Converter;
using gamevault.Helper;
using gamevault.Helper.Platform;
using gamevault.Localization;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    /// <summary>A capture among a game's: its picture small under the one shown.</summary>
    internal sealed class CouchCaptureLine : CouchLine
    {
        public required Capture Capture { get; init; }
        /// <summary>A video, an HDR image: opened by the system's own viewer.</summary>
        public bool OpensOutside => !CaptureFiles.IsShownImage(Capture.Path);
    }

    /// <summary>What was lived in a game: its captures on the whole screen, and its story (sessions, achievements, captures, saves).</summary>
    public partial class CouchUserControl
    {
        private static string KeyOf(CouchItem item) => item.Retro != null ? GameCaptures.RetroKey(item.Retro) : GameCaptures.PcKey(item.Pc!.ID);

        private static string TimeOf(DateTime at) => at.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);

        /// <summary>An action known a moment after the game's screen: last, the line under the player's finger does not change.</summary>
        private void AddAction(CouchLine line)
        {
            Actions = Actions.Append(line).ToList();
            Navigator.ActionCount = Actions.Count;
            uiActions.ItemsSource = Actions;
            ShowScreen(false);
        }

        /// <summary>The captures and the story of the game whose screen is shown, among its actions when it has some.</summary>
        private async Task ShowPastAsync(CouchItem item, int generation)
        {
            try
            {
                string key = KeyOf(item);
                var (captures, sessions) = await Task.Run(() => (GameCaptures.Of(key), PlaySessions.Of(key)));
                if (generation != detailGeneration)
                    return;
                if (captures.Count > 0)
                    AddAction(Line(Loc.F("Captures ({0})", captures.Count), () => OpenCaptures(captures, null)));
                if (captures.Count > 0 || sessions.Count > 0 || MinutesOf(item) > 0)
                    AddAction(new CouchLine { Text = Loc.T("My journey"), Run = () => OpenJourneyAsync(item, captures, sessions) });
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <summary>A picture read small enough for its place; null when it can not be.</summary>
        private static Bitmap? PictureOfFile(string? file, int width)
        {
            if (file == null)
                return null;
            try
            {
                using System.IO.FileStream stream = System.IO.File.OpenRead(file);
                return Bitmap.DecodeToWidth(stream, width);
            }
            catch (Exception ex) { Log.Ignored(ex); return null; }
        }

        /// <summary>The pictures of these lines, one after the other.</summary>
        private static async Task LoadPicturesAsync(IReadOnlyList<(CouchLine Line, string File)> lines, int width)
        {
            foreach (var (line, file) in lines)
                line.Picture = await Task.Run(() => PictureOfFile(file, width));
        }

        // --- The captures ---

        /// <summary>The newest ones: an old game's hundreds are in their folder.</summary>
        private const int MostCaptures = 60;
        private List<CouchCaptureLine> captureLines = new();
        /// <summary>The line of the journey the captures were opened from; null: from the game's screen.</summary>
        private int? captureFrom;
        private string? captureShown;

        private void OpenCaptures(IReadOnlyList<Capture> captures, string? path)
        {
            captureFrom = MenuShown(CouchMenu.Journey) ? Navigator.MenuLine : null;
            captureLines = captures.Take(MostCaptures).Select(capture => new CouchCaptureLine
            {
                Capture = capture,
                Run = () =>
                {
                    if (!CaptureFiles.IsShownImage(capture.Path))
                        PlatformInfo.OpenFile(capture.Path);
                    return Task.CompletedTask;
                },
            }).ToList();
            ShowMenu(CouchMenu.Captures);
            Navigator.SelectLine(Math.Max(0, captureLines.FindIndex(l => l.Capture.Path == path)));
            ShowScreen(false);
            _ = LoadPicturesAsync(captureLines.Where(l => !l.OpensOutside).Select(l => ((CouchLine)l, l.Capture.Path)).ToList(), 320);
        }

        /// <summary>B: where the captures were opened from.</summary>
        private void LeaveCaptures()
        {
            if (captureFrom is not int line)
            {
                CloseMenu();
                return;
            }
            ShowMenu(CouchMenu.Journey);
            Navigator.SelectLine(line);
            ShowScreen(false);
        }

        internal string CaptureText => uiCaptureText.Text ?? "";

        /// <summary>The chosen capture on the whole screen: its small picture at once, the large one when it is read.</summary>
        private async Task ShowCaptureAsync()
        {
            if (!MenuShown(CouchMenu.Captures) || Navigator.MenuLine >= captureLines.Count)
            {
                captureShown = null;
                uiCaptureShown.Source = null;
                return;
            }
            CouchCaptureLine line = captureLines[Navigator.MenuLine];
            string path = line.Capture.Path;
            if (path == captureShown)
                return;
            captureShown = path;
            uiCaptureText.Text = $"{Navigator.MenuLine + 1} / {captureLines.Count} · {RelativeDate.Format(line.Capture.Taken)} · {TimeOf(line.Capture.Taken)}";
            uiCapturePlay.IsVisible = line.OpensOutside;
            uiCaptureShown.Source = line.Picture;
            if (line.OpensOutside)
                return;
            Bitmap? large = await Task.Run(() => PictureOfFile(path, 1920));
            if (captureShown == path && large != null)
                uiCaptureShown.Source = large;
        }

        /// <summary>A capture drawn among all the games', for the screensaver; a game when there is none.</summary>
        private async Task ShowSaverCaptureAsync(Random? random)
        {
            int generation = curtainGeneration;
            Capture? drawnCapture = null;
            Bitmap? picture = null;
            try
            {
                (drawnCapture, picture) = await Task.Run(() =>
                {
                    var shots = GameCaptures.All().Where(c => CaptureFiles.IsShownImage(c.Path)).ToList();
                    if (shots.Count == 0)
                        return ((Capture?)null, (Bitmap?)null);
                    Capture shot = shots[(random ?? Random.Shared).Next(shots.Count)];
                    return (shot, PictureOfFile(shot.Path, 1920));
                });
            }
            catch (Exception ex) { Log.Ignored(ex); }
            // Taken away meanwhile
            if (curtain != Curtain.Saver || generation != curtainGeneration)
                return;
            if (drawnCapture == null || picture == null)
            {
                ShowSaverItem(random);
                return;
            }
            ShowCurtain(Curtain.Saver, null, all.FirstOrDefault(i => KeyOf(i) == drawnCapture.Game)?.Title ?? "", RelativeDate.Format(drawnCapture.Taken));
            uiCurtainRetro.Source = picture;
            uiCurtainRetro.IsVisible = true;
        }

        // --- The journey ---

        private List<JourneyStep> journey = new();
        private IReadOnlyList<Capture> journeyCaptures = Array.Empty<Capture>();
        /// <summary>The minutes of the sessions kept here.</summary>
        private int journeyMinutes;

        private async Task OpenJourneyAsync(CouchItem item, IReadOnlyList<Capture> captures, IReadOnlyList<PlaySession> sessions)
        {
            journeyCaptures = captures.Take(MostCaptures).ToList();
            journeyMinutes = sessions.Sum(s => s.Minutes);
            var here = sessions.Select(s => new JourneyStep(JourneyKind.Session, s.End, Loc.F("Played for {0}", Minutes(s.Minutes)), $"{TimeOf(s.Start)} – {TimeOf(s.End)}"))
                .Concat(journeyCaptures.Select(c => new JourneyStep(JourneyKind.Capture, c.Taken, c.IsVideo ? Loc.T("Video") : Loc.T("Screenshot"), TimeOf(c.Taken), c.Path))).ToList();
            var mine = journey = GameJourney.Of(here);
            ShowMenu(CouchMenu.Journey);
            // The achievements and the saves come from the servers
            var there = await StepsOfServersAsync(item);
            if (there.Count == 0 || !ReferenceEquals(mine, journey))
                return;
            journey = GameJourney.Of(here.Concat(there));
            if (MenuShown(CouchMenu.Journey))
                RebuildMenu();
        }

        private async Task<List<JourneyStep>> StepsOfServersAsync(CouchItem item)
        {
            var steps = new List<JourneyStep>();
            void Saved(long at, long size) => steps.Add(new JourneyStep(JourneyKind.Save, DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime, Loc.T("Save sent to the cloud"),
                string.Join(" · ", new[] { TimeOf(DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime), size > 0 ? GameSizeConverter.Text(size) : "" }.Where(t => t.Length > 0))));
            try
            {
                if (item.Pc != null)
                    foreach (SaveVersion save in await SaveHistoryService.ListAsync(item.Pc.ID) ?? new())
                        Saved(save.SavedAt, save.Size);
                else if (!item.Retro!.IsLocal)
                    foreach (var save in await RetroCloudSaves.HistoryAsync(item.Retro) ?? new())
                        Saved(save.SavedAt, save.Size);
            }
            catch (Exception ex) { Log.Ignored(ex); }// offline: the rest is told
            try
            {
                if (item.Retro is { IsLocal: false } retro && RommAccount.IsLinked)
                    foreach (var a in (await AchievementsNowAsync(retro)).Where(a => a.Earned && a.EarnedAt != null))
                        steps.Add(new JourneyStep(JourneyKind.Achievement, a.EarnedAt!.Value, a.Title, $"{Loc.T("Achievement earned")} · {Loc.F("{0} pts", a.Points)}", a.Badge));
            }
            catch (Exception ex) { Log.Ignored(ex); }
            return steps;
        }

        private List<CouchLine> JourneyLines()
        {
            int total = Current is { IsTile: false } item ? MinutesOf(item) : 0;
            var lines = new List<CouchLine> { Line(total > 0 ? Loc.F("{0} in all", Minutes(total)) : Loc.T("Not played yet"), () => { }) };
            var badges = new List<(string Url, Action<Bitmap> Show)>();
            var pictures = new List<(CouchLine Line, string File)>();
            foreach (JourneyStep step in journey)
            {
                var line = new CouchLine
                {
                    Text = step.Title,
                    Detail = $"{RelativeDate.Format(step.At)} · {step.Detail}",
                    Run = () =>
                    {
                        if (step.Kind == JourneyKind.Capture)
                            OpenCaptures(journeyCaptures, step.Picture);
                        return Task.CompletedTask;
                    },
                };
                lines.Add(line);
                if (step.Picture is not string picture)
                    continue;
                if (step.Kind == JourneyKind.Achievement)
                    badges.Add((picture, badge => line.Picture = badge));
                else if (CaptureFiles.IsShownImage(picture))
                    pictures.Add((line, picture));
            }
            // What the journal does not know; a few minutes' difference is the rounding
            if (total - journeyMinutes > 5)
                lines.Add(Line(Loc.F("{0} played earlier, or on another device", Minutes(total - journeyMinutes)), () => { }));
            lines.Add(Line(Loc.T("Back"), CloseMenu));
            _ = RetroService.LoadBadgesAsync(badges);
            _ = LoadPicturesAsync(pictures, 160);
            return lines;
        }
    }
}
