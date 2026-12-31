using gamevault.Helper.Integrations;
using gamevault.Localization;
using GameVault.Core;
using GameVault.Core.CloudSaves;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    public sealed class SteamAchievementList
    {
        [JsonPropertyName("total")] public int Total { get; set; }
        [JsonPropertyName("achievements")] public List<SteamAchievementInfo> Achievements { get; set; } = new();
    }

    public sealed class SteamAchievementInfo
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("displayName")] public string? DisplayName { get; set; }
        [JsonPropertyName("description")] public string? Description { get; set; }
        [JsonPropertyName("hidden")] public bool Hidden { get; set; }
        [JsonPropertyName("percent")] public double? Percent { get; set; }
    }

    public sealed class PcAchievementsOfPlayer
    {
        [JsonPropertyName("userId")] public int UserId { get; set; }
        [JsonPropertyName("username")] public string Username { get; set; } = "";
        [JsonPropertyName("earned")] public int Earned { get; set; }
        [JsonPropertyName("total")] public int? Total { get; set; }
    }

    public sealed class PcAchievementsTotal
    {
        [JsonPropertyName("earned")] public int Earned { get; set; }
        [JsonPropertyName("complete")] public int Complete { get; set; }
    }

    /// <summary>A cracked game's achievements as shown: the crack's files, named by the crack or Steam, with Steam's rarity.</summary>
    public sealed record PcAchievementsView(int GameId, List<CrackAchievement> All, int Total, IReadOnlyDictionary<string, double> Percents)
    {
        public int Earned => All.Count(a => a.EarnedAt != null);
    }

    /// <summary>
    /// The cracked PC games' achievements: read from the crack's files, named and counted with Steam's list (the
    /// service), told to the other players, and a notification for each one earned while a game runs.
    /// </summary>
    internal static class PcAchievementsService
    {
        private static readonly ConcurrentDictionary<string, SteamAchievementList?> steam = new();
        /// <summary>How an achievement earned is told (a notification; the tests listen).</summary>
        internal static Action<string, string> Tell = (title, message) => ToastMessageHelper.ShowAsIs(title, message);
        /// <summary>What was earned at the last look, by game: what is new since is told.</summary>
        private static readonly ConcurrentDictionary<int, HashSet<string>> seen = new();

        /// <summary>The game's achievements on this computer; null when its crack keeps none the client knows, or it is not installed here.</summary>
        public static async Task<PcAchievementsView?> ReadAsync(int gameId, string installation)
        {
            if (SaveGameHelper.WindowsFoldersOf(installation) is not WindowsFolders windows)
                return null;
            if (await Task.Run(() => CrackAchievements.Of(installation, windows)) is not var (appId, all))
                return null;
            SteamAchievementList? list = await SteamAsync(appId);
            var percents = list?.Achievements.Where(a => a.Percent != null).GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First().Percent!.Value) ?? new();
            if (list != null)
            {
                // Steam's names first (in French: the crack's are often in English); Steam's list for the ones never earned
                var byName = list.Achievements.GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First());
                var known = all.Select(a => a.Name).ToHashSet();
                all = all.Select(a => byName.TryGetValue(a.Name, out var s) && s.DisplayName != null
                    ? a with { DisplayName = s.DisplayName, Description = s.Description ?? a.Description, Hidden = a.Hidden || s.Hidden } : a).ToList();
                all.AddRange(list.Achievements.Where(s => !known.Contains(s.Name))
                    .Select(s => new CrackAchievement(s.Name, s.DisplayName ?? CrackAchievements.Pretty(s.Name), s.Description, s.Hidden, null)));
            }
            int total = Math.Max(all.Count, list?.Total ?? 0);
            if (total == 0)
                return null;
            return new PcAchievementsView(gameId, all, total, percents);
        }

        private static async Task<SteamAchievementList?> SteamAsync(string appId)
        {
            if (steam.TryGetValue(appId, out var known))
                return known;
            try
            {
                var list = await RetroService.TryGetAsync<SteamAchievementList>($"/steam/achievements/{appId}");
                if (list != null)
                    steam[appId] = list;
                return list;
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return null;
            }
        }

        /// <summary>
        /// Looks at a game's achievements (each minute it runs, and when it closes): the ones earned since the last look
        /// are told by a notification, and the list sent to the service. The first look only remembers.
        /// </summary>
        public static async Task CheckAsync(int gameId, string installation, string title)
        {
            try
            {
                PcAchievementsView? view = await ReadAsync(gameId, installation);
                if (view == null)
                    return;
                var earned = view.All.Where(a => a.EarnedAt != null).ToList();
                var names = earned.Select(a => a.Name).ToHashSet();
                bool first = !seen.TryGetValue(gameId, out var before);
                seen[gameId] = names;
                if (first)
                {
                    await SendAsync(view);
                    return;
                }
                var fresh = earned.Where(a => !before!.Contains(a.Name)).ToList();
                if (fresh.Count == 0)
                    return;
                foreach (CrackAchievement a in fresh.Take(3))
                    Tell(Loc.T("Achievement unlocked"), $"{a.DisplayName} · {title}");
                if (fresh.Count > 3)
                    Tell(Loc.T("Achievement unlocked"), Loc.F("And {0} more in {1}", fresh.Count - 3, title));
                await SendAsync(view);
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        public static async Task SendAsync(PcAchievementsView view)
        {
            try
            {
                var earned = view.All.Where(a => a.EarnedAt != null)
                    .Select(a => new { name = a.Name, displayName = a.DisplayName, at = a.EarnedAt == DateTime.MinValue ? (DateTime?)null : a.EarnedAt });
                using HttpResponseMessage response = await RetroService.SendAsync(HttpMethod.Put, $"/pc-achievements/{view.GameId}/me", RetroService.Json(new { total = view.Total, earned }));
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        public static async Task<List<PcAchievementsOfPlayer>> OfGameAsync(int gameId)
        {
            try { return await RetroService.TryGetAsync<List<PcAchievementsOfPlayer>>($"/pc-achievements/{gameId}") ?? new(); }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return new();
            }
        }

        public static async Task<PcAchievementsTotal> OfPlayerAsync(int userId)
        {
            try { return await RetroService.TryGetAsync<PcAchievementsTotal>($"/pc-achievements/players/{userId}") ?? new(); }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return new();
            }
        }
    }
}
