using GameVault.Core;
using GameVault.Core.Retro;
using gamevault.Helper.Platform;
using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    /// <summary>
    /// "Resume on another device": the retro game played last, on which of the player's devices, offered on the others
    /// (its exact moment comes with the cloud saves: RetroArch's quick-resume state). While it runs, another device may
    /// take it over: the one playing closes it as its player would (the moment saved), sends the saves, then says it ended.
    /// </summary>
    internal static class Resume
    {
        internal sealed class Session
        {
            [JsonPropertyName("deviceId")] public string DeviceId { get; set; } = "";
            [JsonPropertyName("deviceName")] public string DeviceName { get; set; } = "";
            [JsonPropertyName("platform")] public string Platform { get; set; } = "";
            [JsonPropertyName("romId")] public int RomId { get; set; }
            [JsonPropertyName("name")] public string Name { get; set; } = "";
            [JsonPropertyName("platformName")] public string PlatformName { get; set; } = "";
            [JsonPropertyName("running")] public bool Running { get; set; }
            [JsonPropertyName("exact")] public bool Exact { get; set; }
            [JsonPropertyName("canHandOff")] public bool CanHandOff { get; set; }
            [JsonPropertyName("at")] public DateTimeOffset At { get; set; }
            [JsonPropertyName("since")] public DateTimeOffset Since { get; set; }

            /// <summary>The same game on the same device from its start: put aside once, it stays aside, running then ended.</summary>
            public string Key => $"{DeviceId}:{Platform}:{RomId}:{Since.ToUnixTimeSeconds()}";
        }

        internal sealed class Handoff
        {
            [JsonPropertyName("id")] public string Id { get; set; } = "";
            [JsonPropertyName("toDevice")] public string ToDevice { get; set; } = "";
            [JsonPropertyName("toName")] public string ToName { get; set; } = "";
            [JsonPropertyName("status")] public string Status { get; set; } = "";
            [JsonPropertyName("platform")] public string Platform { get; set; } = "";
            [JsonPropertyName("romId")] public int RomId { get; set; }
        }

        private sealed class State
        {
            [JsonPropertyName("session")] public Session? Session { get; set; }
            [JsonPropertyName("handoff")] public Handoff? Handoff { get; set; }
        }

        /// <summary>A takeover not answered in this time: the game starts from the saves the cloud has.</summary>
        internal static TimeSpan WaitForOther = TimeSpan.FromSeconds(30);
        /// <summary>Once the other device said it closes the game: the time its saves have to go (under the service's 2 minutes).</summary>
        internal static TimeSpan WaitForSaves = TimeSpan.FromSeconds(90);
        /// <summary>How often the device playing looks whether another one takes over (each minute it says it still plays).</summary>
        internal static TimeSpan LookEvery = TimeSpan.FromSeconds(5);

        private static string Service => SanctuaryService.Current.TrimEnd('/');

        /// <summary>This device's name on the others' cards.</summary>
        internal static string DeviceName => Environment.MachineName;

        /// <summary>The player's last retro game, as the service said it last.</summary>
        public static Session? Last { get; private set; }

        /// <summary>The last game changed: on the UI thread.</summary>
        public static event Action? Changed;

        /// <summary>What this device offers to resume: another device's game, not put aside here.</summary>
        public static Session? Offered => Last is { } last && last.DeviceId != RemoteInstalls.DeviceId() && Dismissed() != last.Key ? last : null;

        private static string Dismissed() => Preferences.Get(AppConfigKey.ResumeDismissed, LoginManager.Instance.GetUserProfile().UserConfigFile);

        /// <summary>"Ignore": the card goes until another game, or the same one started again.</summary>
        public static void Dismiss(Session session)
        {
            Preferences.Set(AppConfigKey.ResumeDismissed, session.Key, LoginManager.Instance.GetUserProfile().UserConfigFile);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Changed?.Invoke());
        }

        private static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

        public static async Task RefreshAsync()
        {
            if (!LoginManager.Instance.IsLoggedIn())
                return;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{Service}/retro/resume");
                using HttpResponseMessage response = await WebHelper.SendLongAsync(request, CancellationToken.None);
                // A service without it (older): nothing offered
                if (!response.IsSuccessStatusCode)
                    return;
                Last = JsonSerializer.Deserialize<State>(await response.Content.ReadAsStringAsync())?.Session;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => Changed?.Invoke());
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        #region The device playing
        /// <summary>The game's moment is saved when it is quit, and loaded back on any device: RetroArch's consoles with quick resume.</summary>
        internal static bool ResumesExactly(RetroGame game) =>
            StandaloneEmulator.Of(game) == null && RetroArchManager.QuickResume && RetroComfort.ResumeCores.Contains(game.Platform.System.Core);

        /// <summary>A console's games come back here at their exact moment (the game left on another device).</summary>
        internal static bool ResumesExactly(string platform) =>
            RetroArchManager.QuickResume && RetroSystems.All.TryGetValue(platform, out RetroSystem? system) && RetroComfort.ResumeCores.Contains(system.Core);

        /// <summary>A game running here: its watcher, and the takeover that closes it.</summary>
        private sealed class Playing
        {
            public readonly CancellationTokenSource Watch = new();
            public Task? Closing;
            public Handoff? HandedTo;
        }

        /// <summary>The games running here, by platform and RomM id (two may run at once).</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Playing> playing = new();

        private static string KeyOf(RetroGame game) => $"{game.Platform.Slug}:{game.Id}";

        private static async Task SayAsync(RetroGame game, bool running, bool exact)
        {
            var body = new
            {
                deviceId = RemoteInstalls.DeviceId(), deviceName = DeviceName, platform = game.Platform.Slug, romId = game.Id, name = game.Name,
                platformName = game.Platform.Name, running, exact, canHandOff = StandaloneEmulator.Of(game) == null,
            };
            using var request = new HttpRequestMessage(HttpMethod.Put, $"{Service}/retro/resume/me") { Content = Json(body) };
            using HttpResponseMessage _ = await WebHelper.SendLongAsync(request, CancellationToken.None);
        }

        /// <summary>A game started here (with the cloud saves on: without them nothing goes to the other devices).</summary>
        /// <param name="close">Quits it as its player would, its moment saved: done once the emulator is gone; false when it could not be closed.</param>
        public static void Started(RetroGame game, Func<Task<bool>> close)
        {
            if (!SettingsViewModel.Instance.CloudSaves)
                return;
            var mine = new Playing();
            playing.AddOrUpdate(KeyOf(game), mine, (_, before) =>
            {
                before.Watch.Cancel();
                return mine;
            });
            var watch = mine.Watch;
            _ = Task.Run(async () =>
            {
                DateTime said = DateTime.MinValue;
                while (!watch.IsCancellationRequested)
                {
                    try
                    {
                        if (DateTime.UtcNow - said >= TimeSpan.FromMinutes(1))
                        {
                            await SayAsync(game, running: true, exact: false);
                            said = DateTime.UtcNow;
                        }
                        // A takeover of another game running here is that game's
                        if (await AskedAsync() is Handoff handoff && (handoff.Platform == "" || handoff.Platform == game.Platform.Slug && handoff.RomId == game.Id)
                            && !watch.IsCancellationRequested)
                        {
                            Log.Info($"{game.Name}: taken over by {handoff.ToName}");
                            // Set before the game can end: its end waits for the close
                            var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                            mine.Closing = closed.Task;
                            mine.HandedTo = handoff;
                            bool done = false;
                            try
                            {
                                await AnswerAsync(handoff, "closing");
                                done = await close();
                            }
                            finally { closed.TrySetResult(done); }
                            if (done)
                                return;
                            // Still running here: the other device is told, this one goes on watching
                            Log.Info($"{game.Name}: could not be closed for {handoff.ToName}");
                            mine.HandedTo = null;
                            mine.Closing = null;
                            await AnswerAsync(handoff, "failed");
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Ignored(ex);
                        mine.HandedTo = null;
                        mine.Closing = null;
                    }
                    try { await Task.Delay(LookEvery, watch.Token); } catch (OperationCanceledException) { return; }
                }
            });
        }

        private static async Task<Handoff?> AskedAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{Service}/retro/resume/handoff?device={RemoteInstalls.DeviceId()}");
            using HttpResponseMessage response = await WebHelper.SendLongAsync(request, CancellationToken.None);
            return response.StatusCode == HttpStatusCode.OK ? JsonSerializer.Deserialize<Handoff>(await response.Content.ReadAsStringAsync()) : null;
        }

        private static async Task AnswerAsync(Handoff handoff, string status)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, $"{Service}/retro/resume/handoff/{handoff.Id}") { Content = Json(new { status }) };
            using HttpResponseMessage _ = await WebHelper.SendLongAsync(request, CancellationToken.None);
        }

        /// <summary>The game closed: once a takeover closed it, its emulator's last process gone too (its moment written).</summary>
        public static async Task ClosedAsync(RetroGame game)
        {
            if (!playing.TryGetValue(KeyOf(game), out Playing? mine))
                return;
            mine.Watch.Cancel();
            if (mine.Closing is Task close)
            {
                try { await close; }
                catch (Exception ex) { Log.Ignored(ex); }
            }
        }

        /// <summary>The saves sent: the other devices offer it, at its exact moment when it went with them.</summary>
        public static async Task EndedAsync(RetroGame game)
        {
            if (!SettingsViewModel.Instance.CloudSaves)
                return;
            Handoff? to = null;
            if (playing.TryGetValue(KeyOf(game), out Playing? mine) && playing.TryRemove(new(KeyOf(game), mine)))
                to = mine.HandedTo;
            bool sent = true;
            try
            {
                var saves = RetroCloudSaves.Of(game);
                sent = !await Task.Run(() => saves.HasFiles && saves.ChangedSinceSync);
            }
            catch (Exception ex) { Log.Ignored(ex); }
            // Its saves did not go: the other device is told, it would play older ones
            if (to != null && !sent)
            {
                try { await AnswerAsync(to, "failed"); }
                catch (Exception ex) { Log.Ignored(ex); }
            }
            try { await SayAsync(game, running: false, ResumesExactly(game) && sent); }
            catch (Exception ex) { Log.Ignored(ex); }
            if (to != null && sent)
                MainWindowViewModel.Instance.AppBarText = Loc.F("Your game goes on on {0}: it was closed here and its saves were sent.", to.ToName);
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int kill(int pid, int signal);

        /// <summary>
        /// Closed as its player would: Windows asks its window to close, elsewhere it is asked to end (SIGTERM, which
        /// RetroArch takes as its Quit). An AppImage's program runs under the process started: the programs under it are
        /// asked (the AppImage then ends and cleans up), the process itself only when alone; all waited for.
        /// </summary>
        /// <returns>False when it could not be asked, or still runs after the wait.</returns>
        internal static async Task<bool> CloseAsync(Process process)
        {
            // Ended already: its id may be another program's now
            if (process.HasExited)
                return true;
            if (OperatingSystem.IsWindows())
            {
                if (process.CloseMainWindow())
                    return true;
                Log.Info("The game's window could not be asked to close");
                return false;
            }
            List<int> under = Descendants(process.Id);
            foreach (int pid in under.Count > 0 ? under : new List<int> { process.Id })
                kill(pid, 15);
            DateTime until = DateTime.UtcNow.AddSeconds(20);
            bool Alive() => !process.HasExited || under.Any(pid => Directory.Exists($"/proc/{pid}") || OperatingSystem.IsMacOS() && kill(pid, 0) == 0);
            while (DateTime.UtcNow < until && Alive())
                await Task.Delay(200);
            return !Alive();
        }

        /// <summary>The processes started under it (Linux: read from /proc).</summary>
        internal static List<int> Descendants(int root)
        {
            var parents = new Dictionary<int, int>();
            if (!Directory.Exists("/proc"))
                return new();
            foreach (string dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(dir), out int pid))
                    continue;
                try
                {
                    // "pid (name) state ppid ...": the name may hold spaces and brackets
                    string stat = File.ReadAllText(Path.Combine(dir, "stat"));
                    string[] after = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                    parents[pid] = int.Parse(after[1]);
                }
                catch (Exception) { }// gone meanwhile
            }
            var found = new List<int>();
            var look = new Queue<int>(new[] { root });
            while (look.Count > 0)
            {
                int parent = look.Dequeue();
                foreach (int child in parents.Where(p => p.Value == parent).Select(p => p.Key))
                {
                    found.Add(child);
                    look.Enqueue(child);
                }
            }
            return found;
        }
        #endregion

        #region Another device
        /// <summary>The game here: its page, then played (downloaded first when missing), the cloud's saves taken first.</summary>
        public static async Task<RetroGame?> ResumeHereAsync(Session session)
        {
            if (await FindAsync(session) is not RetroGame game)
                return null;
            UserControls.RetroUserControl.OpenGame(game);
            await PlayHereAsync(game);
            return game;
        }

        /// <summary>The session's game among this server's; null, and said, when it is not there.</summary>
        internal static async Task<RetroGame?> FindAsync(Session session)
        {
            var games = await MainWindowViewModel.Instance.Retro.AllGamesAsync();
            if (games.FirstOrDefault(g => g.Id == session.RomId && g.Platform.Slug == session.Platform) is RetroGame game)
                return game;
            MainWindowViewModel.Instance.AppBarText = Loc.T("This game is not in the retro games of this server.");
            return null;
        }

        internal static async Task PlayHereAsync(RetroGame game)
        {
            if (game.Busy)
                return;
            if (game.Installed)
                await RetroPlay.PlayAsync(game);
            else
                await RetroPlay.InstallAsync(game, playWhenDone: true);
        }

        public enum TakeOver { Ready, NotAnswered, Refused }

        /// <summary>The game running on another device: asked to close it there, waited for (its moment then sent).</summary>
        /// <param name="closing">Told when the other device said it closes the game.</param>
        public static async Task<(TakeOver Result, string? Why)> TakeOverAsync(Session session, Action closingThere, CancellationToken cancel)
        {
            Handoff mine;
            using (var ask = new HttpRequestMessage(HttpMethod.Post, $"{Service}/retro/resume/handoff") { Content = Json(new { deviceId = RemoteInstalls.DeviceId(), deviceName = DeviceName }) })
            using (HttpResponseMessage asked = await WebHelper.SendLongAsync(ask, cancel))
            {
                string answer = await asked.Content.ReadAsStringAsync();
                if (!asked.IsSuccessStatusCode)
                    return (TakeOver.Refused, WebExceptionHelper.Translate(ErrorOf(answer)));
                mine = JsonSerializer.Deserialize<Handoff>(answer)!;
            }
            // Called off before the other device took it: it goes on playing there
            using CancellationTokenRegistration callOff = cancel.Register(() => _ = AnswerAsync(mine, "failed"));
            DateTime until = DateTime.UtcNow + WaitForOther;
            bool told = false;
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1500), cancel);
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{Service}/retro/resume");
                using HttpResponseMessage response = await WebHelper.SendLongAsync(request, cancel);
                if (!response.IsSuccessStatusCode)
                    continue;
                State? state = JsonSerializer.Deserialize<State>(await response.Content.ReadAsStringAsync());
                Last = state?.Session;
                string status = state?.Handoff is { } handoff && handoff.ToDevice == RemoteInstalls.DeviceId() ? handoff.Status : "";
                if (status is "closing" or "ready" && !told)
                {
                    told = true;
                    // Its saves may be slow to go: waited for longer
                    until = DateTime.UtcNow + WaitForSaves;
                    closingThere();
                }
                // Not closed there, or its saves not sent: not played here over older ones
                if (status == "failed")
                    return (TakeOver.Refused, Loc.F("{0} could not close the game and send its saves.", session.DeviceName));
                // Ended there, or it stopped by itself meanwhile
                if (status == "ready" || state?.Session is { Running: false })
                    return (TakeOver.Ready, null);
            }
            return (TakeOver.NotAnswered, null);
        }

        private static string ErrorOf(string json)
        {
            try { return JsonDocument.Parse(json).RootElement.GetProperty("error").GetString() ?? ""; }
            catch (Exception) { return json; }
        }
        #endregion
    }
}
