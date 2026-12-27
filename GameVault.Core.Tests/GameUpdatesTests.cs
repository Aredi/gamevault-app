using GameVault.Core.Library;

namespace GameVault.Core.Tests
{
    public class GameUpdatesTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"gv-update-{Guid.NewGuid():N}");

        public void Dispose()
        {
            try { Directory.Delete(root, true); } catch { }
        }

        private void Write(string relative, string content = "x")
        {
            string file = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }

        [Fact]
        public void ANewVersionFile_IsAnUpdate()
        {
            var installed = new InstalledVersion("v1.38", "/files/Hades (v1.38) (W_P).zip", "100");
            Assert.True(GameUpdates.IsUpdateAvailable(installed, "v1.40", "/files/Hades (v1.40) (W_P).zip", "120"));
            Assert.False(GameUpdates.IsUpdateAvailable(installed, "v1.38", "/files/Hades (v1.38) (W_P).zip", "100"));
        }

        [Fact]
        public void ASetupReplacedByAPortableGame_StartsTheNewExecutable()
        {
            Write("QueensDomain.exe", "old");
            Write("Files/QueensDomain/QueensDomain.exe", "new");
            string files = Path.Combine(root, "Files");
            string[] arrived = { "QueensDomain/Engine/deep/QueensDomain.exe", "QueensDomain/QueensDomain.exe" };
            Assert.Equal(Path.Combine(files, "QueensDomain", "QueensDomain.exe"), UpdatedExecutable.Choose(files, Path.Combine(root, "QueensDomain.exe"), null, arrived, () => null));
            // Renamed by the new version: the most likely one, or the old one when there is none
            Assert.Equal(Path.Combine(files, "Game.exe"), UpdatedExecutable.Choose(files, Path.Combine(root, "QueensDomain.exe"), null, new[] { "Game.exe" }, () => "Game.exe"));
            Assert.Null(UpdatedExecutable.Choose(files, Path.Combine(root, "QueensDomain.exe"), null, new[] { "data.pak" }, () => null));
        }

        [Fact]
        public void AnUpdatedPortableGame_KeepsItsExecutable_UnlessItIsTheOldVersions()
        {
            Write("Files/v1/Game.exe");
            Write("Files/v2/Game.exe");
            Write("Files/ModLoader.exe");
            string files = Path.Combine(root, "Files"), old = Path.Combine(files, "v1", "Game.exe"), mod = Path.Combine(files, "ModLoader.exe");
            string[] arrived = { "v2/Game.exe" };
            Assert.Equal(Path.Combine(files, "v2", "Game.exe"), UpdatedExecutable.Choose(files, old, null, arrived, () => null));
            Assert.Null(UpdatedExecutable.Choose(files, Path.Combine(files, "v2", "Game.exe"), null, arrived, () => null));
            // The player's own choice
            Assert.Null(UpdatedExecutable.Choose(files, mod, null, arrived, () => "v2/Game.exe"));
            Assert.Null(UpdatedExecutable.Choose(files, mod, new[] { "v1/Game.exe" }, arrived, () => "v2/Game.exe"));
            Assert.Null(UpdatedExecutable.Choose(files, Path.Combine(files, "gone.exe"), null, arrived, () => "v2/Game.exe"));
        }

        [Fact]
        public void TheSameFileReplaced_IsAnUpdate()
        {
            var installed = new InstalledVersion(null, "/files/Celeste (L_P).zip", "100");
            Assert.True(GameUpdates.IsUpdateAvailable(installed, null, "/files/Celeste (L_P).zip", "101"));
        }

        [Fact]
        public void OlderInstallations_CompareTheVersionText()
        {
            Assert.True(GameUpdates.IsUpdateAvailable(new InstalledVersion("v1.0", null, null), "v1.1", "/files/a.zip", "1"));
            Assert.False(GameUpdates.IsUpdateAvailable(new InstalledVersion("V1.0 ", null, null), "v1.0", "/files/a.zip", "1"));
            // Nothing known: no badge
            Assert.False(GameUpdates.IsUpdateAvailable(new InstalledVersion(null, null, null), "v1.1", "/files/a.zip", "1"));
        }

        [Fact]
        public void ApplyUpdate_ReplacesGameFiles_RemovesObsoleteOnes_AndKeepsSaves()
        {
            Write("installed/game.exe", "old");
            Write("installed/data/level1.pak", "old");
            Write("installed/data/old/only-v1.pak", "old");
            Write("installed/saves/slot1.sav", "my save");// written by the game
            var oldFiles = new[] { "game.exe", "data/level1.pak", "data/old/only-v1.pak" };
            Write("new/game.exe", "new");
            Write("new/data/level1.pak", "new");
            Write("new/data/level2.pak", "new");

            var files = InstallManifest.ApplyUpdate(Path.Combine(root, "new"), Path.Combine(root, "installed"), oldFiles);

            Assert.Equal(new[] { "data/level1.pak", "data/level2.pak", "game.exe" }, files);
            Assert.Equal("new", File.ReadAllText(Path.Combine(root, "installed/game.exe")));
            Assert.True(File.Exists(Path.Combine(root, "installed/data/level2.pak")));
            Assert.False(File.Exists(Path.Combine(root, "installed/data/old/only-v1.pak")));
            Assert.False(Directory.Exists(Path.Combine(root, "installed/data/old")));
            Assert.Equal("my save", File.ReadAllText(Path.Combine(root, "installed/saves/slot1.sav")));
        }

        [Fact]
        public void ApplyUpdate_WithoutAnOldFileList_DeletesNothing_AndNeverLeavesTheInstallation()
        {
            Write("installed/game.exe", "old");
            Write("installed/leftover.dll", "old");
            Write("outside.txt", "keep");
            Write("new/game.exe", "new");

            InstallManifest.ApplyUpdate(Path.Combine(root, "new"), Path.Combine(root, "installed"), null);
            Assert.True(File.Exists(Path.Combine(root, "installed/leftover.dll")));

            Write("new/game.exe", "newer");
            InstallManifest.ApplyUpdate(Path.Combine(root, "new"), Path.Combine(root, "installed"), new[] { "../outside.txt" });
            Assert.True(File.Exists(Path.Combine(root, "outside.txt")));
        }

        [Fact]
        public void ApplyUpdate_AFileRenamedInCaseOnly_IsNotDeletedWhereNamesIgnoreCase()
        {
            // On Linux the two names are two files: the old one stays only because the comparison ignores case, as on Windows and macOS
            Write("installed/Data/Game.pak", "old");
            Write("new/data/game.pak", "new");

            InstallManifest.ApplyUpdate(Path.Combine(root, "new"), Path.Combine(root, "installed"), new[] { "Data/Game.pak" }, null, StringComparer.OrdinalIgnoreCase);

            Assert.True(File.Exists(Path.Combine(root, "installed/Data/Game.pak")));
        }

        [Fact]
        public void ApplyUpdate_ANewFileWhereAnOldFolderWas_AndTheReverse()
        {
            Write("installed/data/level.pak", "old");
            Write("installed/music", "old");
            Write("new/data", "now a file");
            Write("new/music/theme.ogg", "now a folder");

            var files = InstallManifest.ApplyUpdate(Path.Combine(root, "new"), Path.Combine(root, "installed"), new[] { "data/level.pak", "music" });

            Assert.Equal(new[] { "data", "music/theme.ogg" }, files);
            Assert.Equal("now a file", File.ReadAllText(Path.Combine(root, "installed/data")));
            Assert.Equal("now a folder", File.ReadAllText(Path.Combine(root, "installed/music/theme.ogg")));
        }

        [Fact]
        public void Manifest_RoundTrips()
        {
            Write("inst/Files/a/b.txt");
            Write("inst/Files/c.txt");
            var list = InstallManifest.List(Path.Combine(root, "inst", "Files"));
            InstallManifest.Write(Path.Combine(root, "inst"), list);
            Assert.Equal(new[] { "a/b.txt", "c.txt" }, InstallManifest.Read(Path.Combine(root, "inst")));
            Assert.Null(InstallManifest.Read(Path.Combine(root, "nothing")));
        }
    }
}
