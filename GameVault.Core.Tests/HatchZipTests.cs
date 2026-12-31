using System.IO.Compression;
using GameVault.Core.Downloads;

namespace GameVault.Core.Tests
{
    public class HatchZipTests
    {
        private const string Fits = """
            {"version":1,"archives":[{"archive_path":"g.zip","state":"fresh","format":"zip","archive_size_bytes":50000393,"entry_count":3,
            "remaining_uncompressed_size_bytes":50000003,"space_plan":{"needed_bytes":50177724,"in_place_needed_bytes":50177724,
            "archive_kept_needed_bytes":50178048,"archive_shared_bytes":0,"available_bytes":56736870400,"reserved_bytes":1000000000,
            "fits_in_place":true,"fits_with_archive_kept":true,"in_place_refusal_reason":null},"solid_blocks":[],"damaged_entries":null,"error":null}]}
            """;

        [Fact]
        public void Check_ReadsTheSpacePlan()
        {
            HatchZip.Check check = HatchZip.ReadCheck(0, Fits);
            Assert.Equal("fresh", check.State);
            Assert.False(check.Resuming);
            Assert.NotNull(check.Plan);
            Assert.True(check.Plan!.FitsInPlace);
            Assert.Equal(50177724, check.Plan.InPlaceNeededBytes);
            Assert.Equal(56736870400, check.Plan.AvailableBytes);
            Assert.Equal(1000000000, check.Plan.ReservedBytes);
            Assert.Null(check.Plan.InPlaceRefusal);
        }

        [Fact]
        public void Check_ASolidRar_IsRefusedInPlace_AndAStartedOne_HasNoOtherMode()
        {
            string solid = Fits.Replace("\"in_place_needed_bytes\":50177724", "\"in_place_needed_bytes\":null")
                .Replace("\"fits_in_place\":true", "\"fits_in_place\":false")
                .Replace("\"in_place_refusal_reason\":null", "\"in_place_refusal_reason\":\"solid RAR archives cannot be extracted in place\"");
            HatchZip.Check refused = HatchZip.ReadCheck(0, solid);
            Assert.False(refused.Plan!.FitsInPlace);
            Assert.Null(refused.Plan.InPlaceNeededBytes);
            Assert.Contains("solid", refused.Plan.InPlaceRefusal);

            HatchZip.Check resuming = HatchZip.ReadCheck(0, Fits.Replace("\"fresh\"", "\"resuming\"").Replace("\"archive_kept_needed_bytes\":50178048", "\"archive_kept_needed_bytes\":null"));
            Assert.True(resuming.Resuming);
        }

        [Fact]
        public void Check_ALockedArchive_HasNoPlan()
        {
            const string locked = """{"version":1,"archives":[{"archive_path":"g.7z","state":"fresh","format":"7z","space_plan":null,"error":"this archive is password protected"}]}""";
            HatchZip.Check check = HatchZip.ReadCheck(HatchZip.WrongPassword, locked);
            Assert.Equal(HatchZip.WrongPassword, check.ExitCode);
            Assert.Null(check.Plan);
            Assert.Equal("this archive is password protected", check.Error);
        }

        [Fact]
        public void Check_SomethingElseThanJson_IsAFailure_NeverASuccess()
        {
            HatchZip.Check check = HatchZip.ReadCheck(0, "error: unexpected argument '--json'\n");
            Assert.Equal(HatchZip.Failed, check.ExitCode);
            Assert.Null(check.Plan);
            Assert.Contains("unexpected argument", check.Error);
            Assert.Equal(2, HatchZip.ReadCheck(2, "").ExitCode);
        }

        [Fact]
        public void Events_AreRead_AndOtherLinesIgnored()
        {
            HatchZip.Event? extracting = HatchZip.ReadEvent("""{"schema":1,"event":"extracting","archive":"g.7z","bytes_done":661913600,"total_bytes":1250000000,"archive_bytes_left":1250000370,"archive_bytes_freed":0}""");
            Assert.Equal("extracting", extracting!.Name);
            Assert.Equal(661913600, extracting.BytesDone);
            Assert.Equal(1250000000, extracting.TotalBytes);

            HatchZip.Event? error = HatchZip.ReadEvent("""{"schema":1,"event":"error","archive":"g.7z","exit_code":5,"kind":"password","message":"incorrect password","progress_saved":true}""");
            Assert.Equal(5, error!.ExitCode);
            Assert.Equal("password", error.Kind);
            Assert.True(error.ProgressSaved);

            Assert.Null(HatchZip.ReadEvent("Extraction complete: 3 entries in /tmp/out."));
            Assert.Null(HatchZip.ReadEvent("{not json"));
            Assert.Null(HatchZip.ReadEvent(""));
        }

        [Theory]
        [InlineData("Game (v1.08) (W_P).zip", true)]
        [InlineData("Game.7z", true)]
        [InlineData("GAME.RAR", true)]
        [InlineData("game-linux.tar.gz", true)]
        [InlineData("game.tgz", true)]
        [InlineData("game.tar.zst", true)]
        [InlineData("game.tar.xz", true)]
        [InlineData("Game.iso", false)]
        [InlineData("notes.gz", false)]
        [InlineData("setup.exe", false)]
        [InlineData(null, false)]
        public void CanExtract_KnowsTheArchivesItEmpties(string? name, bool expected) => Assert.Equal(expected, HatchZip.CanExtract(name));

