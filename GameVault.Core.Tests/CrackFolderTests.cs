using GameVault.Core.Library;

namespace GameVault.Core.Tests
{
    /// <summary>Crack folders of releases: found, put over the game's files where they belong, applied again, taken back.</summary>
    public class CrackFolderTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"gv-crack-{Guid.NewGuid():N}");
        private string Disc => Path.Combine(root, "disc");
        private string Game => Path.Combine(root, "game");

        public void Dispose()
        {
            try { Directory.Delete(root, true); } catch { }
        }

        private static void Put(string folder, params string[] paths)
        {
            foreach (string path in paths)
            {
                string file = Path.Combine(folder, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, (folder.Contains("disc") ? "crack:" : "game:") + path);
            }
        }

        private string Text(string path) => File.ReadAllText(Path.Combine(Game, path));

        // The bulk of a release: the crack is a small part of it
        private static void Big(string folder, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
            File.WriteAllBytes(Path.Combine(folder, path), new byte[100_000]);
        }

        // Dawn of War IV's disc: setup.exe and RUNE/DawnOfWar4/... as the game's folder
        private void DawnOfWar4()
        {
            Put(Disc, "setup.exe", "setup-1.bin", "RUNE/DawnOfWar4/DawnOfWar4.exe", "RUNE/DawnOfWar4/DawnOfWar4.rne",
                "RUNE/DawnOfWar4/DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll", "RUNE/DawnOfWar4/DawnOfWar4_Data/Plugins/x86_64/steam_api64.rne",
                "RUNE/DawnOfWar4/DawnOfWar4_Data/Plugins/x86_64/steam_emu.ini", "RUNE/rune.nfo");
            Big(Disc, "setup-1.bin");
        }

        [Fact]
        public void TheReleasesFolder_IsFound_AtTheTopOrOneFolderDown_WithAProgram()
        {
            DawnOfWar4();
            Put(Disc, "Redist/vcredist.exe", "Update/patch.exe");
            Assert.Equal("RUNE", CrackFolder.Find(Disc));

            Put(Path.Combine(root, "zip"), "Game/Crack/game.exe");
            Big(Path.Combine(root, "zip"), "Game/data.pak");
            Assert.Equal("Game/Crack", CrackFolder.Find(Path.Combine(root, "zip")));

            // A folder of that name with no program is the game's own
            Put(Path.Combine(root, "art"), "Codex/page1.png");
            Assert.Null(CrackFolder.Find(Path.Combine(root, "art")));
            Assert.True(CrackFolder.IsCrackName("Crack by FitGirl"));
            Assert.False(CrackFolder.IsCrackName("DLC"));
            // A game of that name is not a crack: its folder would be taken out of the installation
            Assert.False(CrackFolder.IsCrackName("Crackdown 2"));
            Put(Path.Combine(root, "crackdown"), "Crackdown 2/Crackdown2.exe", "Crackdown 2/data.pak");
            Assert.Null(CrackFolder.Find(Path.Combine(root, "crackdown")));
            // A game named like a crack group, alone in its archive: the game, not a crack
            Put(Path.Combine(root, "darksiders"), "Darksiders/DarksidersPC.exe");
            Big(Path.Combine(root, "darksiders"), "Darksiders/data.pak");
            Assert.Null(CrackFolder.Find(Path.Combine(root, "darksiders")));
        }

        [Fact]
        public void ACopyFailingHalfWay_StillPutsTheOriginalsBack()
        {
            DawnOfWar4();
            Put(Game, "DawnOfWar4.exe", "DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            var plan = CrackFolder.Plan(Game)!;
            // An antivirus takes the kept library while the crack goes in place
            File.Delete(Path.Combine(Game, "gamevault-crack/files/DawnOfWar4/DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll"));
            Assert.Throws<FileNotFoundException>(() => CrackFolder.Apply(Game, plan));
            Assert.Equal("crack:RUNE/DawnOfWar4/DawnOfWar4.exe", Text("DawnOfWar4.exe"));

            CrackFolder.Restore(Game);
            Assert.Equal("game:DawnOfWar4.exe", Text("DawnOfWar4.exe"));
            Assert.False(File.Exists(Path.Combine(Game, "DawnOfWar4.rne")));
        }

        [Fact]
        public void TheOriginalsBack_AfterANewInstallation_LeaveItsFiles()
        {
            DawnOfWar4();
            Put(Game, "DawnOfWar4.exe", "DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            CrackFolder.Apply(Game, CrackFolder.Plan(Game)!);
            // The game installed again (version 2), without the crack
            File.WriteAllText(Path.Combine(Game, "DawnOfWar4.exe"), "game v2");

            CrackFolder.Restore(Game);
            Assert.Equal("game v2", Text("DawnOfWar4.exe"));
            Assert.Equal("game:DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll", Text("DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll"));
        }

        [Fact]
        public void TheCracksFolders_TakeTheGamesCase()
        {
            DawnOfWar4();
            Put(Game, "DawnOfWar4.exe", "dawnofwar4_data/plugins/X86_64/steam_api64.dll");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            var plan = CrackFolder.Plan(Game)!;
            Assert.Contains(plan, file => file.Target == "dawnofwar4_data/plugins/X86_64/steam_api64.dll" && file.Replaces);
            Assert.Contains(plan, file => file.Target == "dawnofwar4_data/plugins/X86_64/steam_emu.ini");
        }

        [Fact]
        public void AnUpdateByPieces_DoesNotFetchTheKeptCrack_NorTheOriginalsItReplaced()
        {
            Put(Disc, "RUNE/Game/Game.exe", "RUNE/rune.nfo");
            Big(Disc, "Game/data.pak");
            Put(Path.Combine(Game, "Files"), "Game/Game.exe");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            CrackFolder.Apply(Game, CrackFolder.Plan(Game)!);

            var apart = CrackFolder.KeptApart(Game, new[] { "Game/Game.exe", "RUNE/Game/Game.exe", "RUNE/rune.nfo", "RUNE/Game/new.dll", "Game/data.pak" });
            Assert.Equal((Path.Combine(Game, "gamevault-crack", "originals", "Files/Game/Game.exe"), true), apart["Game/Game.exe"]);
            Assert.Equal((Path.Combine(Game, "gamevault-crack", "files", "Game/Game.exe"), false), apart["RUNE/Game/Game.exe"]);
            Assert.Equal((null, false), apart["RUNE/rune.nfo"]);
            // A file the kept crack does not have, and the game's others, come as usual
            Assert.False(apart.ContainsKey("RUNE/Game/new.dll"));
            Assert.False(apart.ContainsKey("Game/data.pak"));
        }

        [Fact]
        public void TheUpdatesPlan_LeavesTheKeptCrackAndItsOriginalsOut()
        {
            Put(Disc, "RUNE/Game/Game.exe");
            Put(Path.Combine(Game, "Files"), "Game/Game.exe");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            CrackFolder.Apply(Game, CrackFolder.Plan(Game)!);

            using var memory = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, true))
                foreach (var (name, text) in new[] { ("Game/Game.exe", "game:Game/Game.exe"), ("RUNE/Game/Game.exe", "crack:RUNE/Game/Game.exe"), ("RUNE/rune.nfo", "notes"), ("data.pak", "v2") })
                    using (var writer = new StreamWriter(zip.CreateEntry(name).Open()))
                        writer.Write(text);
            memory.Position = 0;
            using var read = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Read);
            var apart = CrackFolder.KeptApart(Game, read.Entries.Select(entry => entry.FullName));
            var plan = GameVault.Core.Downloads.ZipDelta.Plan(read, Path.Combine(Game, "Files"), new GameVault.Core.Downloads.FileSums(), apart: apart)!;

            Assert.Equal(new[] { "data.pak" }, plan.Changed.Select(entry => entry.FullName));
            Assert.Equal(new[] { "Game/Game.exe", "data.pak" }, plan.Files.Select(file => file.Path));
        }

        [Fact]
        public void DawnOfWar4_ItsFilesReplaceTheGamesWhereTheyAre_TheOthersFollow_EvenWithoutTheGamesFolderName()
        {
            DawnOfWar4();
            // The installer put the game straight into the installation folder (no "DawnOfWar4" folder)
            Put(Game, "DawnOfWar4.exe", "DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll", "Engine/Steamworks/steam_api64.dll", "gamevault-exec");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            var plan = CrackFolder.Plan(Game)!;

            Assert.Equal(new[]
            {
                ("DawnOfWar4.exe", true), ("DawnOfWar4.rne", false), ("DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll", true),
                ("DawnOfWar4_Data/Plugins/x86_64/steam_api64.rne", false), ("DawnOfWar4_Data/Plugins/x86_64/steam_emu.ini", false),
            }, plan.Select(file => (file.Target, file.Replaces)));
            CrackFolder.Apply(Game, plan);
            Assert.Equal("crack:RUNE/DawnOfWar4/DawnOfWar4.exe", Text("DawnOfWar4.exe"));
            Assert.Equal("crack:RUNE/DawnOfWar4/DawnOfWar4_Data/Plugins/x86_64/steam_emu.ini", Text("DawnOfWar4_Data/Plugins/x86_64/steam_emu.ini"));
            // The other library of the same name is not the crack's
            Assert.Equal("game:Engine/Steamworks/steam_api64.dll", Text("Engine/Steamworks/steam_api64.dll"));
            Assert.Empty(CrackFolder.Missing(Game));

            // Back to the original files, the crack's own taken away; applied again on demand
            CrackFolder.Restore(Game);
            Assert.Equal("game:DawnOfWar4.exe", Text("DawnOfWar4.exe"));
            Assert.False(File.Exists(Path.Combine(Game, "DawnOfWar4.rne")));
            Assert.True(CrackFolder.Reapply(Game));
            Assert.Equal("game:DawnOfWar4.exe", Text("DawnOfWar4.exe"));
            Assert.True(CrackFolder.Reapply(Game, evenIfRemoved: true));
            Assert.Equal("crack:RUNE/DawnOfWar4/DawnOfWar4.exe", Text("DawnOfWar4.exe"));
        }

        [Fact]
        public void ThePlayersSteamAccount_WrittenInTheCrack_StillLetsTheOriginalsComeBack()
        {
            DawnOfWar4();
            Put(Game, "DawnOfWar4.exe", "DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll");
            File.WriteAllText(Path.Combine(Disc, "RUNE/DawnOfWar4/DawnOfWar4_Data/Plugins/x86_64/steam_emu.ini"), "[Settings]\r\nAppId=1234\r\n#AccountId=0\r\n");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            CrackFolder.Apply(Game, CrackFolder.Plan(Game)!);

            ulong player = GameVault.Core.CloudSaves.SteamIds.Base + 4242;
            Assert.Contains("DawnOfWar4_Data/Plugins/x86_64/steam_emu.ini", GameVault.Core.CloudSaves.SteamIds.Force(Game, player));
            Assert.Contains("AccountId=4242", Text("DawnOfWar4_Data/Plugins/x86_64/steam_emu.ini"));
            Assert.Empty(CrackFolder.Missing(Game));
            // Applied again (an update): the account stays; taken off: the game as it was, nothing of the crack left
            Assert.True(CrackFolder.Reapply(Game));
            Assert.Contains("AccountId=4242", Text("DawnOfWar4_Data/Plugins/x86_64/steam_emu.ini"));
            CrackFolder.Restore(Game);
            Assert.Equal("game:DawnOfWar4.exe", Text("DawnOfWar4.exe"));
            Assert.Equal("game:DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll", Text("DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll"));
            Assert.False(File.Exists(Path.Combine(Game, "DawnOfWar4_Data/Plugins/x86_64/steam_emu.ini")));
        }

        [Fact]
        public void TheGamesFolderInstalled_TakesTheCrackAsItIs()
        {
            DawnOfWar4();
            Put(Game, "DawnOfWar4/DawnOfWar4.exe", "DawnOfWar4/DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            Assert.All(CrackFolder.Plan(Game)!, file => Assert.StartsWith("DawnOfWar4/", file.Target));
        }

        [Fact]
        public void AnUpdate_PutsTheOriginalBack_TheCrackGoesOverIt_AndTheNewOriginalIsKept()
        {
            DawnOfWar4();
            Put(Game, "DawnOfWar4.exe", "DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            CrackFolder.Apply(Game, CrackFolder.Plan(Game)!);

            File.WriteAllText(Path.Combine(Game, "DawnOfWar4.exe"), "game v2");
            Assert.True(CrackFolder.Reapply(Game));
            Assert.Equal("crack:RUNE/DawnOfWar4/DawnOfWar4.exe", Text("DawnOfWar4.exe"));
            CrackFolder.Restore(Game);
            Assert.Equal("game v2", Text("DawnOfWar4.exe"));
            // Its added file stays an added file: taken away, not kept as an original
            Assert.False(File.Exists(Path.Combine(Game, "DawnOfWar4.rne")));
        }

        [Fact]
        public void ANewerCrack_WithoutAFileOfTheOlder_LeavesNothingOfIt()
        {
            DawnOfWar4();
            Put(Game, "DawnOfWar4.exe", "DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            CrackFolder.Apply(Game, CrackFolder.Plan(Game)!);

            // The next release's crack: only its program; the update replaced the library (not given back the old one)
            File.WriteAllText(Path.Combine(Game, "DawnOfWar4.rne"), "game v2");
            Put(Path.Combine(root, "disc-next"), "Crack/DawnOfWar4/DawnOfWar4.exe");
            CrackFolder.Keep(Path.Combine(root, "disc-next", "Crack"), Game);
            Assert.True(CrackFolder.Reapply(Game));
            Assert.Equal("crack:Crack/DawnOfWar4/DawnOfWar4.exe", Text("DawnOfWar4.exe"));
            Assert.Equal("game:DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll", Text("DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll"));
            Assert.False(File.Exists(Path.Combine(Game, "DawnOfWar4_Data/Plugins/x86_64/steam_emu.ini")));
            Assert.Equal("game v2", Text("DawnOfWar4.rne"));
        }

        [Fact]
        public void AnAntivirus_TookAFile_OfTheGameOrOfTheKeptCrack()
        {
            DawnOfWar4();
            Put(Game, "DawnOfWar4.exe", "DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            CrackFolder.Apply(Game, CrackFolder.Plan(Game)!);
            File.Delete(Path.Combine(Game, "DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll"));
            File.Delete(Path.Combine(Game, "gamevault-crack/files/DawnOfWar4/DawnOfWar4.rne"));

            Assert.Equal(new[] { "DawnOfWar4_Data/Plugins/x86_64/steam_api64.dll", "gamevault-crack/files/DawnOfWar4/DawnOfWar4.rne" }, CrackFolder.Missing(Game));
            Assert.Throws<FileNotFoundException>(() => CrackFolder.Reapply(Game));
        }

        [Fact]
        public void NothingIsCopiedAtRandom_TheChosenFolderTakesIt()
        {
            DawnOfWar4();
            Put(Game, "Binaries/Other.exe");
            CrackFolder.Keep(Path.Combine(Disc, "RUNE"), Game);
            Assert.Null(CrackFolder.Plan(Game));
            Assert.False(CrackFolder.Reapply(Game, evenIfRemoved: true));

            // Two copies of the game, as well matched
            Put(Game, "a/DawnOfWar4.exe", "b/DawnOfWar4.exe");
            Assert.Null(CrackFolder.Plan(Game));

            // The player's folder: the crack's wrapper folder left out
            var plan = CrackFolder.Plan(Game, Path.Combine(Game, "Binaries"))!;
            Assert.Contains(plan, file => file.Target == "Binaries/DawnOfWar4.exe" && !file.Replaces);
            // Never outside the installation, not even in the game next to it
            Assert.Null(CrackFolder.Plan(Game, Game + " 2"));
            Assert.Null(CrackFolder.Plan(Game, root));
        }
    }
}
