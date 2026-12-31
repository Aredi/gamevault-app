using System.Collections.Concurrent;
using System.Text.Json;

namespace GameVault.Uploader
{
    /// <summary>A Steam game's rating on ProtonDB (how it runs on Linux and the Steam Deck), from its reports' summary.</summary>
    public sealed class ProtonDb(HttpClient protonDb, ILogger<ProtonDb> logger)
    {
        /// <summary>Tier: "platinum", "gold", "silver", "bronze", "borked" (or "pending"); Total: its reports.</summary>
        public sealed record Rating(string Tier, int Total);

        /// <summary>Null when ProtonDB has no report of it, or did not answer.</summary>
        public async Task<Rating?> RatingAsync(int steamAppId, CancellationToken cancellationToken)
        {
            try
            {
                using HttpResponseMessage response = await protonDb.GetAsync($"api/v1/reports/summaries/{steamAppId}.json", cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return null;
                using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                string? tier = json.RootElement.TryGetProperty("tier", out var t) ? t.GetString() : null;
                int total = json.RootElement.TryGetProperty("total", out var n) && n.TryGetInt32(out int count) ? count : 0;
                return string.IsNullOrEmpty(tier) ? null : new Rating(tier, total);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
            {
                logger.LogInformation("ProtonDB did not answer for {AppId}: {Error}", steamAppId, ex.Message);
                return null;
            }
        }
    }

    /// <summary>
    /// A PC game's help on its page (any signed-in player):
    /// GET /pc-games/{gameId}/help          its known problems and fixes (PCGamingWiki), how it runs on Linux (ProtonDB and the server's players)
    /// PUT /pc-games/{gameId}/linux-report  {worked, note?, device?}: whether it worked for the player on Linux or a Steam Deck
    /// The wiki's and ProtonDB's answers are kept a day.
    /// </summary>
    public static class PcGameHelpEndpoints
    {
        public sealed record LinuxReportRequest(bool Worked, string? Note, string? Device);

        public const int MaxNote = 300;
        public static readonly TimeSpan Kept = TimeSpan.FromDays(1);

        /// <summary>The wiki's and ProtonDB's answer for a game; shortcut: in memory, gone at a restart; fine for a library of hundreds of games.</summary>
        internal static readonly ConcurrentDictionary<int, (DateTimeOffset At, PcGamingWiki.Help Wiki, ProtonDb.Rating? Proton)> Cache = new();

        private static object Shown(SocialStore.LinuxReport r) => new { username = r.Username, worked = r.Worked, note = r.Note, device = r.Device, at = r.At };

        public static void MapPcGameHelpEndpoints(this WebApplication app)
        {
            app.MapGet("/pc-games/{gameId:int}/help", async (int gameId, HttpRequest request, AdminCheck users, GameVaultProxy gameVault, PcGamingWiki wiki, ProtonDb protonDb, SocialStore social, CancellationToken ct) =>
            {
                var (refused, player) = await ChatEndpoints.PlayerAsync(request, users, true, "", ct);
                if (refused != null)
                    return refused;
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (!Cache.TryGetValue(gameId, out var known) || now - known.At > Kept)
                {
                    var game = await gameVault.GetGameAsync(request.Headers.Authorization!, gameId, ct, metadataTitle: true);
                    if (string.IsNullOrWhiteSpace(game?.Title))
                        return Results.Json(new { error = "This game is not on the server." }, statusCode: StatusCodes.Status404NotFound);
                    PcGamingWiki.Help? help = await wiki.HelpAsync(game!.Title, ct);
                    if (help == null)
                        return Results.Json(new { error = "PCGamingWiki did not answer, try again later." }, statusCode: StatusCodes.Status502BadGateway);
                    ProtonDb.Rating? proton = help.SteamAppId is int appId ? await protonDb.RatingAsync(appId, ct) : null;
                    known = (now, help, proton);
                    Cache[gameId] = known;
                }
                var reports = social.Enabled ? social.LinuxReportsOf(gameId) : new();
                var mine = reports.FirstOrDefault(r => r.UserId == player.Id);
                return Results.Json(new
                {
                    wiki = string.IsNullOrEmpty(known.Wiki.Url) ? null : known.Wiki.Url,
                    issues = known.Wiki.Issues.Select(i => new { kind = i.Kind, title = i.Title, url = i.Url }),
                    steamAppId = known.Wiki.SteamAppId,
                    protonDb = known.Proton == null ? null : new { tier = known.Proton.Tier, total = known.Proton.Total },
                    linux = new
                    {
                        enabled = social.Enabled,
                        worked = reports.Count(r => r.Worked),
                        failed = reports.Count(r => !r.Worked),
                        reports = reports.Where(r => r.UserId != player.Id).Take(5).Select(Shown),
                        mine = mine == null ? null : Shown(mine),
                    },
                });
            });

            app.MapPut("/pc-games/{gameId:int}/linux-report", async (int gameId, LinuxReportRequest asked, HttpRequest request, AdminCheck users, SocialStore social, CancellationToken ct) =>
            {
                var (refused, player) = await ChatEndpoints.PlayerAsync(request, users, social.Enabled, "The Linux reports are not kept by this server.", ct);
                if (refused != null)
                    return refused;
                string? note = string.IsNullOrWhiteSpace(asked.Note) ? null : asked.Note.Trim();
                if (note?.Length > MaxNote)
                    return Results.Json(new { error = $"A note has {MaxNote} characters at most." }, statusCode: StatusCodes.Status400BadRequest);
                string? device = asked.Device is "Steam Deck" or "Linux" ? asked.Device : null;
                return Results.Json(Shown(social.SetLinuxReport(gameId, player.Id, player.User, asked.Worked, note, device)));
            });
        }
    }
}