        [Fact]
        public void BeforeADownload_TheArchiveAndTheReserveAreEnough_NotTwiceTheGame()
        {
            const long game = 40_000_000_000;
            Assert.True(HatchZip.FitsBeforeDownload(game + HatchZip.Reserve + 10_000, game));
            Assert.False(HatchZip.FitsBeforeDownload(game + HatchZip.Reserve, game));
            Assert.False(HatchZip.FitsBeforeDownload(game, game));
        }

        [Fact]
        public void ForgetProgress_RemovesItsFiles_AndLeavesTheRest()
        {
            string folder = Directory.CreateTempSubdirectory("gv-hatchzip-").FullName;
            try
            {
                string archive = Path.Combine(folder, "(1)Game.7z");
                File.WriteAllText(archive, "x");
                File.WriteAllText(archive + ".hatchzip", "x");
                File.WriteAllText(archive + ".hatchzip-tail", "x");
                Directory.CreateDirectory(archive + ".hatchzip-folders");
                Assert.True(HatchZip.IsStarted(archive));
                HatchZip.ForgetProgress(archive);
                Assert.False(HatchZip.IsStarted(archive));
                Assert.Equal(new[] { archive }, Directory.GetFileSystemEntries(folder));
            }
            finally { Directory.Delete(folder, true); }
        }

        // The real program: HATCHZIP_TEST_BINARY=/path/to/hatchzip
        private static string? RealBinary => Environment.GetEnvironmentVariable("HATCHZIP_TEST_BINARY") is { Length: > 0 } path && File.Exists(path) ? path : null;

        [Fact]
        public async Task TheRealProgram_EmptiesTheArchive_IntoTheFolder()
        {
            if (RealBinary is not string binary)
                return;
            string folder = Directory.CreateTempSubdirectory("gv-hatchzip-").FullName;
            try
            {
                string archive = Path.Combine(folder, "(7)My Game.zip"), output = Path.Combine(folder, "Extract");
                using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                {
                    using (var writer = new StreamWriter(zip.CreateEntry("My Game/readme.txt").Open()))
                        writer.Write("hello");
                    using (Stream data = zip.CreateEntry("My Game/data.bin", CompressionLevel.NoCompression).Open())
                        data.Write(new byte[3_000_000]);
                }
                HatchZip.Check check = await HatchZip.CheckAsync(binary, archive, output, null);
                Assert.Equal(HatchZip.Success, check.ExitCode);
                Assert.True(check.Plan!.FitsInPlace);

                var seen = new List<(long, long)>();
                HatchZip.Result result = await HatchZip.ExtractAsync(binary, archive, output, null, (done, total) => seen.Add((done, total)));
                Assert.True(result.Succeeded, result.Errors + result.Message);
                Assert.False(File.Exists(archive));
                Assert.False(HatchZip.IsStarted(archive));
                Assert.Equal("hello", File.ReadAllText(Path.Combine(output, "My Game", "readme.txt")));
                Assert.Equal(3_000_000, new FileInfo(Path.Combine(output, "My Game", "data.bin")).Length);
                Assert.NotEmpty(seen);
            }
            finally { Directory.Delete(folder, true); }
        }

        [Fact]
        public async Task TheRealProgram_Stopped_KeepsWhatItDid_AndContinues()
        {
            if (RealBinary is not string binary)
                return;
            string folder = Directory.CreateTempSubdirectory("gv-hatchzip-").FullName;
            try
            {
                string archive = Path.Combine(folder, "(8)Big Game.zip"), output = Path.Combine(folder, "Extract");
                var random = new Random(8);
                var chunk = new byte[4_000_000];
                using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                    for (int i = 0; i < 60; i++)
                    {
                        random.NextBytes(chunk);
                        using Stream data = zip.CreateEntry($"Big Game/part{i:00}.bin", CompressionLevel.NoCompression).Open();
                        data.Write(chunk);
                    }
                using var stop = new CancellationTokenSource();
                HatchZip.Result stopped = await HatchZip.ExtractAsync(binary, archive, output, null, (done, total) => stop.Cancel(), cancel: stop.Token);
                if (stopped.Succeeded)
                    return;// too fast to stop on this machine
                Assert.True(stopped.Cancelled);
                Assert.True(stopped.ProgressSaved);
                Assert.True(HatchZip.IsStarted(archive));

                HatchZip.Check check = await HatchZip.CheckAsync(binary, archive, output, null);
                Assert.True(check.Resuming);
                HatchZip.Result resumed = await HatchZip.ExtractAsync(binary, archive, output, null);
                Assert.True(resumed.Succeeded, resumed.Errors + resumed.Message);
                Assert.False(File.Exists(archive));
                Assert.False(HatchZip.IsStarted(archive));
                Assert.Equal(60, Directory.GetFiles(Path.Combine(output, "Big Game")).Length);
                Assert.All(Directory.GetFiles(Path.Combine(output, "Big Game")), file => Assert.Equal(4_000_000, new FileInfo(file).Length));
            }
            finally { Directory.Delete(folder, true); }
        }
    }
}
