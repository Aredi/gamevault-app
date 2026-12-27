using Avalonia.Headless.XUnit;
using GameVault.Core.Library;
using gamevault.Helper;
using gamevault.Models;
using gamevault.ViewModels;

namespace GameVault.UiTests
{
    /// <summary>A release with a crack folder (RUNE): applied over the installed game, and again after its updates.</summary>
    public class CrackScenarios
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);
        // The bulk of the game: its crack is a small part of the release
        private static readonly string Bulk = new('x', 20_000);

        [AvaloniaFact]
        public async Task TheReleasesRuneFolder_GoesOverTheGame_IsNotOneOfItsFiles_AndStaysAfterUpdates()
        {
            var session = await TestSession.GetAsync();
            Game v1 = session.Server.AddGame(251, "Cracked Game", GameType.LINUX_PORTABLE, TestSession.GameArchive(
                ("start.sh", "#!/bin/sh\necho v1\n"), ("Game/data.pak", Bulk),
                ("Game/Game.exe", "original v1"),
                ("Game/Plugins/steam_api64.dll", "steam v1"),
                ("RUNE/Game/Game.exe", "cracked v1"),
                ("RUNE/Game/Plugins/steam_api64.dll", "emu v1"),
                ("RUNE/Game/Plugins/steam_emu.ini", "[emu]"),
                ("RUNE/rune.nfo", "release notes")), "Cracked Game (v1.0) (L_P).tar.gz", "v1.0");

            await MainWindowViewModel.Instance.Downloads.TryStartDownload(v1);
            string installation = session.InstallFolder(v1);
            string files = Path.Combine(installation, "Files");
            string Text(string path) => File.Exists(Path.Combine(files, path)) ? File.ReadAllText(Path.Combine(files, path)) : "";
            // The ledger says applied before the crack's files are copied (a failure half way still knows what to undo),
            // and the game is registered before its crack goes over it: its files are waited for
            await TestSession.WaitUntil(() => CrackFolder.Read(installation) is { Applied: true } && InstallViewModel.Instance.InstalledGames.Any(g => g.Key.ID == v1.ID)
                && Text("Game/Game.exe") == "cracked v1" && Text("Game/Plugins/steam_api64.dll") == "emu v1" && Text("Game/Plugins/steam_emu.ini") == "[emu]",
                Timeout, "the game to be installed with its crack");
            Assert.False(Directory.Exists(Path.Combine(files, "RUNE")));
            Assert.DoesNotContain(InstallManifest.Read(installation)!, file => file.StartsWith("RUNE/"));
            Assert.Empty(await gamevault.Helper.Platform.Antivirus.MissingAsync(installation));

            // A new version with its own crack: the new one goes over the new files
            Game v2 = session.Server.AddGame(251, "Cracked Game", GameType.LINUX_PORTABLE, TestSession.GameArchive(
                ("start.sh", "#!/bin/sh\necho v2\n"), ("Game/data.pak", Bulk),
                ("Game/Game.exe", "original v2"),
                ("Game/Plugins/steam_api64.dll", "steam v2"),
                ("RUNE/Game/Game.exe", "cracked v2"),
                ("RUNE/Game/Plugins/steam_api64.dll", "emu v2")), "Cracked Game (v1.1) (L_P).tar.gz", "v1.1");
            await MainWindowViewModel.Instance.Library.GetGameInstalls().RestoreInstalledGames();
            await MainWindowViewModel.Instance.Downloads.UpdateGame(v2);
            await TestSession.WaitUntil(() => InstalledGameState.Read(installation).FilePath == v2.Path && Text("Game/Game.exe") == "cracked v2", Timeout, "the update with its crack");
            Assert.Equal("emu v2", Text("Game/Plugins/steam_api64.dll"));
            Assert.False(Directory.Exists(Path.Combine(files, "RUNE")));

            // A version without a crack: the one applied before goes over it again
            Game v3 = session.Server.AddGame(251, "Cracked Game", GameType.LINUX_PORTABLE, TestSession.GameArchive(
                ("start.sh", "#!/bin/sh\necho v3\n"), ("Game/data.pak", Bulk),
                ("Game/Game.exe", "original v3"),
                ("Game/Plugins/steam_api64.dll", "steam v3")), "Cracked Game (v1.2) (L_P).tar.gz", "v1.2");
            await MainWindowViewModel.Instance.Library.GetGameInstalls().RestoreInstalledGames();
            await MainWindowViewModel.Instance.Downloads.UpdateGame(v3);
            await TestSession.WaitUntil(() => InstalledGameState.Read(installation).FilePath == v3.Path && Text("start.sh").Contains("v3"), Timeout, "the update without a crack");
            await TestSession.WaitUntil(() => Text("Game/Game.exe") == "cracked v2", TimeSpan.FromSeconds(10), "the crack applied again");

            // The original files back, from the game's settings: the next version's crack is not applied
            CrackFolder.Restore(installation);
            Assert.Equal("original v3", Text("Game/Game.exe"));
            Game v4 = session.Server.AddGame(251, "Cracked Game", GameType.LINUX_PORTABLE, TestSession.GameArchive(
                ("start.sh", "#!/bin/sh\necho v4\n"), ("Game/data.pak", Bulk),
                ("Game/Game.exe", "original v4"),
                ("Game/Plugins/steam_api64.dll", "steam v4"),
                ("RUNE/Game/Game.exe", "cracked v4")), "Cracked Game (v1.3) (L_P).tar.gz", "v1.3");
            await MainWindowViewModel.Instance.Library.GetGameInstalls().RestoreInstalledGames();
            await MainWindowViewModel.Instance.Downloads.UpdateGame(v4);
            await TestSession.WaitUntil(() => InstalledGameState.Read(installation).FilePath == v4.Path && Text("start.sh").Contains("v4"), Timeout, "the update after the original files came back");
            await Task.Delay(1000);
            Assert.Equal("original v4", Text("Game/Game.exe"));
            Assert.False(Directory.Exists(Path.Combine(files, "RUNE")));
            Assert.Equal("RUNE", CrackFolder.Read(installation)!.Name);
            Assert.False(CrackFolder.Read(installation)!.Applied);
        }
    }
}
