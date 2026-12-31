using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace GameVault.Uploader
{
    /// <summary>
    /// What the web page needs from the GameVault server, asked by the service (same origin for the browser, no CORS):
    /// signing in with the GameVault account, refreshing the session, and the games already on the server.
    /// </summary>
    public sealed class GameVaultProxy(HttpClient gameVault, UploaderOptions options, ILogger<GameVaultProxy> logger)
    {
        public sealed record Forwarded(int Status, string Body);

        /// <summary>The GameVault login (basic auth): the token pair, or the server's refusal.</summary>
        public async Task<Forwarded> LoginAsync(string username, string password, string? userAgent, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "api/auth/basic/login");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));
            if (!string.IsNullOrEmpty(userAgent))
                request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            return await SendAsync(request, cancellationToken);
        }

        public async Task<Forwarded> RefreshAsync(string authorization, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/refresh");
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
            return await SendAsync(request, cancellationToken);
        }

        public sealed record GameSummary(int Id, string Title, string? Version, int? Year);

        /// <summary>Games of the server matching a search, for "publish as a new version of".</summary>
        public Task<List<GameSummary>> SearchGamesAsync(string authorization, string search, CancellationToken cancellationToken) =>
            GamesAsync(authorization, $"api/games?search={Uri.EscapeDataString(search)}&limit=10", cancellationToken);

        /// <summary>All the games of the server, by their metadata's title when they have one (not their file's), for the games playable in LAN.</summary>
        public Task<List<GameSummary>> AllGamesAsync(string authorization, CancellationToken cancellationToken) =>
            GamesAsync(authorization, "api/games?limit=-1", cancellationToken, metadataTitle: true);

        private async Task<List<GameSummary>> GamesAsync(string authorization, string path, CancellationToken cancellationToken, bool metadataTitle = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
            Forwarded answer = await SendAsync(request, cancellationToken);
            var games = new List<GameSummary>();
            if (answer.Status != 200)
                return games;
            using JsonDocument json = JsonDocument.Parse(answer.Body);
            if (!json.RootElement.TryGetProperty("data", out JsonElement data))
                return games;
            foreach (JsonElement game in data.EnumerateArray())
            {
                if (game.TryGetProperty("deleted_at", out var deleted) && deleted.ValueKind != JsonValueKind.Null)
                    continue;
                int? year = game.TryGetProperty("release_date", out var date) && date.ValueKind == JsonValueKind.String && DateTime.TryParse(date.GetString(), out DateTime d) ? d.Year : null;
                string? named = metadataTitle && game.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object
                    && metadata.TryGetProperty("title", out var metaTitle) && metaTitle.ValueKind == JsonValueKind.String ? metaTitle.GetString() : null;
                games.Add(new GameSummary(
                    game.GetProperty("id").GetInt32(),
                    !string.IsNullOrWhiteSpace(named) ? named : game.TryGetProperty("title", out var title) ? title.GetString() ?? "" : "",
                    game.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String ? version.GetString() : null,
                    year));
            }
            return games;
        }

        /// <summary>The games of the library a player has time on; null when the server did not say.</summary>
        public async Task<List<int>?> PlayedGamesAsync(string authorization, int userId, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"api/progresses?filter.user.id=$eq:{userId}&limit=-1");
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
            Forwarded answer = await SendAsync(request, cancellationToken);
            if (answer.Status != 200)
                return null;
            try
            {
                using JsonDocument json = JsonDocument.Parse(answer.Body);
                return json.RootElement.GetProperty("data").EnumerateArray()
                    .Where(progress => progress.TryGetProperty("minutes_played", out JsonElement minutes) && minutes.ValueKind == JsonValueKind.Number && minutes.GetInt32() > 0
                        && progress.TryGetProperty("game", out JsonElement game) && game.ValueKind == JsonValueKind.Object)
                    .Select(progress => progress.GetProperty("game").GetProperty("id").GetInt32())
                    .ToList();
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                logger.LogWarning(ex, "The games played by the player {User} could not be read", userId);
                return null;
            }
        }

        /// <summary>Every player's time on every game of the library (the year's recap); null when the server did not say.</summary>
        public async Task<List<YearRecap.PcProgress>?> ProgressesAsync(string authorization, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "api/progresses?limit=-1");
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
            Forwarded answer = await SendAsync(request, cancellationToken);
            if (answer.Status != 200)
                return null;
            try
            {
                using JsonDocument json = JsonDocument.Parse(answer.Body);
                static DateTime? Date(JsonElement e, string name) => e.TryGetProperty(name, out var d) && d.ValueKind == JsonValueKind.String && DateTime.TryParse(d.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime at) ? at : null;
                return json.RootElement.GetProperty("data").EnumerateArray()
                    .Where(p => (!p.TryGetProperty("deleted_at", out var deleted) || deleted.ValueKind == JsonValueKind.Null)
                        && p.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object
                        && p.TryGetProperty("game", out var g) && g.ValueKind == JsonValueKind.Object)
                    .Select(p => new YearRecap.PcProgress(
                        p.GetProperty("user").GetProperty("id").GetInt32(),
                        p.GetProperty("user").TryGetProperty("username", out var name) ? name.GetString() ?? "" : "",
                        p.GetProperty("game").GetProperty("id").GetInt32(),
                        p.GetProperty("game").TryGetProperty("title", out var title) ? title.GetString() ?? "" : "",
                        p.TryGetProperty("minutes_played", out var minutes) && minutes.ValueKind == JsonValueKind.Number ? minutes.GetInt32() : 0,
                        Date(p, "created_at"),
                        Date(p, "last_played_at")))
                    .ToList();
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                logger.LogWarning(ex, "The play times could not be read");
                return null;
            }
        }

        /// <summary>One game of the server, null when there is none (the game asked from the GameVault web page).</summary>
        /// <param name="metadataTitle">By its metadata's title when it has one (as PCGamingWiki names it), not its file's.</param>
        public async Task<GameSummary?> GetGameAsync(string authorization, int id, CancellationToken cancellationToken, bool metadataTitle = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"api/games/{id}");
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
            Forwarded answer = await SendAsync(request, cancellationToken);
            if (answer.Status != 200)
                return null;
            using JsonDocument game = JsonDocument.Parse(answer.Body);
            string? named = metadataTitle && game.RootElement.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object
                && metadata.TryGetProperty("title", out var metaTitle) && metaTitle.ValueKind == JsonValueKind.String ? metaTitle.GetString() : null;
            return new GameSummary(id, !string.IsNullOrWhiteSpace(named) ? named : game.RootElement.TryGetProperty("title", out var title) ? title.GetString() ?? "" : "", null, null);
        }

        /// <summary>The account of this name that waits for its activation (made by a sign up or a first SSO sign-in), as an administrator; null when none.</summary>
        public async Task<(int Id, string Username)?> PendingUserAsync(string username, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "api/users");
            request.Headers.TryAddWithoutValidation("X-Api-Key", options.GameVaultApiKey);
            Forwarded answer = await SendAsync(request, cancellationToken);
            if (answer.Status != 200)
                throw new HttpRequestException($"The GameVault server answered {answer.Status} to the list of its users.");
            using JsonDocument users = JsonDocument.Parse(answer.Body);
            foreach (JsonElement user in users.RootElement.EnumerateArray())
            {
                if (user.TryGetProperty("deleted_at", out var deleted) && deleted.ValueKind != JsonValueKind.Null
                    || !user.TryGetProperty("activated", out var activated) || activated.ValueKind != JsonValueKind.False)
                    continue;
                string name = user.TryGetProperty("username", out var value) ? value.GetString() ?? "" : "";
                if (string.Equals(name, username.Trim(), StringComparison.OrdinalIgnoreCase))
                    return (user.GetProperty("id").GetInt32(), name);
            }
            return null;
        }

        public async Task ActivateAsync(int userId, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, $"api/users/{userId}")
            {
                Content = new StringContent("{\"activated\":true}", Encoding.UTF8, "application/json"),
            };
            request.Headers.TryAddWithoutValidation("X-Api-Key", options.GameVaultApiKey);
            Forwarded answer = await SendAsync(request, cancellationToken);
            if (answer.Status is < 200 or >= 300)
                throw new HttpRequestException($"The GameVault server answered {answer.Status} to the activation: {answer.Body}", null, (System.Net.HttpStatusCode)answer.Status);
        }

        private async Task<Forwarded> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                using HttpResponseMessage response = await gameVault.SendAsync(request, cancellationToken);
                return new Forwarded((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                logger.LogWarning(ex, "The GameVault server could not be reached");
                return new Forwarded(StatusCodes.Status502BadGateway, JsonSerializer.Serialize(new { message = "The game server could not be reached." }));
            }
        }
    }
}
