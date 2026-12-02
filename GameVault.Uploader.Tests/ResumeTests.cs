using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GameVault.Uploader.Tests
{
    public sealed partial class UploaderTests
    {
        private static object Played(string device, string deviceName, bool running, bool exact = false, bool canHandOff = true) => new
        {
            deviceId = device, deviceName, platform = "gba", romId = 4242, name = "Pokémon Émeraude", platformName = "Game Boy Advance", running, exact, canHandOff,
        };

        [Fact]
        public async Task ARetroGame_IsResumedOnAnotherDevice_AndTakenOverWhileItRuns_OnlyByItsPlayer()
        {
            var player = Client("user");
            var other = Client("p10");
            const string pc = "pc-salon-0001", phone = "pixel-8-0001";
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/retro/resume")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PutAsJsonAsync("/retro/resume/me", Played("x", "PC", true))).StatusCode);

            // Played on the PC: its phone sees it running, nobody else
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/retro/resume/me", Played(pc, "PC-SALON", true))).StatusCode);
            JsonElement seen = await JsonOf(await player.GetAsync("/retro/resume"));
            Assert.Equal((pc, true, "Pokémon Émeraude"), (seen.GetProperty("session").GetProperty("deviceId").GetString(), seen.GetProperty("session").GetProperty("running").GetBoolean(), seen.GetProperty("session").GetProperty("name").GetString()));
            Assert.Equal(JsonValueKind.Null, (await JsonOf(await other.GetAsync("/retro/resume"))).GetProperty("session").ValueKind);

            // The phone takes it over: the PC is told at its next look, says it closes, then that it ended
            Assert.Equal(HttpStatusCode.Conflict, (await player.PostAsJsonAsync("/retro/resume/handoff", new { deviceId = pc, deviceName = "PC-SALON" })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsJsonAsync("/retro/resume/handoff", new { deviceId = phone, deviceName = "Pixel 8" })).StatusCode);
            JsonElement asked = await JsonOf(await player.PostAsJsonAsync("/retro/resume/handoff", new { deviceId = phone, deviceName = "Pixel 8" }));
            string id = asked.GetProperty("id").GetString()!;
            Assert.Equal(HttpStatusCode.NoContent, (await player.GetAsync($"/retro/resume/handoff?device={phone}")).StatusCode);
            JsonElement pending = await JsonOf(await player.GetAsync($"/retro/resume/handoff?device={pc}"));
            Assert.Equal((id, "Pixel 8"), (pending.GetProperty("id").GetString(), pending.GetProperty("toName").GetString()));
            Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"/retro/resume/handoff/{id}", new { status = "closing" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync($"/retro/resume/handoff/{id}", new { status = "closing" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await player.GetAsync($"/retro/resume/handoff?device={pc}")).StatusCode);
            Assert.Equal("closing", (await JsonOf(await player.GetAsync("/retro/resume"))).GetProperty("handoff").GetProperty("status").GetString());

            await player.PutAsJsonAsync("/retro/resume/me", Played(pc, "PC-SALON", false, exact: true));
            seen = await JsonOf(await player.GetAsync("/retro/resume"));
            Assert.Equal(("ready", false, true), (seen.GetProperty("handoff").GetProperty("status").GetString(), seen.GetProperty("session").GetProperty("running").GetBoolean(), seen.GetProperty("session").GetProperty("exact").GetBoolean()));

            // The phone plays it: the takeover is over, the phone's game is the last one
            await player.PutAsJsonAsync("/retro/resume/me", Played(phone, "Pixel 8", true));
            seen = await JsonOf(await player.GetAsync("/retro/resume"));
            Assert.Equal(JsonValueKind.Null, seen.GetProperty("handoff").ValueKind);
            Assert.Equal(phone, seen.GetProperty("session").GetProperty("deviceId").GetString());

            // An emulator of its own can not be closed from afar
            await player.PutAsJsonAsync("/retro/resume/me", Played(phone, "Pixel 8", true, canHandOff: false));
            Assert.Equal(HttpStatusCode.Conflict, (await player.PostAsJsonAsync("/retro/resume/handoff", new { deviceId = pc, deviceName = "PC-SALON" })).StatusCode);
        }

        [Fact]
        public void AGameGoneSilent_HasEnded_AndIsForgottenAfterADay()
        {
            var store = new ResumeStore();
            DateTimeOffset start = DateTimeOffset.UtcNow;
            store.Set(7, new ResumeStore.Session("pc-salon-0001", "PC-SALON", "gba", 1, "Zelda", "GBA", true, false, true, start, start));
            Assert.True(store.Get(7, start.AddMinutes(1)).Session!.Running);
            Assert.False(store.Get(7, start + ResumeStore.RunningFresh).Session!.Running);
            Assert.Equal(ResumeStore.AskResult.NotRunning, store.Ask(7, "pixel-8-0001", "Pixel 8", start + ResumeStore.RunningFresh).Result);
            Assert.Null(store.Get(7, start + ResumeStore.KeptFor).Session);
        }
    }
}
