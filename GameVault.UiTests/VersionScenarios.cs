using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using gamevault.Helper;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.ViewModels;

namespace GameVault.UiTests
{
    /// <summary>An update broke a game: the player goes back to the version of before, which the server kept.</summary>
    public class VersionScenarios
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

        [AvaloniaFact]
        public async Task ThePlayerGoesBackToTheVersionOfBefore_KeepsTheSaves_AndIsOfferedTheNewestAgain()
        {
            var session = await TestSession.GetAsync();
            Game newest = session.Server.AddGame(9801, "Broken By Update", GameType.LINUX_PORTABLE, TestSession.GameArchive(
                ("start.sh", "#!/bin/sh\necho v2\n"), ("data/shared.pak", "v2 data")), "Broken By Update (v2.0) (L_P).tar.gz", "v2.0");
            session.Server.AddVersion(9801, 7, "Broken By Update (v1.0) (L_P).tar.gz", TestSession.GameArchive(
                ("start.sh", "#!/bin/sh\necho v1\n"), ("data/shared.pak", "v1 data")), "v1.0", DateTime.UtcNow.AddDays(-30));

            await MainWindowViewModel.Instance.Downloads.TryStartDownload(newest);
            string installation = session.InstallFolder(newest);
            string files = Path.Combine(installation, "Files");
            await TestSession.WaitUntil(() => File.Exists(Path.Combine(files, "start.sh")) && InstallViewModel.Instance.InstalledGames.Any(g => g.Key.ID == newest.ID),
                Timeout, "version 2.0 to be installed");
            File.WriteAllText(Path.Combine(files, "slot1.sav"), "level 7");

            var panel = new VersionsPanel();
            var window = new Window { Width = 420, Height = 600, Content = panel };
            try
            {
                window.Show();
                panel.Show(newest);
                Assert.True(panel.IsVisible);
                var rows = panel.Rows;
                Assert.Equal(new[] { "v2.0", "v1.0" }, rows.Select(r => r.Label));
                Assert.True(rows[0].IsNewest && rows[0].IsInstalled && !rows[0].CanInstall);
                Assert.Equal(gamevault.Localization.Loc.T("Go back to it"), rows[1].InstallText);

                await panel.InstallAsync(rows[1]);
                await TestSession.WaitUntil(() => InstalledGameState.Read(installation).Version == "v1.0", Timeout, "version 1.0 to be installed back");
                Assert.Contains((9801, 7), session.Server.VersionDownloads);// by the version's own route
                Assert.Contains("v1", File.ReadAllText(Path.Combine(files, "start.sh")));
                Assert.Equal("v1 data", File.ReadAllText(Path.Combine(files, "data", "shared.pak")));
                Assert.Equal("level 7", File.ReadAllText(Path.Combine(files, "slot1.sav")));
                // The newest is offered again (as the update button), not told as news
                Assert.True(InstalledGameState.HasUpdate(newest, installation));

                // The download, shown again with the server's default (a restart, a reload), stays the chosen version
                GameDownloadUserControl download = DownloadsViewModel.Instance.DownloadedGames.First(d => d.GetGameId() == newest.ID);
                download.Refresh(newest);
                Assert.Equal(7, ((GameDownloadViewModel)download.DataContext!).Game.DownloadVersionId);

                panel.Show(newest);
                rows = panel.Rows;
                Assert.True(rows[1].IsInstalled);
                Assert.Equal(gamevault.Localization.Loc.T("Update to it"), rows[0].InstallText);
                Assert.False(rows[0].CanDelete);// the newest stays
                Assert.True(rows[1].CanDelete);// the player is an administrator

                await panel.DeleteAsync(rows[1]);
                Assert.Contains((9801, 7), session.Server.VersionsDeleted);
                Assert.False(panel.IsVisible);// one version left
            }
            finally { window.Close(); }
        }
    }
}
