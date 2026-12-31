using GameVault.Core;
using gamevault.Helper.Integrations;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Timers;

namespace gamevault.Helper
{

    public class GameTimeTracker
    {
        private Timer? m_Timer { get; set; }
        public async Task Start()
        {
            await SendOfflineProgess();
            await SettingsViewModel.Instance.InitIgnoreList();

            m_Timer = new Timer();
            m_Timer.AutoReset = true;
            m_Timer.Interval = 60000;
            m_Timer.Elapsed += TimerCallback;
            m_Timer.Start();
        }
        public void Stop()
        {
            m_Timer?.Stop();
        }
        private int tracking;
        private void TimerCallback(object sender, ElapsedEventArgs e)
        {
            // A slow server must not make two runs count the same minute twice
            if (System.Threading.Interlocked.Exchange(ref tracking, 1) == 1)
                return;
            Task.Run(async () =>
            {
                try { await TrackRunningGamesAsync(); }
                catch (Exception ex) { Log.Error(ex, "Play time tracking"); }
                finally { tracking = 0; }
            });
        }
        private async Task TrackRunningGamesAsync()
        {
            if (SettingsViewModel.Instance.RootDirectories.Count == 0)
                return;
            Dictionary<int, string> foundGames = InstalledFolders();
            List<int> gamesToCountUp = Running(foundGames);
            if (gamesToCountUp.Count > 0)
                GameCaptures.PcSeen(gamesToCountUp[0]);
            GameCaptures.PcRunning(gamesToCountUp.Count > 0);
            foreach (int id in gamesToCountUp)
                PlaySessions.PcMinute(id);
            // Online or not, Discord shows the game being played
            Avalonia.Threading.Dispatcher.UIThread.Post(() => DiscordHelper.Instance.SyncGameWithDiscordPresence(gamesToCountUp, foundGames));
            // The other players see what is played
            ActivityService.Instance.SetPlaying(gamesToCountUp.Count > 0 ? gamesToCountUp[0] : null);
            // The crack's achievements, while the game runs and once more when it closes
            var looked = gamesToCountUp.Concat(lastRunning.Where(id => !gamesToCountUp.Contains(id))).ToList();
            lastRunning = gamesToCountUp;
            foreach (int id in looked)
                if (foundGames.TryGetValue(id, out string? dir))
                    await PcAchievementsService.CheckAsync(id, dir, TitleOf(dir));
            if (LoginManager.Instance.IsLoggedIn())
            {
                try
                {
                    if (AnyOfflineProgressToSend())
                    {
                        await SendOfflineProgess();
                    }
                }
                catch (Exception ex) { Log.Ignored(ex); }
                // The challenge of the week first: it must hear of a game before the server has time on it
                await ChallengesService.PlayedAsync(gamesToCountUp);
                // Each minute is counted once: on the server, or offline when sending it failed
                var notSent = new List<int>();
                foreach (int gameid in gamesToCountUp)
                {
                    try
                    {
                        await WebHelper.PutAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/progresses/user/{LoginManager.Instance.GetCurrentUser().ID}/game/{gameid}/increment", string.Empty);
                    }
                    catch (Exception ex)
                    {
                        Log.Ignored(ex);
                        notSent.Add(gameid);
                    }
                }
                SaveToOfflineProgress(notSent);
                try
                {
                    await SaveGameHelper.Instance.BackupSaveGamesFromIds(gamesToCountUp);//Check which games are were closed and backup them
                }
                catch (Exception ex) { Log.Ignored(ex); }
            }
            else
            {
                SaveToOfflineProgress(gamesToCountUp);
                // Games closed while offline are remembered and their saves uploaded once back online
                try { await SaveGameHelper.Instance.BackupSaveGamesFromIds(gamesToCountUp); }
                catch (Exception ex) { Log.Ignored(ex); }
            }
        }
        private List<int> lastRunning = new();

