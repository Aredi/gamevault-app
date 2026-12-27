using Microsoft.Extensions.Logging.Abstractions;

namespace GameVault.Uploader.Tests
{
    public sealed class GameFileNamesTests : IDisposable
    {
        private readonly string folder = Directory.CreateTempSubdirectory("gv-names-").FullName;
        public void Dispose() => Directory.Delete(folder, true);

        [Theory]
        [InlineData("Queens Domain (1.08)", ".7z", "Queens Domain (v1.08).7z")]
        [InlineData("Queens Domain (1.08).7z", null, "Queens Domain (v1.08).7z")]
        [InlineData("Queens Domain 1.08.7z", null, "Queens Domain (v1.08).7z")]
        [InlineData("queens domain v1.08", ".zip", "queens domain (v1.08).zip")]
        [InlineData("Final Fantasy [FitGirl Repack]", ".zip", "Final Fantasy [FitGirl Repack].zip")]
        // Left alone
        [InlineData("Queens Domain (v1.08) (W_P).7z", null, "Queens Domain (v1.08) (W_P).7z")]
        [InlineData("Resident Evil 4 (2023).iso", null, "Resident Evil 4 (2023).iso")]
        [InlineData("Unknown 2.0.zip", null, "Unknown 2.0.zip")]
        [InlineData("Queens Domain (1.08)", null, "Queens Domain (1.08)")]
        [InlineData("Game (1.08).7z.partial", ".7z", "Game (1.08).7z.partial")]
        [InlineData("Game.7z.001", ".7z", "Game.7z.001")]
        [InlineData("Red Dead.torrent", null, "Red Dead.torrent")]
        [InlineData("snowfall.bin", ".iso", "snowfall.bin")]
        public void Names(string name, string? archive, string expected) =>
            Assert.Equal(expected, GameFileNames.Fix(name, archive, new[] { "Queens Domain (W_S).iso", "Other.zip" }));

        [Fact]
        public void AFileIsRenamed_OnceItsCopyIsOver_AndNeverOverAnother()
        {
            byte[] sevenZip = { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4 };
            string file = Path.Combine(folder, "Queens Domain (1.08)"), named = Path.Combine(folder, "Queens Domain (v1.08).7z");
            var watcher = new GameFileWatcher(new UploaderOptions { GameVaultUrl = "http://x", FilesDirectory = folder }, NullLogger<GameFileWatcher>.Instance);
            File.WriteAllBytes(file, sevenZip);
            File.WriteAllText(Path.Combine(folder, "notes"), "not an archive");
            watcher.Pass();
            File.AppendAllText(file, "still copied");
            watcher.Pass();
            Assert.True(File.Exists(file));
            watcher.Pass();
            Assert.False(File.Exists(file));
            Assert.True(File.Exists(named));
            Assert.True(File.Exists(Path.Combine(folder, "notes")));

            File.WriteAllBytes(file, sevenZip);
            watcher.Pass();
            watcher.Pass();
            Assert.True(File.Exists(file));
        }

        [Fact]
        public void TheContentTellsTheExtension()
        {
            byte[] iso = new byte[40000];
            "CD001"u8.CopyTo(iso.AsSpan(32769));
            Assert.Equal(".iso", GameFileNames.ArchiveExtension(new MemoryStream(iso)));
            Assert.Equal(".zip", GameFileNames.ArchiveExtension(new MemoryStream("PK\u0003\u0004data"u8.ToArray())));
            Assert.Equal(".rar", GameFileNames.ArchiveExtension(new MemoryStream("Rar!\u001A\u0007\u0000"u8.ToArray())));
            Assert.Null(GameFileNames.ArchiveExtension(new MemoryStream(new byte[40000])));
        }
    }
}
