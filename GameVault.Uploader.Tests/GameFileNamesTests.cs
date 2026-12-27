using Microsoft.Extensions.Logging;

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
        [InlineData("Queens Domain 1.08 (W_P).7z", null, "Queens Domain (v1.08) (W_P).7z")]
        [InlineData("Queens Domain v1.08 (W_P) (2026)", ".7z", "Queens Domain (v1.08) (W_P) (2026).7z")]
        [InlineData("Queens Domain - 1.08.7z", null, "Queens Domain (v1.08).7z")]
        [InlineData("Queens Domain (V1.08).7z", null, "Queens Domain (v1.08).7z")]
        [InlineData("Queens Domain 1.100", ".7z", "Queens Domain (v1.100).7z")]
        [InlineData("Hollow.Knight", ".zip", "Hollow.Knight.zip")]
        // Left alone
        [InlineData("Queens Domain 2.0 (v1.1).7z", null, "Queens Domain 2.0 (v1.1).7z")]
        [InlineData("Unknown 2.0 (W_P).zip", null, "Unknown 2.0 (W_P).zip")]
        [InlineData("Game.part", ".7z", "Game.part")]
        [InlineData("Game.r00", ".rar", "Game.r00")]
        [InlineData("Game.zip.old", ".zip", "Game.zip.old")]
        [InlineData("Queens Domain (v1.08) (W_P).7z", null, "Queens Domain (v1.08) (W_P).7z")]
        [InlineData("Resident Evil 4 (2023).iso", null, "Resident Evil 4 (2023).iso")]
        [InlineData("Unknown 2.0.zip", null, "Unknown 2.0.zip")]
        [InlineData("Queens Domain (1.08)", null, "Queens Domain (1.08)")]
        [InlineData("Game (1.08).7z.partial", ".7z", "Game (1.08).7z.partial")]
        [InlineData("Game.7z.001", ".7z", "Game.7z.001")]
        [InlineData("Red Dead.torrent", null, "Red Dead.torrent")]
        [InlineData("snowfall.bin", null, "snowfall.bin")]
        public void Names(string name, string? archive, string expected) =>
            Assert.Equal(expected, GameFileNames.Fix(name, () => archive, new[] { "Queens Domain (W_S).iso", "Other.zip" }));

        [Fact]
        public void AFileIsRenamed_OnceItsCopyIsOver_AndNeverOverAnother()
        {
            byte[] sevenZip = { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4 };
            string file = Path.Combine(folder, "Queens Domain (1.08)"), named = Path.Combine(folder, "Queens Domain (v1.08).7z");
            var log = new Journal();
            var watcher = new GameFileWatcher(new UploaderOptions { GameVaultUrl = "http://x", FilesDirectory = folder }, log);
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
            for (int look = 0; look < 4; look++)
                watcher.Pass();
            Assert.True(File.Exists(file));
            // Said, and only once
            Assert.Contains("already exists", Assert.Single(log.Warnings));
            // Solved, then again: said again
            File.Delete(file);
            watcher.Pass();
            File.WriteAllBytes(file, sevenZip);
            watcher.Pass();
            watcher.Pass();
            Assert.Equal(2, log.Warnings.Count);
        }

        private sealed class Journal : ILogger<GameFileWatcher>
        {
            public readonly List<string> Warnings = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> text)
            {
                if (level == LogLevel.Warning)
                    Warnings.Add(text(state, exception));
            }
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
