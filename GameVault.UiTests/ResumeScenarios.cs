using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.UserControls;
using gamevault.ViewModels;

namespace GameVault.UiTests
{
    /// <summary>"Resume on another device": the card of a game left elsewhere, the takeover of one still running, and this device giving its game away.</summary>
    public class ResumeScenarios
    {
        private static string SessionJson(string platform, bool running, bool exact = false, bool canHandOff = true, string device = "pc-salon-0001") => JsonSerializer.Serialize(new
        {
            deviceId = device, deviceName = "PC-SALON", platform, romId = 4242, name = "Pokémon Émeraude", platformName = "Game Boy Advance", running, exact, canHandOff,
            at = DateTimeOffset.UtcNow.AddMinutes(-4), since = DateTimeOffset.UtcNow.AddMinutes(-47),
        });

        private static async Task<FakeGameVaultServer> ServiceAsync()
        {
            var server = (await TestSession.GetAsync()).Server;
            SanctuaryService.Current = server.Url;
            server.ResumeHandoff = null;
            server.ResumeRefusal = null;
            return server;
        }

        private static async Task<ResumeCard> CardAsync()
        {
            await Resume.RefreshAsync();
            var card = new ResumeCard();
            card.Show();
            return card;
        }

        [AvaloniaFact]
        public async Task AGameLeftOnAnotherDevice_IsOffered_AtItsExactMoment_OrItsLastSave_AndCanBePutAside()
        {
            var server = await ServiceAsync();
            try
            {
                server.ResumeSession = SessionJson("gba", running: false, exact: true);
                var card = await CardAsync();
                Assert.True(card.IsVisible);
                Assert.Equal(Loc.T("Resume here"), card.FindControl<Button>("uiGo")!.Content);
                Assert.Contains("PC-SALON", card.FindControl<TextBlock>("uiInfo")!.Text);

                // A console without quick resume: its last save
                server.ResumeSession = SessionJson("n64", running: false, exact: false);
                card = await CardAsync();
                Assert.Equal(Loc.T("Resume from the last save"), card.FindControl<Button>("uiGo")!.Content);

                // Running there: taken over, or closed there first when its emulator can not be closed from here
                server.ResumeSession = SessionJson("gba", running: true);
                card = await CardAsync();
                Assert.Equal(Loc.T("Continue here"), card.FindControl<Button>("uiGo")!.Content);
                Assert.True(card.FindControl<Border>("uiLive")!.IsVisible);
                server.ResumeSession = SessionJson("gba", running: true, canHandOff: false);
                card = await CardAsync();
                Assert.False(card.FindControl<Button>("uiGo")!.IsVisible);

                // This device's own game: nothing to resume
                server.ResumeSession = SessionJson("gba", running: false, exact: true, device: RemoteInstalls.DeviceId());
                Assert.False((await CardAsync()).IsVisible);

                // Put aside: gone until another game
                server.ResumeSession = SessionJson("gba", running: false, exact: true);
                card = await CardAsync();
                Resume.Dismiss(card.Shown!);
                card.Show();
                Assert.False(card.IsVisible);
            }
            finally
            {
                server.ResumeSession = null;
                await Resume.RefreshAsync();
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task AGameRunningElsewhere_IsTakenOver_OnceThatDeviceClosedIt_OrCalledOff()
        {
            var server = await ServiceAsync();
            TimeSpan wait = Resume.WaitForOther;
            // The service has the takeover: its status set before would be lost when it comes
            Task Asked() => TestSession.WaitUntil(() => server.ResumeHandoff != null, TimeSpan.FromSeconds(10), "the takeover asked");
            try
            {
                server.ResumeSession = SessionJson("gba", running: true);
                await Resume.RefreshAsync();
                bool closing = false;
                var taking = Resume.TakeOverAsync(Resume.Last!, () => closing = true, CancellationToken.None);
                await Asked();
                Assert.Equal((RemoteInstalls.DeviceId(), Resume.DeviceName), ((string?)server.ResumeHandoff!["toDevice"], (string?)server.ResumeHandoff["toName"]));
                server.ResumeHandoff["status"] = "closing";
                await TestSession.WaitUntil(() => closing, TimeSpan.FromSeconds(10), "the other device closing the game");
                server.ResumeHandoff["status"] = "ready";
                Assert.Equal((Resume.TakeOver.Ready, (string?)null), await taking);

                // Refused by the service: said in the client's language
                server.ResumeRefusal = "The game is not running anymore.";
                Assert.Equal((Resume.TakeOver.Refused, Loc.T("The game is not running anymore.")), await Resume.TakeOverAsync(Resume.Last!, () => { }, CancellationToken.None));
                server.ResumeRefusal = null;

                // Not closed there, or its saves not sent: not played here
                server.ResumeHandoff = null;
                taking = Resume.TakeOverAsync(Resume.Last!, () => { }, CancellationToken.None);
                await Asked();
                server.ResumeHandoff!["status"] = "failed";
                Assert.Equal((Resume.TakeOver.Refused, Loc.F("{0} could not close the game and send its saves.", "PC-SALON")), await taking);

                // Called off: the other device goes on playing
                server.ResumeHandoff = null;
                using var cancel = new CancellationTokenSource();
                taking = Resume.TakeOverAsync(Resume.Last!, () => { }, cancel.Token);
                await Asked();
                cancel.CancelAfter(TimeSpan.FromMilliseconds(500));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => taking);
                await TestSession.WaitUntil(() => server.ResumeAnswers.Contains("h1:failed"), TimeSpan.FromSeconds(10), "the takeover called off");

                // Not answered: started anyway from the cloud's saves
                Resume.WaitForOther = TimeSpan.FromSeconds(2);
                server.ResumeHandoff = null;
                Assert.Equal(Resume.TakeOver.NotAnswered, (await Resume.TakeOverAsync(Resume.Last!, () => { }, CancellationToken.None)).Result);
            }
            finally
            {
                Resume.WaitForOther = wait;
                server.ResumeSession = null;
                server.ResumeHandoff = null;
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task TheGameHere_IsClosedWhenAnotherDeviceTakesIt_ThenSaidEnded()
        {
            if (OperatingSystem.IsWindows())
                return;
            var server = await ServiceAsync();
            TimeSpan every = Resume.LookEvery;
            bool cloud = SettingsViewModel.Instance.CloudSaves;
            // An emulator started under a shell, as an AppImage's program: both asked to end
            using var emulator = Process.Start(new ProcessStartInfo("sh", new[] { "-c", "sleep 60; true" }) { UseShellExecute = false })!;
            try
            {
                SettingsViewModel.Instance.CloudSaves = true;
                Resume.LookEvery = TimeSpan.FromMilliseconds(200);
                await Task.Delay(200);
                var under = Resume.Descendants(emulator.Id);
                Assert.NotEmpty(under);
                var game = new RetroGame { Id = 4242, Name = "Pokémon Émeraude", Platform = new RetroPlatform { Id = 5, Slug = "gba", Name = "Game Boy Advance" } };
                while (server.ResumeSaid.TryDequeue(out _)) { }
                server.ResumePending = (RemoteInstalls.DeviceId(), "h2", "Pixel 8");
                Resume.Started(game, () => Resume.CloseAsync(emulator));

                using (var exited = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                    await emulator.WaitForExitAsync(exited.Token);
                await Resume.ClosedAsync(game);
                Assert.All(under, pid => Assert.False(Directory.Exists($"/proc/{pid}")));
                Assert.Contains("h2:closing", server.ResumeAnswers);
                Assert.True(JsonDocument.Parse(server.ResumeSaid.First()).RootElement.GetProperty("running").GetBoolean());

                await Resume.EndedAsync(game);
                JsonElement ended = JsonDocument.Parse(server.ResumeSaid.Last()).RootElement;
                Assert.Equal((false, "gba", 4242, true), (ended.GetProperty("running").GetBoolean(), ended.GetProperty("platform").GetString(), ended.GetProperty("romId").GetInt32(), ended.GetProperty("canHandOff").GetBoolean()));
                Assert.Equal(Loc.F("Your game goes on on {0}: it was closed here and its saves were sent.", "Pixel 8"), MainWindowViewModel.Instance.AppBarText);
            }
            finally
            {
                if (!emulator.HasExited)
                    emulator.Kill(entireProcessTree: true);
                Resume.LookEvery = every;
                SettingsViewModel.Instance.CloudSaves = cloud;
                server.ResumePending = null;
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }
    }
}
