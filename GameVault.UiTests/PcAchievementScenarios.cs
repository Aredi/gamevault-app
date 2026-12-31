using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using gamevault.Helper;
using gamevault.Helper.Platform;
using gamevault.UserControls;
using System.Text.Json;

namespace GameVault.UiTests
{
    /// <summary>A cracked PC game's achievements: read from the crack's files, shown on its page with Steam's names, told when earned.</summary>
    public class PcAchievementScenarios
    {
        // The game's Windows folders: the Wine prefix's on Linux
        private static string Prefix => Path.Combine(PlatformInfo.LocalDataDirectory, "prefix");
        private static string Earned => Path.Combine(Prefix, "drive_c", "users", "steamuser", "AppData", "Roaming", "GSE Saves", "1245620", "achievements.json");

        private static void Put(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }

        /// <summary>A Goldberg crack of Elden Ring (Steam number 1245620) that lists two of the game's achievements.</summary>
        private static string Installation(int id)
        {
            string dir = Path.Combine(Path.GetTempPath(), $"gv-ach-{Guid.NewGuid():N}", $"({id}) Elden Ring");
            Put(Path.Combine(dir, "Game", "steam_settings", "steam_appid.txt"), "1245620");
            Put(Path.Combine(dir, "Game", "steam_settings", "achievements.json"), """
                [{"name": "ACH_FIRST", "displayName": {"english": "First steps", "french": "Premiers pas"}},
                 {"name": "ACH_BOSS", "displayName": "Boss slain"}]
                """);
            return dir;
        }

        private static object Steam => new
        {
            total = 4,
            achievements = new object[]
            {
                new { name = "ACH_FIRST", displayName = "Premiers pas", percent = 81.4 },
                new { name = "ACH_BOSS", displayName = "Margit vaincu", percent = 4.31 },
                new { name = "ACH_RUNE", displayName = "Grande rune", percent = 30.0 },
                new { name = "ACH_ALL", displayName = "Seigneur d'Elden", hidden = true, percent = 2.1 },
            },
        };

        private static async Task With(Func<TestSession, Task> scenario)
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            bool made = !Directory.Exists(Prefix);
            Directory.CreateDirectory(Path.Combine(Prefix, "drive_c", "users", "steamuser"));
            try { await scenario(session); }
            finally
            {
                if (made)
                    try { Directory.Delete(Prefix, true); } catch { }
                else
                    File.Delete(Earned);
                session.Server.SteamAchievements.Clear();
                session.Server.PcAchievements.Clear();
                session.Server.PcAchievementsSent.Clear();
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task TheGamesPage_ShowsTheCracksAchievements_WithSteamsNamesAndRarity_AndTheOthersCounts()
        {
            if (!OperatingSystem.IsLinux())
                return;
            await With(async session =>
            {
                string installation = Installation(9601);
                Put(Earned, """{"ACH_FIRST": {"earned": true, "earned_time": 1700000000}, "ACH_BOSS": {"earned": true, "earned_time": 1700000100}}""");
                session.Server.SteamAchievements["1245620"] = Steam;
                session.Server.PcAchievements[9601] = new object[]
                {
                    new { userId = 1, username = "Me", earned = 2, total = 4 },
                    new { userId = 2, username = "Peach", earned = 3, total = 4 },
                };
                var panel = new AchievementsPanel();
                var window = new Window { Width = 400, Height = 700, Content = panel };
                try
                {
                    window.Show();
                    await panel.LoadAsync(9601, installation);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(panel.IsVisible);
                    Assert.Equal("2 / 4", panel.FindControl<TextBlock>("uiCount")!.Text);
                    var latest = ((IEnumerable<AchievementRow>)panel.FindControl<ItemsControl>("uiLatest")!.ItemsSource!).ToList();
                    Assert.Equal(new[] { "Margit vaincu", "Premiers pas" }, latest.Select(r => r.Name));// the latest first, with Steam's names (the crack's "Boss slain" is in English)
                    Assert.Contains("4.3", latest[0].Detail.Replace(',', '.'));
                    var others = ((IEnumerable<AchievementPlayerRow>)panel.FindControl<ItemsControl>("uiOthers")!.ItemsSource!).ToList();
                    Assert.Equal("Peach", Assert.Single(others).Name);// not the player himself
                    Assert.Equal("3 / 4", others[0].Count);

                    Assert.True(session.Server.PcAchievementsSent.TryDequeue(out var sent));
                    Assert.Equal(9601, sent.Game);
                    using JsonDocument body = JsonDocument.Parse(sent.Body);
                    Assert.Equal(4, body.RootElement.GetProperty("total").GetInt32());
                    Assert.Equal(new[] { "ACH_FIRST", "ACH_BOSS" }, body.RootElement.GetProperty("earned").EnumerateArray().Select(e => e.GetProperty("name").GetString()));
                }
                finally { window.Close(); }
            });
        }

        [AvaloniaFact]
        public async Task AnAchievementEarnedWhileTheGameRuns_IsTold_ButNotTheOnesEarnedBefore()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var told = new List<string>();
            var tell = PcAchievementsService.Tell;
            PcAchievementsService.Tell = (title, message) => told.Add(message);
            try
            {
                await With(async session =>
                {
                    string installation = Installation(9602);
                    session.Server.SteamAchievements["1245620"] = Steam;
                    Put(Earned, """{"ACH_FIRST": {"earned": true, "earned_time": 1700000000}}""");
                    await PcAchievementsService.CheckAsync(9602, installation, "Elden Ring");
                    Assert.Empty(told);// the first look only remembers

                    Put(Earned, """{"ACH_FIRST": {"earned": true, "earned_time": 1700000000}, "ACH_BOSS": {"earned": true, "earned_time": 1800000000}}""");
                    await PcAchievementsService.CheckAsync(9602, installation, "Elden Ring");
                    Assert.Equal("Margit vaincu · Elden Ring", Assert.Single(told));
                    await PcAchievementsService.CheckAsync(9602, installation, "Elden Ring");
                    Assert.Single(told);// told once
                });
            }
            finally { PcAchievementsService.Tell = tell; }
        }
    }
}