        /// <summary>The game's title from its folder, "(12) Elden Ring".</summary>
        internal static string TitleOf(string installation)
        {
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(installation));
            int end = name.IndexOf(')');
            return (end >= 0 ? name[(end + 1)..] : name).Trim();
        }
        /// <summary>The installed games by id, in their folder.</summary>
        private static Dictionary<int, string> InstalledFolders()
        {
            var foundGames = new Dictionary<int, string>();
            foreach (DirectoryEntry dirEntry in SettingsViewModel.Instance.RootDirectories.ToList())
            {
                string installations = Path.Combine(dirEntry.Uri, "GameVault", "Installations");
                if (!Directory.Exists(installations))
                    continue;
                foreach (string dir in Directory.GetDirectories(installations))
                {
                    if (!gamevault.UserControls.InstallUserControl.IsInstallation(dir))
                        continue;
                    int id = gamevault.UserControls.InstallUserControl.GameIdOf(dir);
                    if (id != -1)
                        foundGames.TryAdd(id, dir);
                }
            }
            return foundGames;
        }

        private static List<int> Running(Dictionary<int, string> foundGames) =>
            OperatingSystem.IsWindows() ? FindRunningGamesWindows(foundGames) : FindRunningGamesLinux(foundGames);

        /// <summary>The installed PC games running now (a capture is taken: whose is it).</summary>
        internal static List<int> RunningGames() => Running(InstalledFolders());

