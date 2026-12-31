using Avalonia.Headless.XUnit;
using gamevault.Helper;
using gamevault.ViewModels;
using System.Diagnostics;

namespace GameVault.UiTests
{
    /// <summary>Game mode: the listed apps closed during a game and opened again after it, the notifications kept for its end.</summary>
    public class GameModeScenarios
    {
        [AvaloniaFact]
        public async Task DuringAGame_TheListedAppIsClosed_AndComesBackAfter()
        {
            if (!OperatingSystem.IsLinux())
                return;// the stand-in app is a copy of sleep
            await TestSession.GetAsync();
            // A retro game an earlier scenario started is still "in game": the end of this one would not be seen
            GameCaptures.NoGameForTests();
            SettingsViewModel.Instance.GameMode = false;
            string app = Path.Combine(IsolatedHome.Root, "apps", "gvmodeapp");
            Directory.CreateDirectory(Path.GetDirectoryName(app)!);
            File.Copy("/bin/sleep", app, true);
            File.SetUnixFileMode(app, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using Process running = Process.Start(app, "600");
            var opened = new List<string>();
            var open = GameModeHelper.Open;
            GameModeHelper.Open = path => { lock (opened) opened.Add(path); };
            try
            {
                SettingsViewModel.Instance.GameModeApps = "gvmodeapp.exe, notrunning";
                SettingsViewModel.Instance.GameMode = true;
                Assert.False(GameModeHelper.Hold("Before", "the game"));

                GameCaptures.PcRunning(true);
                Assert.True(GameModeHelper.Hold("Download Complete", "Some Game"));
                await TestSession.WaitUntil(() => running.HasExited, TimeSpan.FromSeconds(15), "the app closed");
                // Its closing is remembered once the wait for it is over
                await Task.Delay(TimeSpan.FromSeconds(6));

                GameCaptures.PcRunning(false);
                await TestSession.WaitUntil(() => { lock (opened) return opened.Count > 0; }, TimeSpan.FromSeconds(10), "the app opened again");
                Assert.Equal(new[] { app }, opened);
                Assert.False(GameModeHelper.Hold("After", "the game"));
            }
            finally
            {
                GameCaptures.PcRunning(false);
                SettingsViewModel.Instance.GameMode = false;
                SettingsViewModel.Instance.GameModeApps = "";
                GameModeHelper.Open = open;
                if (!running.HasExited)
                    running.Kill();
            }
        }

        [AvaloniaFact]
        public async Task GameModeOff_NothingIsClosedNorHeld()
        {
            if (!OperatingSystem.IsLinux())
                return;
            await TestSession.GetAsync();
            GameCaptures.NoGameForTests();
            // On from a game started by an earlier scenario: turned off, it holds nothing more
            SettingsViewModel.Instance.GameMode = true;
            GameModeHelper.GameLaunched();
            Assert.True(GameModeHelper.Hold("Download Complete", "Earlier"));
            SettingsViewModel.Instance.GameMode = false;
            string app = Path.Combine(IsolatedHome.Root, "apps", "gvmodeoff");
            Directory.CreateDirectory(Path.GetDirectoryName(app)!);
            File.Copy("/bin/sleep", app, true);
            File.SetUnixFileMode(app, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using Process running = Process.Start(app, "600");
            try
            {
                SettingsViewModel.Instance.GameModeApps = "gvmodeoff";
                SettingsViewModel.Instance.GameMode = false;
                GameCaptures.PcRunning(true);
                Assert.False(GameModeHelper.Hold("Download Complete", "Some Game"));
                await Task.Delay(TimeSpan.FromSeconds(2));
                Assert.False(running.HasExited);
            }
            finally
            {
                GameCaptures.PcRunning(false);
                SettingsViewModel.Instance.GameModeApps = "";
                if (!running.HasExited)
                    running.Kill();
            }
        }
    }
}
