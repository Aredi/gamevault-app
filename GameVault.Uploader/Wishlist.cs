using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GameVault.Uploader
{
    /// <summary>
    /// Steam's store (no key needed): its search, and a game's name, picture and release date. A game's details are
    /// kept 12 hours in memory: the calendar asks for every wished game.
    /// </summary>
    public sealed class SteamStore(HttpClient store, ILogger<SteamStore> logger)
    {
        public sealed record Found(int AppId, string Name, string? Image);

        /// <summary>A release date: the first day of what Steam says ("Q2 2027": April 1st), and how precise it is.</summary>
        public sealed record Release(DateOnly Date, string Precision);

        public sealed record Details(int AppId, string Name, string? Image, bool ComingSoon, string? DateText, Release? Release);

        public static readonly TimeSpan Kept = TimeSpan.FromHours(12);
        private static readonly ConcurrentDictionary<int, (DateTimeOffset At, Details? Details)> cache = new();

        internal static void ClearCache() => cache.Clear();

        /// <summary>Null when Steam did not answer.</summary>
        public async Task<List<Found>?> SearchAsync(string term, CancellationToken cancellationToken)
        {
            try
            {
                using HttpResponseMessage response = await store.GetAsync($"api/storesearch/?term={Uri.EscapeDataString(term)}&l=french&cc=FR", cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return null;
                using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                var found = new List<Found>();
                if (json.RootElement.TryGetProperty("items", out JsonElement items))
                    foreach (JsonElement item in items.EnumerateArray())
                        if (item.TryGetProperty("type", out var type) && type.GetString() == "app" && item.TryGetProperty("id", out var id) && id.TryGetInt32(out int appId))
                            found.Add(new Found(appId, item.GetProperty("name").GetString() ?? "", item.TryGetProperty("tiny_image", out var image) ? image.GetString() : null));
                return found;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                logger.LogInformation("Steam's store did not answer the search: {Error}", ex.Message);
                return null;
            }
        }

        /// <summary>Null when Steam does not know the game, or did not answer (then it is asked again next time).</summary>
        public async Task<Details?> DetailsAsync(int appId, CancellationToken cancellationToken)
        {
            if (cache.TryGetValue(appId, out var known) && DateTimeOffset.UtcNow - known.At < Kept)
                return known.Details;
            try
            {
                using HttpResponseMessage response = await store.GetAsync($"api/appdetails?appids={appId}&l=english&cc=FR&filters=basic,release_date", cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return null;
                using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Details? details = null;
                if (json.RootElement.TryGetProperty(appId.ToString(CultureInfo.InvariantCulture), out var entry) && entry.TryGetProperty("success", out var success)
                    && success.ValueKind == JsonValueKind.True && entry.TryGetProperty("data", out var data))
                {
                    bool comingSoon = false;
                    string? text = null;
                    if (data.TryGetProperty("release_date", out var release))
                    {
                        comingSoon = release.TryGetProperty("coming_soon", out var soon) && soon.ValueKind == JsonValueKind.True;
                        text = release.TryGetProperty("date", out var date) ? date.GetString() : null;
                    }
                    details = new Details(appId, data.GetProperty("name").GetString() ?? "", data.TryGetProperty("header_image", out var image) ? image.GetString() : null,
                        comingSoon, string.IsNullOrWhiteSpace(text) ? null : text, ParseRelease(text));
                }
                cache[appId] = (DateTimeOffset.UtcNow, details);
                return details;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                logger.LogInformation("Steam's store did not answer for {AppId}: {Error}", appId, ex.Message);
                return null;
            }
        }

        private static readonly string[] DayFormats = { "d MMM, yyyy", "MMM d, yyyy", "d MMMM, yyyy", "MMMM d, yyyy", "d MMM yyyy", "MMM d yyyy" };
        private static readonly string[] MonthFormats = { "MMMM yyyy", "MMM yyyy", "MMMM, yyyy", "MMM, yyyy" };

        /// <summary>What Steam's store writes in English: "4 Sep, 2025", "Sep 4, 2025", "March 2027", "Q2 2027", "2027"; null for "Coming soon", "To be announced".</summary>
        public static Release? ParseRelease(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;
            text = text.Trim();
            CultureInfo english = CultureInfo.InvariantCulture;
            if (DateTime.TryParseExact(text, DayFormats, english, DateTimeStyles.AllowWhiteSpaces, out DateTime day))
                return new Release(DateOnly.FromDateTime(day), "day");
            if (DateTime.TryParseExact(text, MonthFormats, english, DateTimeStyles.AllowWhiteSpaces, out DateTime month))
                return new Release(new DateOnly(month.Year, month.Month, 1), "month");
            Match quarter = Regex.Match(text, @"^Q([1-4])\s*,?\s*(\d{4})$", RegexOptions.IgnoreCase);
            if (quarter.Success)
                return new Release(new DateOnly(int.Parse(quarter.Groups[2].Value, english), (int.Parse(quarter.Groups[1].Value, english) - 1) * 3 + 1, 1), "quarter");
            Match year = Regex.Match(text, @"^(\d{4})$");
            if (year.Success)
                return new Release(new DateOnly(int.Parse(year.Groups[1].Value, english), 1, 1), "year");
            return null;
        }

        /// <summary>Out by <paramref name="today"/>: Steam says it is out, or the day (or the whole month, quarter or year) has passed.</summary>
        public static bool IsOut(Details details, DateOnly today)
        {
            if (details.Release is not Release release)
                return !details.ComingSoon && details.DateText != null;
            DateOnly end = release.Precision switch
            {
                "month" => release.Date.AddMonths(1).AddDays(-1),
                "quarter" => release.Date.AddMonths(3).AddDays(-1),
                "year" => release.Date.AddYears(1).AddDays(-1),
                _ => release.Date,
            };
            return end <= today && (!details.ComingSoon || release.Precision == "day");
        }
    }

    /// <summary>The games each player is waiting for, by Steam number. One JSON file in the profiles' volume.</summary>
    public sealed class WishlistStore
    {
        public const int MaxPerPlayer = 200;

        public sealed record Wish(
            [property: JsonPropertyName("appId")] int AppId,
            [property: JsonPropertyName("name")] string Name,
            [property: JsonPropertyName("addedAt")] DateTime AddedAt);

        public sealed class Player
        {
            [JsonPropertyName("username")] public string Username { get; set; } = "";
            [JsonPropertyName("wishes")] public List<Wish> Wishes { get; set; } = new();
        }

        private readonly string file;
        private readonly ILogger<WishlistStore> logger;
        private readonly object gate = new();
        private Dictionary<int, Player>? data;

        public WishlistStore(UploaderOptions options, ILogger<WishlistStore> logger)
        {
            string directory = Path.Combine(options.ProfilesDirectory, "social");
            file = Path.Combine(directory, "wishlist.json");
            this.logger = logger;
            Enabled = ProfileStore.IsWritable(directory, out string error);
            if (!Enabled)
                logger.LogWarning("The wishlists are off: {Directory} can not be written ({Error}).", directory, error);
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

        private void Save(Dictionary<int, Player> all)
        {
            string part = file + ".part";
            File.WriteAllText(part, JsonSerializer.Serialize(all));
            File.Move(part, file, overwrite: true);
        }

        /// <returns>False when the player's list is full.</returns>
        public bool Add(int userId, string username, int appId, string name)
        {
            lock (gate)
            {
                var all = Loaded();
                if (!all.TryGetValue(userId, out Player? player))
                    all[userId] = player = new Player();
                player.Username = username;
                if (player.Wishes.Any(w => w.AppId == appId))
                    return true;
                if (player.Wishes.Count >= MaxPerPlayer)
                    return false;
                player.Wishes.Add(new Wish(appId, name, DateTime.UtcNow));
                Save(all);
                return true;
            }
        }

        public void Remove(int userId, int appId)
        {
            lock (gate)
            {
                var all = Loaded();
                if (all.TryGetValue(userId, out Player? player) && player.Wishes.RemoveAll(w => w.AppId == appId) > 0)
                    Save(all);
            }
        }

        public List<Wish> Of(int userId)
        {
            lock (gate)
                return Loaded().TryGetValue(userId, out Player? player) ? player.Wishes.ToList() : new();
        }

        /// <summary>Every wished game, with who wishes it.</summary>
        public List<(int AppId, string Name, List<string> Players)> All()
        {
            lock (gate)
                return Loaded().SelectMany(p => p.Value.Wishes.Select(w => (w, p.Value.Username))).GroupBy(x => x.w.AppId)
                    .Select(g => (g.Key, g.First().w.Name, g.Select(x => x.Username).Distinct().ToList())).ToList();
        }
    }

    /// <summary>
    /// The wishlists and the release calendar (any signed-in player):
    /// GET    /steam/search?q=           Steam's store search, to find a game
    /// GET    /wishlist                  the player's list, with each game's release date
    /// PUT    /wishlist/{appId}          adds a Steam game to it
    /// DELETE /wishlist/{appId}          removes it
    /// GET    /wishlist/calendar         every player's wished games still to come (or out this last month), by date
    /// </summary>
    public static class WishlistEndpoints
    {
        private const string Off = "The wishlists are not kept by this server.";
        /// <summary>A game out this long ago is still in the calendar: "out last week".</summary>
        public static readonly int RecentDays = 30;

        private static object Shown(SteamStore.Details? details, int appId, string name, DateOnly today) => new
        {
            appId,
            name = details?.Name is { Length: > 0 } steamName ? steamName : name,
            image = details?.Image,
            dateText = details?.DateText,
            release = details?.Release is SteamStore.Release r ? new { date = r.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), precision = r.Precision } : null,
            isOut = details != null && SteamStore.IsOut(details, today),
        };

        /// <summary>The games' details from Steam, a few at a time (its store answers about 200 asks in 5 minutes).</summary>
        private static async Task<Dictionary<int, SteamStore.Details?>> DetailsAsync(SteamStore steam, IEnumerable<int> appIds, CancellationToken ct)
        {
            var found = new ConcurrentDictionary<int, SteamStore.Details?>();
            await Parallel.ForEachAsync(appIds.Distinct(), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                async (appId, token) => found[appId] = await steam.DetailsAsync(appId, token));
            return new Dictionary<int, SteamStore.Details?>(found);
        }

        public static void MapWishlistEndpoints(this WebApplication app)
        {
            app.MapGet("/steam/search", async (string? q, HttpRequest request, AdminCheck users, SteamStore steam, CancellationToken ct) =>
            {
                var (refused, _) = await ChatEndpoints.PlayerAsync(request, users, true, "", ct);
                if (refused != null)
                    return refused;
                string term = (q ?? "").Trim();
                if (term.Length is < 2 or > 100)
                    return Results.Json(Array.Empty<object>());
                var found = await steam.SearchAsync(term, ct);
                if (found == null)
                    return Results.Json(new { error = "Steam did not answer, try again later." }, statusCode: StatusCodes.Status502BadGateway);
                return Results.Json(found.Take(10).Select(f => new { appId = f.AppId, name = f.Name, image = f.Image }));
            });

            app.MapGet("/wishlist", async (HttpRequest request, AdminCheck users, WishlistStore store, SteamStore steam, CancellationToken ct) =>
            {
                var (refused, player) = await ChatEndpoints.PlayerAsync(request, users, store.Enabled, Off, ct);
                if (refused != null)
                    return refused;
                var wishes = store.Of(player.Id);
                var details = await DetailsAsync(steam, wishes.Select(w => w.AppId), ct);
                DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
                return Results.Json(wishes.OrderByDescending(w => w.AddedAt).Select(w => Shown(details.GetValueOrDefault(w.AppId), w.AppId, w.Name, today)));
            });

            app.MapPut("/wishlist/{appId:int}", async (int appId, HttpRequest request, AdminCheck users, WishlistStore store, SteamStore steam, CancellationToken ct) =>
            {
                var (refused, player) = await ChatEndpoints.PlayerAsync(request, users, store.Enabled, Off, ct);
                if (refused != null)
                    return refused;
                // The name is Steam's: a player can not put any text in the others' calendar
                if (await steam.DetailsAsync(appId, ct) is not SteamStore.Details details || details.Name.Length == 0)
                    return Results.Json(new { error = "Steam does not know this game, or did not answer." }, statusCode: StatusCodes.Status404NotFound);
                if (!store.Add(player.Id, player.User, appId, details.Name))
                    return Results.Json(new { error = $"A wishlist holds {WishlistStore.MaxPerPlayer} games at most." }, statusCode: StatusCodes.Status400BadRequest);
                return Results.Json(Shown(details, appId, details.Name, DateOnly.FromDateTime(DateTime.UtcNow)));
            });

            app.MapDelete("/wishlist/{appId:int}", async (int appId, HttpRequest request, AdminCheck users, WishlistStore store, CancellationToken ct) =>
            {
                var (refused, player) = await ChatEndpoints.PlayerAsync(request, users, store.Enabled, Off, ct);
                if (refused != null)
                    return refused;
                store.Remove(player.Id, appId);
                return Results.Json(new { });
            });

            app.MapGet("/wishlist/calendar", async (HttpRequest request, AdminCheck users, WishlistStore store, SteamStore steam, CancellationToken ct) =>
            {
                var (refused, _) = await ChatEndpoints.PlayerAsync(request, users, store.Enabled, Off, ct);
                if (refused != null)
                    return refused;
                var wished = store.All();
                var details = await DetailsAsync(steam, wished.Select(w => w.AppId), ct);
                DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
                var shown = wished.Select(w => (Wish: w, Details: details.GetValueOrDefault(w.AppId)))
                    // To come, or out this last month (by its day): the others are in everyone's list, not the calendar
                    .Where(x => x.Details != null && (!SteamStore.IsOut(x.Details, today)
                        || x.Details.Release is { Precision: "day" } r && r.Date >= today.AddDays(-RecentDays)))
                    .OrderBy(x => x.Details!.Release == null ? 1 : 0).ThenBy(x => x.Details!.Release?.Date).ThenByDescending(x => x.Wish.Players.Count)
                    .Select(x => new
                    {
                        game = Shown(x.Details, x.Wish.AppId, x.Wish.Name, today),
                        players = x.Wish.Players,
                    });
                return Results.Json(shown);
            });
        }
    }
}
