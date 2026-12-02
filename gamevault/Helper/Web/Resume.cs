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
        }

        private sealed class State
        {
            [JsonPropertyName("session")] public Session? Session { get; set; }
            [JsonPropertyName("handoff")] public Handoff? Handoff { get; set; }
        }

        /// <summary>A takeover not answered in this time: the game starts from the saves the cloud has.</summary>
        internal static TimeSpan WaitForOther = TimeSpan.FromSeconds(30);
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

        private static CancellationTokenSource? watching;
        private static Task? closing;
        private static string? handedTo;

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
        /// <param name="close">Quits it as its player would, its moment saved: done once the emulator is gone.</param>
        public static void Started(RetroGame game, Func<Task> close)
        {
            if (!SettingsViewModel.Instance.CloudSaves)
                return;
            watching?.Cancel();
            var watch = watching = new CancellationTokenSource();
            closing = null;
            handedTo = null;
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
                        if (await AskedAsync() is Handoff handoff && !watch.IsCancellationRequested)
                        {
                            Log.Info($"{game.Name}: taken over by {handoff.ToName}");
                            handedTo = handoff.ToName;
                            await AnswerAsync(handoff, "closing");
                            closing = close();
                            return;
                        }
                    }
                    catch (Exception ex) { Log.Ignored(ex); }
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
        public static async Task ClosedAsync()
        {
            watching?.Cancel();
            if (closing is Task close)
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
            string? to = handedTo;
            handedTo = null;
            closing = null;
            bool exact = false;
            try { exact = ResumesExactly(game) && !await Task.Run(() => RetroCloudSaves.Of(game).ChangedSinceSync); }
            catch (Exception ex) { Log.Ignored(ex); }
            try { await SayAsync(game, running: false, exact); }
            catch (Exception ex) { Log.Ignored(ex); }
            if (to != null)
                MainWindowViewModel.Instance.AppBarText = Loc.F("Your game goes on on {0}: it was closed here and its saves were sent.", to);
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int kill(int pid, int signal);

        /// <summary>
        /// Closed as its player would: Windows asks its window to close, elsewhere it is asked to end (SIGTERM, which
        /// RetroArch takes as its Quit). An AppImage's program may run under the process started: its children are asked
        /// too, and waited for.
        /// </summary>
        internal static async Task CloseAsync(Process process)
        {
            if (OperatingSystem.IsWindows())
            {
                if (!process.CloseMainWindow())
                    Log.Info("The game's window could not be asked to close");
                return;
            }
            var tree = new List<int> { process.Id };
            tree.AddRange(Descendants(process.Id));
            foreach (int pid in tree)
                kill(pid, 15);
            DateTime until = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < until && tree.Any(pid => Directory.Exists($"/proc/{pid}") || OperatingSystem.IsMacOS() && kill(pid, 0) == 0))
                await Task.Delay(200);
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
            var games = await MainWindowViewModel.Instance.Retro.AllGamesAsync();
            if (games.FirstOrDefault(g => g.Id == session.RomId && g.Platform.Slug == session.Platform) is not RetroGame game)
            {
                MainWindowViewModel.Instance.AppBarText = Loc.T("This game is not in the retro games of this server.");
                return null;
            }
            UserControls.RetroUserControl.OpenGame(game);
            if (game.Busy)
                return game;
            if (game.Installed)
                await RetroPlay.PlayAsync(game);
            else
                await RetroPlay.InstallAsync(game, playWhenDone: true);
            return game;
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
                    closingThere();
                }
                // Ended there, or it stopped by itself meanwhile
                if (status == "ready" || state?.Session is { Running: false })
                    return (TakeOver.Ready, null);
                if (status == "failed")
                    break;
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
