using gamevault.Helper.Platform;
using gamevault.Localization;
using gamevault.ViewModels;
using GameVault.Core;
using GameVault.Core.Library;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    /// <summary>
    /// Game mode (Settings): during a game the apps the player listed are closed and the client's notifications wait;
    /// at its end the apps come back and the notifications are shown as one. On Linux the game starts with gamemoderun if it is there.
    /// </summary>
    internal static class GameModeHelper
    {
        private static readonly object gate = new();
        private static bool active;
        private static List<(string Name, string Path)> closed = new();
        private static readonly List<(string Title, string Message)> held = new();

        /// <summary>Follows the games seen running (PC ones by the tracker's minute, retro ones at once).</summary>
        private static bool started;
        internal static void Start()
        {
            if (started)
                return;
            started = true;
            GameCaptures.InGameChanged += () =>
            {
                if (GameCaptures.InGame) Enter();
                else Leave();
            };
            // Turned off during a game: the apps come back and the notifications held are shown now
            SettingsViewModel.Instance.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SettingsViewModel.GameMode) && !SettingsViewModel.Instance.GameMode)
                    Leave();
            };
        }

        /// <summary>A PC game started from the client: on at once, not at the tracker's next minute; off again if it is never seen running.</summary>
        internal static void GameLaunched()
        {
            Enter();
            _ = Task.Delay(TimeSpan.FromMinutes(3)).ContinueWith(_ =>
            {
                if (!GameCaptures.InGame)
                    Leave();
            });
        }

        /// <summary>During a game, a notification waits for its end; false when it is to be shown now.</summary>
        internal static bool Hold(string title, string message)
        {
            lock (gate)
            {
                if (!active || !SettingsViewModel.Instance.GameMode)
                    return false;
                held.Add((title, message));
                return true;
            }
        }

        /// <summary>The game's start, with Feral GameMode in front on Linux when the setting is on and it is installed.</summary>
        internal static void WrapLaunch(ProcessStartInfo info)
        {
            if (!OperatingSystem.IsLinux() || !SettingsViewModel.Instance.GameMode)
                return;
            string? gamemoderun = PlatformInfo.FindInPath("gamemoderun");
            if (gamemoderun == null)
                return;
            info.ArgumentList.Insert(0, info.FileName);
            info.FileName = gamemoderun;
        }

        private static void Enter()
        {
            lock (gate)
            {
                if (active || !SettingsViewModel.Instance.GameMode)
                    return;
                active = true;
            }
            Log.Info("Game mode on");
            List<string> apps = GameMode.Apps(SettingsViewModel.Instance.GameModeApps);
            if (apps.Count > 0)
                _ = Task.Run(() => CloseApps(apps));
        }

        private static void Leave()
        {
            List<(string Name, string Path)> toReopen;
            List<(string Title, string Message)> waited;
            lock (gate)
            {
                if (!active)
                    return;
                active = false;
                toReopen = closed;
                closed = new();
                waited = held.ToList();
                held.Clear();
            }
            Log.Info("Game mode off");
            if (toReopen.Count > 0)
                _ = Task.Run(() => Reopen(toReopen));
            var summary = GameMode.Summary(waited, Loc.T("During your game"), n => Loc.F("and {0} more", n));
            if (summary != null)
                ToastMessageHelper.ShowAsIs(summary.Value.Title, summary.Value.Message);
        }

        private static List<GameMode.Running> Processes(IEnumerable<string> names)
        {
            var found = new List<GameMode.Running>();
            foreach (string name in names)
            {
                foreach (Process process in Process.GetProcessesByName(name))
                {
                    using (process)
                    {
                        if (process.Id == Environment.ProcessId)
                            continue;
                        string? path = null;
                        bool window = false;
                        try { path = process.MainModule?.FileName; }
                        catch (Exception ex) { Log.Ignored(ex); }
                        try { window = process.MainWindowHandle != IntPtr.Zero; }
                        catch (Exception ex) { Log.Ignored(ex); }
                        found.Add(new GameMode.Running(name, process.Id, path, window));
                    }
                }
            }
            return found;
        }

        private static async Task CloseApps(List<string> apps)
        {
            try
            {
                var toClose = GameMode.ToClose(Processes(apps), apps);
                foreach (var app in toClose)
                {
                    foreach (var running in app.Processes)
                    {
                        try
                        {
                            using Process process = Process.GetProcessById(running.Id);
                            if (OperatingSystem.IsWindows())
                            {
                                if (running.HasWindow)
                                    process.CloseMainWindow();
                            }
                            else
                            {
                                // As when the session ends: the app saves what it has to and quits
                                Terminate(running.Id);
                            }
                        }
                        catch (Exception ex) { Log.Ignored(ex); }
                    }
                }
                await Task.Delay(TimeSpan.FromSeconds(5));
                foreach (var app in toClose)
                {
                    var left = Processes(new[] { app.Name });
                    if (OperatingSystem.IsWindows() && left.Count > 0 && GameMode.MayEnd(left))
                    {
                        // Its part in the tray, which has no window to close
                        foreach (var running in left)
                        {
                            try { using Process process = Process.GetProcessById(running.Id); process.Kill(); }
                            catch (Exception ex) { Log.Ignored(ex); }
                        }
                        left.Clear();
                    }
                    if (left.Count > 0)
                    {
                        Log.Info($"Game mode: {app.Name} stays open (it asks something)");
                        continue;
                    }
                    Log.Info($"Game mode: {app.Name} closed");
                    lock (gate)
                        closed.Add((app.Name, app.Path));
                }
            }
            catch (Exception ex) { Log.Error(ex, "Game mode"); }
        }

        private static void Reopen(List<(string Name, string Path)> apps)
        {
            var runningNow = Processes(apps.Select(a => a.Name)).Select(p => p.Name);
            foreach (string path in GameMode.ToReopen(apps, runningNow))
            {
                try
                {
                    Open(path);
                    Log.Info($"Game mode: {path} opened again");
                }
                catch (Exception ex) { Log.Error(ex, $"Game mode: {path}"); }
            }
        }

        /// <summary>Opens a closed app again (the tests see it instead).</summary>
        internal static Action<string> Open = path => Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = OperatingSystem.IsWindows(),
            WorkingDirectory = Path.GetDirectoryName(path),
        })?.Dispose();

        [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
        private static extern int SendSignal(int pid, int signal);

        private static void Terminate(int pid)
        {
            const int SIGTERM = 15;
            if (SendSignal(pid, SIGTERM) != 0)
                Log.Info($"Game mode: SIGTERM to {pid} failed ({Marshal.GetLastWin32Error()})");
        }
    }
}
