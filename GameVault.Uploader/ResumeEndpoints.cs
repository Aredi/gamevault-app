namespace GameVault.Uploader
{
    /// <summary>
    /// "Resume on another device" (the signed-in player's own devices only):
    /// PUT  /retro/resume/me                  {deviceId, deviceName, platform, romId, name, platformName, running, exact, canHandOff}
    /// GET  /retro/resume                     {session, handoff}: the player's last retro game and the takeover asked
    /// POST /retro/resume/handoff             {deviceId, deviceName}: this device takes over the game running elsewhere
    /// GET  /retro/resume/handoff?device=     the takeover the device playing has to do (204: none)
    /// PUT  /retro/resume/handoff/{id}        {status: closing | failed}: the device playing answers
    /// </summary>
    public static class ResumeEndpoints
    {
        public sealed record SessionRequest(string? DeviceId, string? DeviceName, string? Platform, int RomId, string? Name, string? PlatformName,
            bool Running, bool Exact, bool CanHandOff);
        public sealed record HandoffRequest(string? DeviceId, string? DeviceName);
        public sealed record HandoffReport(string? Status);

        private static IResult Bad(string error) => Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);

        private static Task<(IResult? Refused, AdminCheck.Result Player)> PlayerAsync(HttpRequest request, AdminCheck users, CancellationToken ct) =>
            ChatEndpoints.PlayerAsync(request, users, true, "", ct);

        private static string Cut(string? text, int max) => (text ?? "").Trim() is var t && t.Length > max ? t[..max] : t;

        private static object Shown(ResumeStore.Session s) => new
        {
            deviceId = s.DeviceId, deviceName = s.DeviceName, platform = s.Platform, romId = s.RomId, name = s.Name, platformName = s.PlatformName,
            running = s.Running, exact = s.Exact, canHandOff = s.CanHandOff, at = s.At, since = s.Since,
        };

        private static object Shown(ResumeStore.Handoff h) => new { id = h.Id, fromDevice = h.FromDevice, toDevice = h.ToDevice, toName = h.ToName, status = h.Status, at = h.At, platform = h.Platform, romId = h.RomId };

        public static void MapResumeEndpoints(this WebApplication app)
        {
            app.MapPut("/retro/resume/me", async (SessionRequest body, HttpRequest request, AdminCheck users, ResumeStore resume, CancellationToken ct) =>
            {
                var (refused, player) = await PlayerAsync(request, users, ct);
                if (refused != null)
                    return refused;
                string deviceName = Cut(body.DeviceName, 64), name = Cut(body.Name, 200);
                if (!RemoteInstallStore.IsValidDeviceId(body.DeviceId) || deviceName.Length == 0)
                    return Bad("A device needs an id and a name.");
                if (!RetroPlayerStore.IsValidKey($"{body.Platform}:{body.RomId}") || name.Length == 0)
                    return Bad("A retro game needs its platform, its RomM id and its name.");
                DateTimeOffset now = DateTimeOffset.UtcNow;
                resume.Set(player.Id, new ResumeStore.Session(body.DeviceId!, deviceName, body.Platform!, body.RomId, name, Cut(body.PlatformName, 80),
                    body.Running, !body.Running && body.Exact, body.CanHandOff, now, now));
                return Results.NoContent();
            });

            app.MapGet("/retro/resume", async (HttpRequest request, AdminCheck users, ResumeStore resume, CancellationToken ct) =>
            {
                var (refused, player) = await PlayerAsync(request, users, ct);
                if (refused != null)
                    return refused;
                var (session, handoff) = resume.Get(player.Id, DateTimeOffset.UtcNow);
                return Results.Json(new { session = session == null ? null : Shown(session), handoff = handoff == null ? null : Shown(handoff) });
            });

            app.MapPost("/retro/resume/handoff", async (HandoffRequest body, HttpRequest request, AdminCheck users, ResumeStore resume, CancellationToken ct) =>
            {
                var (refused, player) = await PlayerAsync(request, users, ct);
                if (refused != null)
                    return refused;
                string deviceName = Cut(body.DeviceName, 64);
                if (!RemoteInstallStore.IsValidDeviceId(body.DeviceId) || deviceName.Length == 0)
                    return Bad("A device needs an id and a name.");
                var (result, handoff) = resume.Ask(player.Id, body.DeviceId!, deviceName, DateTimeOffset.UtcNow);
                return result switch
                {
                    ResumeStore.AskResult.Asked => Results.Json(Shown(handoff!)),
                    ResumeStore.AskResult.SameDevice => Results.Json(new { error = "The game runs on this device." }, statusCode: StatusCodes.Status409Conflict),
                    ResumeStore.AskResult.Busy => Results.Json(new { error = "Another device is taking the game over." }, statusCode: StatusCodes.Status409Conflict),
                    ResumeStore.AskResult.CannotHandOff => Results.Json(new { error = "This game can not be taken over: close it on the other device." }, statusCode: StatusCodes.Status409Conflict),
                    _ => Results.Json(new { error = "The game is not running anymore." }, statusCode: StatusCodes.Status409Conflict),
                };
            });

            app.MapGet("/retro/resume/handoff", async (string? device, HttpRequest request, AdminCheck users, ResumeStore resume, CancellationToken ct) =>
            {
                var (refused, player) = await PlayerAsync(request, users, ct);
                if (refused != null)
                    return refused;
                if (!RemoteInstallStore.IsValidDeviceId(device))
                    return Bad("A device needs an id and a name.");
                return resume.PendingFor(player.Id, device!, DateTimeOffset.UtcNow) is { } handoff ? Results.Json(Shown(handoff)) : Results.NoContent();
            });

            app.MapPut("/retro/resume/handoff/{id}", async (string id, HandoffReport body, HttpRequest request, AdminCheck users, ResumeStore resume, CancellationToken ct) =>
            {
                var (refused, player) = await PlayerAsync(request, users, ct);
                if (refused != null)
                    return refused;
                if (body.Status is not (ResumeStore.Closing or ResumeStore.Failed))
                    return Bad("A takeover is answered with closing or failed.");
                return resume.Report(player.Id, id, body.Status, DateTimeOffset.UtcNow)
                    ? Results.NoContent()
                    : Results.Json(new { error = "No such takeover." }, statusCode: StatusCodes.Status404NotFound);
            });
        }
    }
}
