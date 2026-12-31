using GameVault.Core.CloudSaves;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace GameVault.Core.Tests
{
    public class CrackAchievementsTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"gv-ach-{Guid.NewGuid():N}");
        private readonly string game;
        private readonly WindowsFolders windows;

        public CrackAchievementsTests()
        {
            game = Path.Combine(root, "game");
            Directory.CreateDirectory(game);
            windows = new WindowsFolders(Path.Combine(root, "AppData"), Path.Combine(root, "Local"), Path.Combine(root, "Public"), Path.Combine(root, "Documents"), Path.Combine(root, "ProgramData"));
        }

        public void Dispose()
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }

        private void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        [Fact]
        public void TheFormatsOfTheCracks_AreRead()
        {
            var rune = CrackAchievements.Parse("achievements.ini", "[ACH_A]\r\nAchieved=1\r\nCurProgress=0\r\nUnlockTime=1700000000\r\n[ACH_B]\r\nAchieved=0\r\n[SteamAchievements]\r\nCount=2\r\n00000=ACH_A\r\n");
            Assert.Equal(new DateTime(2023, 11, 14, 22, 13, 20, DateTimeKind.Utc), Assert.Single(rune).Value);
            var onlineFix = CrackAchievements.Parse("Achievements.ini", "[FIRST]\nachieved=true\ntimestamp=1700000000\n[SECOND]\nachieved=false\n");
            Assert.Equal("FIRST", Assert.Single(onlineFix).Key);
            var goldberg = CrackAchievements.Parse("achievements.json", """{"ACH_A": {"earned": true, "earned_time": 1700000000}, "ACH_B": {"earned": false, "earned_time": 0}, "ACH_C": {"earned": true, "earned_time": 0}}""");
            Assert.Equal(new[] { "ACH_A", "ACH_C" }, goldberg.Keys.Order());
            Assert.Null(goldberg["ACH_C"]);
            var list = CrackAchievements.Parse("achievements.json", """[{"name": "X", "achieved": 1, "unlock_time": 1700000000}, {"name": "Y", "achieved": 0}]""");
            Assert.Equal("X", Assert.Single(list).Key);
            Assert.Empty(CrackAchievements.Parse("achievements.json", "not json"));
        }

        [Fact]
        public void TheCracksList_NamesThem_AndWhatAnyCrackEarnedCounts()
        {
            Write(Path.Combine(game, "steam_appid.txt"), "1245620");
            Write(Path.Combine(game, "steam_settings", "achievements.json"), """
                [
                  {"name": "ACH_FIRST", "displayName": {"english": "First steps", "french": "Premiers pas"}, "description": "Start", "hidden": "0"},
                  {"name": "ACH_BOSS", "displayName": "Boss slain", "hidden": 1},
                  {"name": "ACH_ALL", "displayName": "Everything"}
                ]
                """);
            // A RUNE version earned the first one, then the Goldberg version the boss (and the first one later)
            Write(Path.Combine(windows.Public, "Documents", "Steam", "RUNE", "1245620", "achievements.ini"), "[ACH_FIRST]\nAchieved=1\nUnlockTime=1600000000\n");
            Write(Path.Combine(windows.AppData, "GSE Saves", "1245620", "achievements.json"), """{"ACH_FIRST": {"earned": true, "earned_time": 1700000000}, "ACH_BOSS": {"earned": true, "earned_time": 1700000100}, "ACH_SECRET": {"earned": true, "earned_time": 1700000200}}""");

            var (appId, all) = CrackAchievements.Of(game, windows)!.Value;
            Assert.Equal("1245620", appId);
            Assert.Equal(new[] { "ACH_FIRST", "ACH_BOSS", "ACH_ALL", "ACH_SECRET" }, all.Select(a => a.Name));
            var first = all[0];
            Assert.Equal("Premiers pas", first.DisplayName);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1600000000).UtcDateTime, first.EarnedAt);// the earliest
            Assert.True(all[1].Hidden);
            Assert.Null(all[2].EarnedAt);
            Assert.Equal("Secret", all[3].DisplayName);// not in the list: its name made readable
        }

        [Fact]
        public void AGameWithoutSteamId_HasNone()
        {
            Assert.Null(CrackAchievements.Of(game, windows));
            Assert.Equal("Win one game", CrackAchievements.Pretty("ACH_WIN_ONE_GAME"));
        }
    }
}