        /// <summary>A program of the game installed in <paramref name="installation"/> is running.</summary>
        internal static bool IsRunning(int gameId, string installation)
        {
            var game = new Dictionary<int, string> { { gameId, installation } };
            return (OperatingSystem.IsWindows() ? FindRunningGamesWindows(game) : FindRunningGamesLinux(game)).Count > 0;
        }
        private static List<int> FindRunningGamesWindows(Dictionary<int, string> foundGames)
        {
            List<int> gamesToCountUp = new List<int>();
            var processes = Process.GetProcesses().Where(x => x.MainWindowHandle != IntPtr.Zero).ToArray();
            // The executable names of each game, read once per minute and only if a process hides its path
            Dictionary<int, HashSet<string>>? executableNames = null;
            HashSet<string> ExecutablesOf(KeyValuePair<int, string> game)
            {
                executableNames ??= new Dictionary<int, HashSet<string>>();
                if (!executableNames.TryGetValue(game.Key, out HashSet<string>? names))
                {
                    try
                    {
                        names = Directory.GetFiles(game.Value, "*.EXE", new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true })
                            .Select(Path.GetFileNameWithoutExtension).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
                    }
                    catch (Exception ex) { Log.Ignored(ex); names = new HashSet<string>(); }
                    executableNames[game.Key] = names;
                }
                return names;
            }
            foreach (Process process in processes)
            {
                string? path = null;
                try { path = process.MainModule?.FileName; }
                catch { }// processes of an administrator, anti-cheats: only their name can be read
                foreach (var game in foundGames)
                {
                    if (gamesToCountUp.Contains(game.Key))
                        continue;
                    bool belongs = path != null
                        ? IsInside(path, game.Value)
                        : ExecutablesOf(game).Contains(process.ProcessName);
                    if (belongs && !ContainsValueFromIgnoreList(path != null ? Path.GetFileNameWithoutExtension(path) : process.ProcessName))
                        gamesToCountUp.Add(game.Key);
                }
            }
            return gamesToCountUp;
        }

        /// <summary>
        /// Linux has no window handles to look at, and games under Wine/Proton run as wine-preloader.
        /// A process belongs to a game if its executable, its working directory or one of its arguments
        /// (Wine passes the .exe, possibly as a Z:\ path) is inside the installation directory.
        /// </summary>
        private static List<int> FindRunningGamesLinux(Dictionary<int, string> foundGames)
        {
            List<int> gamesToCountUp = new List<int>();
            int ownPid = Environment.ProcessId;
            foreach (string procDir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(procDir), out int pid) || pid == ownPid)
                    continue;
                try
                {
                    var candidates = new List<string>();
                    string? exe = ReadLink(Path.Combine(procDir, "exe"));
                    if (exe != null) candidates.Add(exe);
                    string cmdline = File.ReadAllText(Path.Combine(procDir, "cmdline"));
                    candidates.AddRange(cmdline.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(NormalizeWinePath));
                    string? cwd = ReadLink(Path.Combine(procDir, "cwd"));
                    if (cwd != null) candidates.Add(cwd + "/");

                    foreach (var game in foundGames)
                    {
                        if (gamesToCountUp.Contains(game.Key))
                            continue;
                        string installDir = game.Value.TrimEnd('/') + "/";
                        string? match = candidates.FirstOrDefault(c => c.StartsWith(installDir, StringComparison.Ordinal));
                        if (match != null && !ContainsValueFromIgnoreList(Path.GetFileNameWithoutExtension(match.TrimEnd('/'))))
                        {
                            gamesToCountUp.Add(game.Key);
                        }
                    }
                }
                catch
                {
                    // Processes of other users or ones that just exited can't be read.
                }
            }
            return gamesToCountUp;
        }

        private static string? ReadLink(string path)
        {
            try
            {
                return new FileInfo(path).LinkTarget;
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizeWinePath(string arg)
        {
            // Wine maps the Linux root to Z:
            if (arg.Length > 2 && (arg[0] == 'Z' || arg[0] == 'z') && arg[1] == ':')
                return arg.Substring(2).Replace('\\', '/');
            return arg;
        }

        /// <summary>Sends the play time recorded offline right away (instead of at the next minute).</summary>
        public void SyncNow()
        {
            Task.Run(async () =>
            {
                try
                {
                    if (LoginManager.Instance.IsLoggedIn() && AnyOfflineProgressToSend())
                        await SendOfflineProgess();
                }
                catch (Exception ex) { Log.Ignored(ex); }
            });
        }
        private bool AnyOfflineProgressToSend()
        {
            try
            {
                return new FileInfo(LoginManager.Instance.GetUserProfile().OfflineProgress).Length > 0;
            }
            catch
            {
                return false;
            }
        }
        private void SaveToOfflineProgress(List<int> progress)
        {
            foreach (int gameid in progress)
            {
                try
                {
                    string timeString = Preferences.Get(gameid.ToString(), LoginManager.Instance.GetUserProfile().OfflineProgress, true);
                    int result = int.TryParse(timeString, out result) ? result : 0;
                    result++;
                    Preferences.Set(gameid.ToString(), result, LoginManager.Instance.GetUserProfile().OfflineProgress, true);
                }
                catch (Exception ignored) { Log.Ignored(ignored); }
            }
        }
        private readonly System.Threading.SemaphoreSlim sendingOffline = new(1, 1);
        private async Task SendOfflineProgess()
        {
            if (!LoginManager.Instance.IsLoggedIn())
                return;
            // The minute timer and the return online may both send: each time is counted once
            await sendingOffline.WaitAsync();
            try
            {
                foreach (string key in GetAllOfflineCacheKeys())
                {
                    try
                    {
                        string value = Preferences.Get(key, LoginManager.Instance.GetUserProfile().OfflineProgress, true);
                        int.Parse(value);
                        await WebHelper.PutAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/progresses/user/{LoginManager.Instance.GetCurrentUser().ID}/game/{key}/increment/{value}", string.Empty);
                        Preferences.DeleteKey(key, LoginManager.Instance.GetUserProfile().OfflineProgress);
                    }
                    catch (Exception ignored) { Log.Ignored(ignored); }
                }
            }
            finally
            {
                sendingOffline.Release();
            }
        }
        /// <summary>
        /// A program of the game's folder: its path starts with the folder, whatever the case on Windows and macOS
        /// ("c:\test" set in the settings, "C:\test\..." run), and not a folder of the same name with more after it.
        /// </summary>
        internal static bool IsInside(string program, string folder) =>
            program.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        private string[] GetAllOfflineCacheKeys()
        {
            if (File.Exists(LoginManager.Instance.GetUserProfile().OfflineProgress))
            {
                List<string> keys = new List<string>();
                foreach (string line in File.ReadAllLines(LoginManager.Instance.GetUserProfile().OfflineProgress))
                {
                    try
                    {
                        string gameId = line.Substring(0, line.IndexOf('='));
                        int id = int.Parse(gameId);
                        keys.Add(gameId);
                    }
                    catch (Exception ignored) { Log.Ignored(ignored); }
                }
                return keys.ToArray();
            }
            return new string[0];
        }
        private static bool ContainsValueFromIgnoreList(string value)
        {
            // An empty name would match every entry
            if (string.IsNullOrWhiteSpace(value))
                return false;
            return SettingsViewModel.Instance.IgnoreList?.Any(x => x.Contains(value, StringComparison.OrdinalIgnoreCase)) == true;
        }
    }
}
