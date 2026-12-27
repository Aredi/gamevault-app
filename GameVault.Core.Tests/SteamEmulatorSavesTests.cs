using GameVault.Core.CloudSaves;
using GameVault.Core.Library;

namespace GameVault.Core.Tests
{
    /// <summary>Saves of cracks' Steam emulators: told by the game's files, followed in the cloud and from one crack to another.</summary>
    public class SteamEmulatorSavesTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"gv-emusaves-{Guid.NewGuid():N}");
        private string Game => Path.Combine(root, "game");
        private WindowsFolders Windows => new(Path.Combine(root, "AppData", "Roaming"), Path.Combine(root, "AppData", "Local"), Path.Combine(root, "Public"),
            Path.Combine(root, "Documents"), Path.Combine(root, "ProgramData"));
        private string Rune(string appId = "1202200") => Path.Combine(root, "Public", "Documents", "Steam", "RUNE", appId, "remote");
        private string Gse(string appId = "1202200") => Path.Combine(root, "AppData", "Roaming", "GSE Saves", appId, "remote");

        public void Dispose()
        {
            try { Directory.Delete(root, true); } catch { }
        }

        private static void Put(string folder, string path, string text = "x", DateTime? at = null)
        {
            string file = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            if (at != null)
                File.SetLastWriteTimeUtc(file, at.Value);
        }

        // A RUNE release: steam_emu.ini and .rne files next to the replaced steam_api64.dll
        private void RuneVersion(string folder)
        {
            Put(folder, "Game.exe");
            Put(folder, "Game_Data/Plugins/x86_64/steam_api64.dll");
            Put(folder, "Game_Data/Plugins/x86_64/steam_api64.rne");
            Put(folder, "Game_Data/Plugins/x86_64/steam_emu.ini", "[Settings]\r\nAppId=1202200\r\nUserName=RUNE\r\n");
        }

        // The same game with gbe_fork (Goldberg)
        private void GseVersion(string folder)
        {
            Put(folder, "Game.exe");
            Put(folder, "Game_Data/Plugins/x86_64/steam_api64.dll");
            Put(folder, "Game_Data/Plugins/x86_64/steam_settings/steam_appid.txt", "1202200\n");
            Put(folder, "Game_Data/Plugins/x86_64/steam_settings/configs.user.ini", "[user::saves]\n# local_save_path=./saves\n");
        }

        [Fact]
        public void TheList_KeptWithTheClient_IsRead_AndABadSaveFolderIsLeftOut()
        {
            Assert.True(SteamEmulatorSaves.All.Count >= 18);
            Assert.Contains(SteamEmulatorSaves.All, e => e.Id == "rune");
            // Each one is told by its files, or searches saves
            Assert.All(SteamEmulatorSaves.All, e => Assert.True(e.Markers.Count > 0 || e.Saves.Any(s => s.Contains('*'))));

            var parsed = SteamEmulatorSaves.Parse("""
                [ { "id": "a", "name": "A", "saves": [ "C:/Saves/{AppId}" ] },
                  { "id": "b", "name": "B", "saves": [ "{AppData}/B/remote" ] },
                  { "id": "c", "name": "C", "saves": [ "{AppData}/../../Windows/{AppId}" ] },
                  { "id": "d", "name": "D", "markers": [ "d.ini" ], "saves": [ "{Public}/D/{AppId}/remote" ] } ]
                """);
            Assert.Equal(new[] { "d" }, parsed.Select(e => e.Id));
        }

        [Fact]
        public void TheEmulator_IsToldByTheGamesFiles_AndTheCrackSanctuaryVaultApplied()
        {
            RuneVersion(Game);
            Assert.Equal("rune", SteamEmulatorSaves.Detect(Game)?.Id);
            Assert.Equal("1202200", SteamEmulatorSaves.AppIdOf(Game));

            string gse = Path.Combine(root, "gse");
            GseVersion(gse);
            Assert.Equal("gse", SteamEmulatorSaves.Detect(gse)?.Id);
            Assert.Equal("1202200", SteamEmulatorSaves.AppIdOf(gse));

            // The original Goldberg: steam_settings without gbe_fork's configs
            string goldberg = Path.Combine(root, "goldberg");
            Put(goldberg, "steam_settings/force_language.txt", "french");
            Assert.Equal("goldberg", SteamEmulatorSaves.Detect(goldberg)?.Id);

            // "FLT" as a word only, not in "DEFAULT"
            string other = Path.Combine(root, "other");
            Put(other, "steam_emu.ini", "Language=DEFAULT\nAppId=480\n");
            Assert.Null(SteamEmulatorSaves.Detect(other));
            Assert.Null(SteamEmulatorSaves.AppIdOf(other));

            // SanctuaryVault's kept copy of a crack is not the game's
            string kept = Path.Combine(root, "kept");
            Put(kept, "Game.exe");
            Put(kept, $"{CrackFolder.FolderName}/files/steam_api64.rne");
            Assert.Null(SteamEmulatorSaves.Detect(kept));

            // The crack applied names its group
            File.WriteAllText(Path.Combine(kept, CrackFolder.FolderName, "crack.json"), """{"Name":"CODEX","Applied":true,"Files":[]}""");
            Assert.Equal("codex", SteamEmulatorSaves.Detect(kept)?.Id);
        }

        [Fact]
        public void ANewVersion_WithAnotherCrack_GetsTheSaveOfThePreviousOne()
        {
            DateTime played = new(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);
            Put(Rune(), "slot1.sav", "rune save", played);
            GseVersion(Game);

            CarriedOverSave? carried = SteamEmulatorSaves.CarryOver(Game, Windows);

            Assert.NotNull(carried);
            Assert.Equal("rune", carried!.From.Emulator?.Id);
            Assert.Equal("gse", carried.To.Emulator.Id);
            Assert.Equal("rune save", File.ReadAllText(Path.Combine(Gse(), "slot1.sav")));
            // A copy is not a newer save, and the original stays
            Assert.Equal(played, File.GetLastWriteTimeUtc(Path.Combine(Gse(), "slot1.sav")));
            Assert.True(File.Exists(Path.Combine(Rune(), "slot1.sav")));

            // Played since with this crack: its save is never replaced
            Put(Gse(), "slot1.sav", "gse save");
            Put(Rune(), "slot1.sav", "newer rune save", played.AddDays(3));
            Assert.Null(SteamEmulatorSaves.CarryOver(Game, Windows));
            Assert.Equal("gse save", File.ReadAllText(Path.Combine(Gse(), "slot1.sav")));
        }

        [Fact]
        public void NothingIsCarriedOver_WithoutAnEmulatorOrAnotherSave()
        {
            Put(Game, "Game.exe");
            Put(Rune(), "slot1.sav");
            Assert.Null(SteamEmulatorSaves.CarryOver(Game, Windows));

            string gse = Path.Combine(root, "gse");
            GseVersion(gse);
            Assert.Null(SteamEmulatorSaves.CarryOver(gse, Windows with { Public = Path.Combine(root, "elsewhere") }));
            Assert.False(Directory.Exists(Gse()));
        }

        [Fact]
        public void TheCloudSave_HoldsTheSaveTheSameWayForEveryCrack_AndGoesWhereTheOtherCrackReads()
        {
            RuneVersion(Game);
            Put(Rune(), "slot1.sav", "rune save");
            Put(Rune(), "profiles/p1.dat", "profile");
            string backup = Path.Combine(root, "backup");

            EmulatorSaveFolder? added = SteamEmulatorSaves.AddToBackup(Game, Windows, backup);

            Assert.Equal("rune", added?.Emulator?.Id);
            Assert.True(File.Exists(Path.Combine(backup, SteamEmulatorSaves.BackupFolder, "remote", "profiles", "p1.dat")));
            Assert.True(SteamEmulatorSaves.IsIn(backup));

            // Another computer, with the Goldberg version
            string other = Path.Combine(root, "other-pc");
            GseVersion(other);
            string? written = SteamEmulatorSaves.RestoreFromBackup(backup, other, Windows);

            Assert.Equal(Gse(), written);
            Assert.Equal("rune save", File.ReadAllText(Path.Combine(Gse(), "slot1.sav")));
            Assert.Equal("profile", File.ReadAllText(Path.Combine(Gse(), "profiles", "p1.dat")));
            // Taken out: Ludusavi restores the rest of the folder
            Assert.False(Directory.Exists(Path.Combine(backup, SteamEmulatorSaves.BackupFolder)));
        }

        [Fact]
        public void ACloudSaveWithAStrangeId_WritesNothing()
        {
            GseVersion(Game);
            string backup = Path.Combine(root, "backup");
            Put(backup, $"{SteamEmulatorSaves.BackupFolder}/save.json", """{"appId":"../../evil","emulator":"rune"}""");
            Put(backup, $"{SteamEmulatorSaves.BackupFolder}/remote/slot1.sav");

            Assert.Null(SteamEmulatorSaves.RestoreFromBackup(backup, Game, Windows));
            Assert.False(Directory.Exists(Gse()));
        }

        [Fact]
        public void ASaveOfACrackNotInTheList_IsFoundByItsFolder_AndAnyOtherFolderIsLeft()
        {
            DateTime played = new(2026, 11, 2, 20, 0, 0, DateTimeKind.Utc);
            // PLAZA's folder beside RUNE's, an unknown group's folder holding "remote"
            Put(Path.Combine(root, "Public", "Documents", "Steam", "PLAZA", "1202200"), "remote/slot1.sav", "plaza save", played);
            Put(Path.Combine(root, "AppData", "Roaming", "XYZ", "1202200"), "Saves/slot1.sav", "xyz save", played.AddDays(-1));
            // A program's folder that happens to have the number: not a save
            Put(Path.Combine(root, "AppData", "Local", "SomeLauncher", "1202200"), "cache.bin", "cache", played.AddDays(1));
            GseVersion(Game);

            var found = SteamEmulatorSaves.Existing(Game, "1202200", Windows);
            Assert.Equal(new[] { "PLAZA", "XYZ" }, found.OrderBy(f => f.Label).Select(f => f.Label));

            CarriedOverSave? carried = SteamEmulatorSaves.CarryOver(Game, Windows);
            Assert.Equal("PLAZA", carried?.From.Label);
            Assert.Equal("plaza save", File.ReadAllText(Path.Combine(Gse(), "slot1.sav")));
        }

        [Fact]
        public void ACrackWithTwoFolders_GetsTheSaveInEach_AndAGroupWithoutAKnownFolderIsNamed()
        {
            Put(Rune(), "slot1.sav", "rune save");
            string codex = Path.Combine(root, "codex");
            Put(codex, "steam_api64.cdx");
            Put(codex, "steam_emu.ini", "AppId=1202200\n");

            var carried = SteamEmulatorSaves.CarryOver(codex, Windows);
            Assert.Equal(2, carried!.To.Folders.Count);
            Assert.All(carried.To.Folders, folder => Assert.Equal("rune save", File.ReadAllText(Path.Combine(folder, "slot1.sav"))));

            // TENOKE: told by its files, its folder searched only
            string tenoke = Path.Combine(root, "tenoke");
            Put(tenoke, "tenoke.ini", "[TENOKE]\nid = 1202200\n");
            Assert.Equal("TENOKE", SteamEmulatorSaves.Detect(tenoke)?.Name);
            Assert.Equal("1202200", SteamEmulatorSaves.AppIdOf(tenoke));
            Assert.Null(SteamEmulatorSaves.Target(tenoke, Windows));
            Assert.Null(SteamEmulatorSaves.CarryOver(tenoke, Windows));

            // A group's crack SanctuaryVault applied, not in the list: named by its folder
            string other = Path.Combine(root, "other");
            Put(other, "Game.exe");
            Directory.CreateDirectory(Path.Combine(other, CrackFolder.FolderName));
            File.WriteAllText(Path.Combine(other, CrackFolder.FolderName, "crack.json"), """{"Name":"FCKDRM","Applied":true,"Files":[]}""");
            Assert.Equal("FCKDRM", SteamEmulatorSaves.Detect(other)?.Name);
            File.WriteAllText(Path.Combine(other, CrackFolder.FolderName, "crack.json"), """{"Name":"Crack","Applied":true,"Files":[]}""");
            Assert.Null(SteamEmulatorSaves.Detect(other));
        }

        [Fact]
        public void TheTwoGoldbergs_AreToldByTheirLibrary()
        {
            Put(Game, "steam_api64.dll", "MZ...GSE Saves...");
            Put(Game, "steam_settings/steam_appid.txt", "1202200");
            Assert.Equal("gse", SteamEmulatorSaves.Detect(Game)?.Id);

            string goldberg = Path.Combine(root, "goldberg");
            Put(goldberg, "steam_api64.dll", "MZ...Goldberg SteamEmu Saves...");
            Assert.Equal("goldberg", SteamEmulatorSaves.Detect(goldberg)?.Id);
        }

        [Fact]
        public void ACrackWhoseFolderIsNotKnown_StartingANewGame_IsToldWhenTheGameCloses()
        {
            DateTime played = new(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);
            Put(Rune(), "slot1.sav", "rune: level 30", played);
            string tenoke = Path.Combine(root, "tenoke");
            Put(tenoke, "tenoke.ini", "id = 1202200\n");
            var before = SteamEmulatorSaves.Snapshot(tenoke, Windows);

            // While playing, TENOKE starts its own save in a folder of its own
            string fresh = Path.Combine(root, "AppData", "Roaming", "TENOKE", "1202200");
            Put(fresh, "slot1.sav", "tenoke: level 1");

            StartedOverSave? started = SteamEmulatorSaves.StartedOver(tenoke, Windows, before);
            Assert.Equal("TENOKE", started?.Fresh.Label);
            Assert.Equal("RUNE", started?.Older.Label);

            string keep = Path.Combine(root, "history", "new");
            SteamEmulatorSaves.TakeBack(started!.Fresh.Path, started.Older.Path, keep);
            Assert.Equal("rune: level 30", File.ReadAllText(Path.Combine(fresh, "slot1.sav")));
            Assert.Equal("tenoke: level 1", File.ReadAllText(Path.Combine(keep, "slot1.sav")));

            // Played on with the same crack: nothing to tell
            Assert.Null(SteamEmulatorSaves.StartedOver(tenoke, Windows, SteamEmulatorSaves.Snapshot(tenoke, Windows)));
        }

        [Fact]
        public void SavesKeptInTheGamesFolder_AreFollowedToo()
        {
            // gbe_fork told to keep the saves beside the game
            Put(Game, "steam_api64.dll");
            Put(Game, "steam_settings/steam_appid.txt", "1202200");
            Put(Game, "steam_settings/configs.user.ini", "[user::saves]\nlocal_save_path=./saves\n");
            Put(Game, "saves/1202200/remote/slot1.sav", "local save");

            EmulatorSaveTarget? target = SteamEmulatorSaves.Target(Game, Windows);
            Assert.Equal(Path.Combine(Game, "saves", "1202200", "remote"), target?.Folder);

            // A version with RUNE takes it
            string rune = Path.Combine(root, "rune");
            RuneVersion(rune);
            Put(rune, "saves/1202200/remote/slot1.sav", "local save");
            Assert.Equal("local save", File.ReadAllText(Path.Combine(SteamEmulatorSaves.CarryOver(rune, Windows)!.To.Folder, "slot1.sav")));
        }
    }
}
