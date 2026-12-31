using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using GameVault.Core;
using GameVault.Core.Library;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    public sealed class SteamFound
    {
        [JsonPropertyName("appId")] public int AppId { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("image")] public string? Image { get; set; }
    }

    public sealed class WishRelease
    {
        /// <summary>yyyy-MM-dd: the first day of what Steam says.</summary>
        [JsonPropertyName("date")] public string Date { get; set; } = "";
        /// <summary>day, month, quarter or year.</summary>
        [JsonPropertyName("precision")] public string Precision { get; set; } = "day";
    }

    public sealed class WishGame
    {
        [JsonPropertyName("appId")] public int AppId { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("image")] public string? Image { get; set; }
        [JsonPropertyName("dateText")] public string? DateText { get; set; }
        [JsonPropertyName("release")] public WishRelease? Release { get; set; }
        [JsonPropertyName("isOut")] public bool IsOut { get; set; }

        public DateTime? ReleaseDate => Release != null && DateTime.TryParseExact(Release.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at) ? at : null;
    }

    public sealed class CalendarEntry
    {
        [JsonPropertyName("game")] public WishGame Game { get; set; } = new();
        [JsonPropertyName("players")] public List<string> Players { get; set; } = new();
    }

    /// <summary>The games the player waits for (Steam's), their release dates, and the server's calendar of what everyone waits for.</summary>
    internal static class WishlistService
    {
        /// <summary>Null when the service keeps no wishlists (an older one, or off).</summary>
        public static Task<List<WishGame>?> MineAsync() => RetroService.TryGetAsync<List<WishGame>>("/wishlist");

        public static Task<List<CalendarEntry>?> CalendarAsync() => RetroService.TryGetAsync<List<CalendarEntry>>("/wishlist/calendar");

        public static async Task<List<SteamFound>> SearchAsync(string term) =>
            await RetroService.TryGetAsync<List<SteamFound>>($"/steam/search?q={Uri.EscapeDataString(term)}") ?? new();

        public static Task AddAsync(int appId) => SendAsync(HttpMethod.Put, $"/wishlist/{appId}");

        public static Task RemoveAsync(int appId) => SendAsync(HttpMethod.Delete, $"/wishlist/{appId}");

        /// <summary>A refusal throws with the service's reason, in the player's language.</summary>
        private static async Task SendAsync(HttpMethod method, string path)
        {
            using HttpResponseMessage response = await RetroService.SendAsync(method, path);
            if (response.IsSuccessStatusCode)
                return;
            string? error = null;
            try
            {
                using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                error = json.RootElement.TryGetProperty("error", out JsonElement e) ? e.GetString() : null;
            }
            catch (JsonException) { }
            throw new InvalidOperationException(error != null ? WebExceptionHelper.Translate(error) : Loc.T("The wishlist could not be changed."));
        }

        /// <summary>When it comes out, as the player reads it: "Out on 4 September 2025", "Planned for March 2027", "Date not announced yet".</summary>
        public static string When(WishGame game, DateTime today)
        {
            CultureInfo culture = CultureInfo.CurrentCulture;
            if (game.ReleaseDate is not DateTime at)
                return Loc.T(game.IsOut ? "Out" : "Date not announced yet");
            return game.Release!.Precision switch
            {
                "month" => Loc.F("Planned for {0}", at.ToString("MMMM yyyy", culture)),
                "quarter" => Loc.F("Planned for Q{0} {1}", (at.Month - 1) / 3 + 1, at.Year),
                "year" => Loc.F("Planned for {0}", at.Year),
                _ when at.Date == today.Date => Loc.T("Out today"),
                _ when at.Date < today.Date => Loc.F("Out on {0}", at.ToString("d MMMM yyyy", culture)),
                _ => Loc.F("Out on {0}", at.ToString("d MMMM yyyy", culture)) + " · " + Loc.F((at.Date - today.Date).Days == 1 ? "in {0} day" : "in {0} days", (at.Date - today.Date).Days),
            };
        }

        /// <summary>The library's game a wished game is, by its name; null when the server does not have it.</summary>
        public static async Task<Game?> InLibraryAsync(string name)
        {
            try
            {
                string json = await WebHelper.GetAsync($"{SettingsViewModel.Instance.ServerUrl}/api/games?search={Uri.EscapeDataString(name)}&limit=5");
                Game[] found = JsonSerializer.Deserialize<PaginatedData<Game>>(json)?.Data ?? Array.Empty<Game>();
                return found.FirstOrDefault(g => SameGame(g.Title, name));
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return null;
            }
        }

        /// <summary>"Hollow Knight: Silksong" is "Hollow Knight Silksong", not "Hollow Knight".</summary>
        public static bool SameGame(string? a, string? b) =>
            TitleMatching.Normalize(a) is { Length: > 0 } x && x == TitleMatching.Normalize(b);

        /// <summary>
        /// Each 15 minutes (with the new games): a wished game out since the last look is told once, with how to ask for it.
        /// The first look only remembers.
        /// </summary>
        public static async Task CheckOutAsync()
        {
            try
            {
                if (!LoginManager.Instance.IsLoggedIn() || await MineAsync() is not List<WishGame> mine)
                    return;
                string configFile = LoginManager.Instance.GetUserProfile().UserConfigFile;
                var told = Preferences.Get<List<int>>(AppConfigKey.WishlistToldOut, configFile);
                var outNow = mine.Where(w => w.IsOut).Select(w => w.AppId).ToList();
                Preferences.Set(AppConfigKey.WishlistToldOut, (told ?? new()).Union(outNow).ToList(), configFile);
                if (told == null)
                    return;
                foreach (WishGame game in mine.Where(w => w.IsOut && !told.Contains(w.AppId)).Take(3))
                {
                    if (await InLibraryAsync(game.Name) != null)
                        continue;// told when it is added
                    ToastMessageHelper.ShowAsIs(Loc.F("{0} is out", game.Name), Loc.T("From your wishlist: ask for it on SanctuaryVault."));
                }
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <summary>The games just added to the library that the player waits for.</summary>
        public static async Task<List<Game>> WishedAmongAsync(IReadOnlyList<Game> added)
        {
            try
            {
                if (added.Count == 0 || await MineAsync() is not List<WishGame> mine)
                    return new();
                return added.Where(g => mine.Any(w => SameGame(w.Name, g.Title))).ToList();
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return new();
            }
        }
    }
}
