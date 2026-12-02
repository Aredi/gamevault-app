using System.IO.Compression;
using GameVault.Core.Downloads;
using GameVault.Core.Library;

namespace GameVault.Core.Tests
{
    /// <summary>Files an antivirus took away from a game: found, given back by Defender, fetched again by pieces.</summary>
    public class RemovedFilesTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"gv-removed-{Guid.NewGuid():N}");
        private string Files => Path.Combine(root, "Files");

        public void Dispose()
        {
            try { Directory.Delete(root, true); } catch { }
        }

        private void Install(params string[] paths)
        {
            foreach (string path in paths)
            {
                string file = Path.Combine(Files, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, path);
            }
            InstallManifest.Write(root, InstallManifest.List(Files));
        }

        [Fact]
        public void TheFilesGoneSinceTheInstallation_AreFound()
        {
            Install("game.exe", "bin/steam_api64.dll", "data/level.pak");
            File.Delete(Path.Combine(Files, "game.exe"));
            File.Delete(Path.Combine(Files, "bin", "steam_api64.dll"));
            // Written by the game since: not of the installation, not looked at
            File.WriteAllText(Path.Combine(Files, "save.dat"), "x");

            Assert.Equal(new[] { "bin/steam_api64.dll", "game.exe" }, RemovedFiles.OfInstallation(root));
        }

        [Fact]
        public void TheNamesWindowsCannotHave_AreNotReportedMissing()
        {
            // 7-Zip renames them on Windows: they are elsewhere, not taken away
            Directory.CreateDirectory(Files);
            Assert.Equal(new[] { "gone.dll" }, RemovedFiles.Missing(Files, new[] { "a:b.txt", "what?.txt", "data./f", "space /f", "gone.dll" }));
        }

        [Fact]
        public void AnInstallationWithoutFileList_HasNothingMissing()
        {
            Directory.CreateDirectory(Files);
            Assert.Empty(RemovedFiles.OfInstallation(root));
        }

        [Fact]
        public void TheFilesOfA7ZipListing_AreReadWithoutTheArchiveAndTheFolders()
        {
            string listing = string.Join("\r\n",
                "7-Zip 25.01", "", "Listing archive: D:\\Downloads\\game.7z", "", "--", "Path = D:\\Downloads\\game.7z", "Type = 7z", "",
                "----------", "Path = Game\\bin", "Size = 0", "Attributes = D....", "",
                "Path = Game\\bin\\steam_api64.dll", "Size = 120", "Attributes = A....", "",
                "Path = Game\\game.exe", "Size = 99", "Folder = -", "",
                "Path = Game\\data", "Folder = +", "");

            Assert.Equal(new[] { "Game/bin/steam_api64.dll", "Game/game.exe" }, RemovedFiles.InListing(listing));
            Assert.Empty(RemovedFiles.InListing("ERROR: cannot open the file as archive"));
        }

        [Fact]
        public void TheDefenderScript_AllowsTheFolders_ThenRestoresEachFile_WithQuotesKeptInTheNames()
        {
            string script = RemovedFiles.DefenderScript(new[] { @"D:\Jeux\GameVault" }, new[] { @"D:\Jeux\GameVault\Installations\(3) Baldur's Gate\Files\game.exe", @"D:\Jeux\Baldur’s Gate 3\bg3.exe" });

            // A folder not allowed stops the script with an error; the restores that follow do not
            Assert.StartsWith("$ErrorActionPreference = 'Stop'\n" + @"Add-MpPreference -ExclusionPath 'D:\Jeux\GameVault'", script);
            Assert.Contains(@"& $tool -Restore -FilePath 'D:\Jeux\GameVault\Installations\(3) Baldur''s Gate\Files\game.exe'", script);
            // PowerShell ends a quoted string at ’ too
            Assert.Contains(@"& $tool -Restore -FilePath 'D:\Jeux\Baldur’’s Gate 3\bg3.exe'", script);
            Assert.True(script.IndexOf("Add-MpPreference", StringComparison.Ordinal) < script.IndexOf("'Continue'", StringComparison.Ordinal));
            Assert.True(script.IndexOf("'Continue'", StringComparison.Ordinal) < script.IndexOf("-Restore", StringComparison.Ordinal));
            Assert.DoesNotContain("-Restore", RemovedFiles.DefenderScript(new[] { @"C:\Emu" }, Array.Empty<string>()));
            // A file that was not in the quarantine leaves its exit code: not the script's
            Assert.EndsWith("exit 0\n", script);
        }

        [Fact]
        public void ARepair_ReadsOnlyTheFilesItIsAskedFor()
        {
            Install("a.pak", "b.pak", "c.pak", "options.ini");
            File.Delete(Path.Combine(Files, "a.pak"));
            // Same size, other content: a repair does not read it, an update would
            File.WriteAllText(Path.Combine(Files, "c.pak"), "C.pak");
            // Changed by the player: a repair leaves it
            File.WriteAllText(Path.Combine(Files, "options.ini"), "fullscreen=0");
            using var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
                foreach (string name in new[] { "a.pak", "b.pak", "c.pak", "options.ini" })
                    using (var writer = new StreamWriter(zip.CreateEntry(name).Open()))
                        writer.Write(name);
            memory.Position = 0;
            using var read = new ZipArchive(memory, ZipArchiveMode.Read);

            DeltaPlan plan = ZipDelta.Plan(read, Files, new FileSums(), only: new HashSet<string> { "a.pak", "b.pak" })!;

            Assert.Equal(new[] { "a.pak" }, plan.Changed.Select(entry => entry.FullName));
            Assert.Equal(new[] { "c.pak", "options.ini" }, plan.Unchecked.Order());
            Assert.Equal(new[] { "a.pak", "c.pak", "options.ini" }, ZipDelta.Plan(read, Files, new FileSums())!.Changed.Select(entry => entry.FullName));
        }

        [Fact]
        public void AfterARepair_TheChecksumsOfTheFilesTakenAsTheyWere_AreKept()
        {
            Install("a.pak", "b.pak", "c.pak");
            FileSums.Write(root, Files, new[] { ("a.pak", 1u), ("b.pak", 2u), ("c.pak", 3u) });
            // Changed since its checksum: forgotten
            File.WriteAllText(Path.Combine(Files, "c.pak"), "changed");

            FileSums.Write(root, Files, new[] { ("a.pak", 10u) }, kept: new[] { "b.pak", "c.pak" });

            string[] lines = File.ReadAllLines(Path.Combine(root, FileSums.FileName));
            Assert.Equal(new[] { "0000000a", "00000002" }, lines.Select(line => line.Split(' ')[0]));
            Assert.EndsWith(" b.pak", lines[1]);
        }
    }
}
