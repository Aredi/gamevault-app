using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameVault.Uploader
{
    /// <summary>
    /// A Steam game's achievements from Steam: how many there are and how rare each one is (no key needed), with their
    /// French names and descriptions when the service has a Steam Web API key. Kept a week in memory.
    /// </summary>
    public sealed class SteamAchievements(HttpClient steam, UploaderOptions options, ILogger<SteamAchievements> logger)
    {
        public sealed record Achievement(string Name, string? DisplayName, string? Description, bool Hidden, double? Percent);

        public static readonly TimeSpan Kept = TimeSpan.FromDays(7);
        private static readonly ConcurrentDictionary<int, (DateTimeOffset At, List<Achievement> List)> cache = new();

        internal static void ClearCache() => cache.Clear();

        /// <summary>Null when Steam did not answer; empty for a game without achievements.</summary>
        public async Task<List<Achievement>?> OfAsync(int appId, CancellationToken cancellationToken)
        {
            if (cache.TryGetValue(appId, out var known) && DateTimeOffset.UtcNow - known.At < Kept)
                return known.List;
            try
            {
                var percents = new Dictionary<string, double>(StringComparer.Ordinal);
                using (HttpResponseMessage response = await steam.GetAsync($"ISteamUserStats/GetGlobalAchievementPercentagesForApp/v0002/?gameid={appId}&format=json", cancellationToken))
                {
                    // 403 with {}: a game without achievements (or unknown)
                    if (response.IsSuccessStatusCode)
                    {
                        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                        if (json.RootElement.TryGetProperty("achievementpercentages", out var root) && root.TryGetProperty("achievements", out var list))
                            foreach (JsonElement a in list.EnumerateArray())
                                percents[a.GetProperty("name").GetString() ?? ""] = a.GetProperty("percent").ValueKind == JsonValueKind.Number
                                    ? a.GetProperty("percent").GetDouble()
                                    : double.TryParse(a.GetProperty("percent").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? p : 0;
                    }
                }
                var achievements = percents.Select(p => new Achievement(p.Key, null, null, false, Math.Round(p.Value, 1))).ToList();
                if (!string.IsNullOrEmpty(options.SteamApiKey))
                {
                    using HttpResponseMessage response = await steam.GetAsync($"ISteamUserStats/GetSchemaForGame/v2/?key={Uri.EscapeDataString(options.SteamApiKey)}&appid={appId}&l=french", cancellationToken);
                    if (response.IsSuccessStatusCode)
                    {
                        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                        if (json.RootElement.TryGetProperty("game", out var game) && game.TryGetProperty("availableGameStats", out var stats) && stats.TryGetProperty("achievements", out var list))
                            achievements = list.EnumerateArray().Select(a =>
                            {
                                string name = a.GetProperty("name").GetString() ?? "";
                                return new Achievement(name,
                                    a.TryGetProperty("displayName", out var d) ? d.GetString() : null,
                                    a.TryGetProperty("description", out var t) ? t.GetString() : null,
                                    a.TryGetProperty("hidden", out var h) && h.ValueKind == JsonValueKind.Number && h.GetInt32() != 0,
                                    percents.TryGetValue(name, out double p) ? Math.Round(p, 1) : null);
                            }).ToList();
                    }
                    else
                        logger.LogWarning("Steam refused the achievements' names of {AppId} ({Status}): is STEAM_API_KEY right?", appId, (int)response.StatusCode);
                }
                cache[appId] = (DateTimeOffset.UtcNow, achievements);
                return achievements;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                logger.LogInformation("Steam did not answer for the achievements of {AppId}: {Error}", appId, ex.Message);
                return null;
            }
        }
    }

    /// <summary>The achievements each player earned in the cracked PC games, as their client reads them. One JSON file in the profiles' volume.</summary>
    public sealed class PcAchievementStore
    {
        public const int MaxPerGame = 2000;

        public sealed record Earned(
            [property: JsonPropertyName("name")] string Name,
            [property: JsonPropertyName("displayName")] string? DisplayName,
            [property: JsonPropertyName("at")] DateTime? At);

        public sealed class Game
        {
            [JsonPropertyName("total")] public int? Total { get; set; }
            [JsonPropertyName("earned")] public List<Earned> Earned { get; set; } = new();
        }

        public sealed class Player
        {
            [JsonPropertyName("username")] public string Username { get; set; } = "";
            [JsonPropertyName("games")] public Dictionary<int, Game> Games { get; set; } = new();
        }

        private readonly string file;
        private readonly ILogger<PcAchievementStore> logger;
        private readonly object gate = new();
        private Dictionary<int, Player>? data;

        public PcAchievementStore(UploaderOptions options, ILogger<PcAchievementStore> logger)
        {
            string directory = Path.Combine(options.ProfilesDirectory, "social");
            file = Path.Combine(directory, "pc-achievements.json");
            this.logger = logger;
            Enabled = ProfileStore.IsWritable(directory, out string error);
            if (!Enabled)
                logger.LogWarning("The PC games' achievements are off: {Directory} can not be written ({Error}).", directory, error);
        }

        public bool Enabled { get; }

        private Dictionary<int, Player> Loaded()
        {
            if (data != null)
                return data;
            try { data = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<int, Player>>(File.ReadAllText(file)) ?? new() : new(); }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                logger.LogError(ex, "{File} could not be read; kept as {File}.broken", file, file);
                try { File.Copy(file, file + ".broken", overwrite: true); } catch (IOException) { }
                data = new();
            }
            return data;
        }

        /// <returns>The achievements earned since the last time (for the activity), none the first time a game is told.</returns>
        public List<Earned> Set(int userId, string username, int gameId, int? total, IEnumerable<Earned> earned)
        {
            lock (gate)
            {
                var all = Loaded();
                if (!all.TryGetValue(userId, out Player? player))
                    all[userId] = player = new Player();
                player.Username = username;
                bool known = player.Games.TryGetValue(gameId, out Game? game);
                var before = game?.Earned.Select(e => e.Name).ToHashSet(StringComparer.Ordinal) ?? new();
                var now = earned.GroupBy(e => e.Name, StringComparer.Ordinal).Select(g => g.First()).Take(MaxPerGame).ToList();
                player.Games[gameId] = new Game { Total = total, Earned = now };
                string part = file + ".part";
                File.WriteAllText(part, JsonSerializer.Serialize(all));
                File.Move(part, file, overwrite: true);
                return known ? now.Where(e => !before.Contains(e.Name)).ToList() : new();
            }
        }

        public List<(int UserId, string Username, Game Game)> OfGame(int gameId)
        {
            lock (gate)
                return Loaded().Where(p => p.Value.Games.ContainsKey(gameId)).Select(p => (p.Key, p.Value.Username, p.Value.Games[gameId])).ToList();
        }

        public Player? OfPlayer(int userId)
        {
            lock (gate)
                return Loaded().GetValueOrDefault(userId);
        }
    }

    /// <summary>
    /// The cracked PC games' achievements (any signed-in player):
    /// GET /steam/achievements/{appId}         the game's achievements on Steam: their count, rarity, names (with STEAM_API_KEY)
    /// PUT /pc-achievements/{gameId}/me        {total?, earned: [{name, displayName?, at?}]}: what the player's client read
    /// GET /pc-achievements/{gameId}           every player's count on the game, and their last ones
    /// GET /pc-achievements/players/{userId}   a player's count on every game (their profile's level)
    /// </summary>
    public static class PcAchievementEndpoints
    {
        public sealed record EarnedRequest(int? Total, List<PcAchievementStore.Earned>? Earned);

        private static object Shown(int userId, string username, PcAchievementStore.Game game) => new
        {
            userId,
            username,
            earned = game.Earned.Count,
            total = game.Total,
            last = game.Earned.OrderByDescending(e => e.At ?? DateTime.MinValue).Take(3).Select(e => new { name = e.Name, displayName = e.DisplayName, at = e.At }),
        };

        public static void MapPcAchievementEndpoints(this WebApplication app)
        {
            app.MapGet("/steam/achievements/{appId:int}", async (int appId, HttpRequest request, AdminCheck users, SteamAchievements steam, CancellationToken ct) =>
            {
                var (refused, _) = await ChatEndpoints.PlayerAsync(request, users, true, "", ct);
                if (refused != null)
                    return refused;
                var list = await steam.OfAsync(appId, ct);
                if (list == null)
                    return Results.Json(new { error = "Steam did not answer, try again later." }, statusCode: StatusCodes.Status502BadGateway);
                return Results.Json(new
                {
                    total = list.Count,
                    achievements = list.Select(a => new { name = a.Name, displayName = a.DisplayName, description = a.Description, hidden = a.Hidden, percent = a.Percent }),
                });
            });

            app.MapPut("/pc-achievements/{gameId:int}/me", async (int gameId, EarnedRequest asked, HttpRequest request, AdminCheck users, PcAchievementStore store, CancellationToken ct) =>
            {
                var (refused, player) = await ChatEndpoints.PlayerAsync(request, users, store.Enabled, "The PC games' achievements are not kept by this server.", ct);
                if (refused != null)
                    return refused;
                var earned = (asked.Earned ?? new()).Where(e => !string.IsNullOrWhiteSpace(e.Name) && e.Name.Length <= 200)
                    .Select(e => e with { DisplayName = e.DisplayName?.Length > 200 ? e.DisplayName[..200] : e.DisplayName }).ToList();
                if (earned.Count > PcAchievementStore.MaxPerGame)
                    return Results.Json(new { error = $"A game has {PcAchievementStore.MaxPerGame} achievements at most." }, statusCode: StatusCodes.Status400BadRequest);
                int? total = asked.Total is > 0 and <= PcAchievementStore.MaxPerGame ? asked.Total : null;
                var fresh = store.Set(player.Id, player.User, gameId, total, earned);
                return Results.Json(new { fresh = fresh.Count });
            });

            app.MapGet("/pc-achievements/{gameId:int}", async (int gameId, HttpRequest request, AdminCheck users, PcAchievementStore store, CancellationToken ct) =>
            {
                var (refused, _) = await ChatEndpoints.PlayerAsync(request, users, store.Enabled, "The PC games' achievements are not kept by this server.", ct);
                if (refused != null)
                    return refused;
                return Results.Json(store.OfGame(gameId).Where(p => p.Game.Earned.Count > 0).OrderByDescending(p => p.Game.Earned.Count).Select(p => Shown(p.UserId, p.Username, p.Game)));
            });

            app.MapGet("/pc-achievements/players/{userId:int}", async (int userId, HttpRequest request, AdminCheck users, PcAchievementStore store, CancellationToken ct) =>
            {
                var (refused, _) = await ChatEndpoints.PlayerAsync(request, users, store.Enabled, "The PC games' achievements are not kept by this server.", ct);
                if (refused != null)
                    return refused;
                var player = store.OfPlayer(userId);
                var games = player?.Games.Where(g => g.Value.Earned.Count > 0).ToList() ?? new();
                return Results.Json(new
                {
                    earned = games.Sum(g => g.Value.Earned.Count),
                    complete = games.Count(g => g.Value.Total > 0 && g.Value.Earned.Count >= g.Value.Total),
                    games = games.Select(g => new { gameId = g.Key, earned = g.Value.Earned.Count, total = g.Value.Total }),
                });
            });
        }
    }
}
