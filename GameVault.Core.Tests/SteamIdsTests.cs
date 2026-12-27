using GameVault.Core.CloudSaves;

namespace GameVault.Core.Tests
{
    /// <summary>Saves in a folder named by the Steam account: one account per player for every crack, other accounts' saves carried over.</summary>
    public class SteamIdsTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"gv-steamids-{Guid.NewGuid():N}");
        private string Game => Path.Combine(root, "game");
        private const ulong Player = 76561198012345678UL;

        public void Dispose()
        {
            try { Directory.Delete(root, true); } catch { }
        }

        private static string Put(string folder, string path, string text = "x", DateTime? at = null)
        {
            string file = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            if (at != null)
                File.SetLastWriteTimeUtc(file, at.Value);
            return file;
        }

        [Fact]
        public void APlayer_HasTheSameAccountOnAllTheirComputers_AndAnotherPlayerAnother()
        {
            ulong id = SteamIds.ForPlayer("https://gamevault.example.fr/", 12);
            Assert.Equal(id, SteamIds.ForPlayer("https://GAMEVAULT.example.fr", 12));
            Assert.NotEqual(id, SteamIds.ForPlayer("https://gamevault.example.fr", 13));
            Assert.True(SteamIds.IsSteamId(id.ToString()));
            Assert.False(SteamIds.IsSteamId("1202200"));
        }

        [Fact]
        public void EveryCrackThatCanBeTold_PlaysAsThePlayer_AndOthersAreLeft()
        {
            // CODEX / RUNE: the setting the file offers, commented
            string ini = Put(Game, "bin/steam_emu.ini", "[Settings]\r\nAppId=1202200\r\n###\r\n#AccountId=0\r\nUserName=RUNE\r\n");
            // gbe_fork
            Put(Game, "bin/steam_settings/configs.main.ini", "[main::general]\n");
            // The original Goldberg, in another folder
            Directory.CreateDirectory(Path.Combine(Game, "tools", "steam_settings"));
            // A steam_emu.ini that has no such setting
            string other = Put(Game, "other/steam_emu.ini", "[Settings]\nAppId=1\n");
            // SanctuaryVault's kept crack
            string kept = Put(Game, "gamevault-crack/files/steam_emu.ini", "#AccountId=0\n");

            var changed = SteamIds.Force(Game, Player);

            Assert.Equal(3, changed.Count);
            Assert.Contains($"\r\nAccountId={Player - SteamIds.Base}\r\nUserName=RUNE", File.ReadAllText(ini));
            Assert.Contains($"[user::general]\naccount_steamid={Player}\n", File.ReadAllText(Path.Combine(Game, "bin", "steam_settings", "configs.user.ini")));
            Assert.Equal(Player.ToString(), File.ReadAllText(Path.Combine(Game, "tools", "steam_settings", "force_steamid.txt")));
            Assert.Equal("[Settings]\nAppId=1\n", File.ReadAllText(other));
            Assert.Equal("#AccountId=0\n", File.ReadAllText(kept));
            Assert.True(SteamIds.CanForce(Game));

            // Done already: nothing changes
            Assert.Empty(SteamIds.Force(Game, Player));
        }

        [Fact]
        public void AnIniSetting_IsChangedOrAddedInItsSection()
        {
            Assert.Equal("[user::general]\r\naccount_name=x\r\naccount_steamid=5\r\n",
                SteamIds.WithSetting("[user::general]\r\naccount_name=x\r\n# account_steamid=76561197960287930\r\n", "user::general", "account_steamid", "5"));
            Assert.Equal("[user::saves]\nx=1\n[user::general]\naccount_steamid=5\n", SteamIds.WithSetting("[user::saves]\nx=1", "user::general", "account_steamid", "5"));
            Assert.Equal("[user::general]\naccount_steamid=5\nlanguage=french\n", SteamIds.WithSetting("[user::general]\nlanguage=french\n", "user::general", "account_steamid", "5"));
        }

        [Fact]
        public void TheSaveOfAnotherAccount_IsCarriedOverToThePlayers()
        {
            DateTime at = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            string documents = Path.Combine(root, "Documents", "My Games", "Game");
            string old = Put(documents, "76561197960287930/slot1.sav", "codex save", at);
            Put(documents, "76561197960000001/slot1.sav", "older", at.AddDays(-5));
            Put(documents, "settings.ini", "global");

            var copies = SteamIds.CarryOver(new[] { old, Path.Combine(documents, "76561197960000001", "slot1.sav"), Path.Combine(documents, "settings.ini") }, Player);

            var copy = Assert.Single(copies);
            Assert.Equal(Path.Combine(documents, "76561197960287930"), copy.From);
            Assert.Equal(Path.Combine(documents, Player.ToString()), copy.To);

            // The player has a save there already: kept
            string mine = Put(documents, $"{Player}/slot1.sav", "mine");
            Assert.Empty(SteamIds.CarryOver(new[] { old, mine }, Player));
        }

        [Fact]
        public void ACrackWithAnAccountOfItsOwn_StartingANewGame_IsToldWhenTheGameCloses()
        {
            DateTime at = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            string documents = Path.Combine(root, "Documents", "My Games", "Game");
            string old = Put(documents, $"{Player}/slot1.sav", "level 30", at);
            var before = SteamIds.FoldersOf(new[] { old }).Select(f => f.Path).ToHashSet();

            string fresh = Put(documents, "76561197960287930/slot1.sav", "level 1");

            var started = SteamIds.StartedOver(before, new[] { old, fresh });
            Assert.Equal(Path.Combine(documents, "76561197960287930"), started?.Fresh.Path);
            Assert.Equal(Path.Combine(documents, Player.ToString()), started?.Older.Path);
            Assert.Null(SteamIds.StartedOver(before, new[] { old }));
        }
    }
}
