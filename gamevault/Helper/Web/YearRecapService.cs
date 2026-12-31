using GameVault.Core;
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    public sealed class YearRecap
    {
        [JsonPropertyName("year")] public int Year { get; set; }
        [JsonPropertyName("minutes")] public int Minutes { get; set; }
        [JsonPropertyName("pcMinutes")] public int PcMinutes { get; set; }
        [JsonPropertyName("retroMinutes")] public int RetroMinutes { get; set; }
        [JsonPropertyName("games")] public int Games { get; set; }
        [JsonPropertyName("top")] public List<RecapGame> Top { get; set; } = new();
        [JsonPropertyName("biggestWeek")] public RecapWeek? BiggestWeek { get; set; }
        [JsonPropertyName("challenges")] public int Challenges { get; set; }
        [JsonPropertyName("achievements")] public int Achievements { get; set; }
        [JsonPropertyName("rank")] public int Rank { get; set; }
        [JsonPropertyName("players")] public int Players { get; set; }
        [JsonPropertyName("leaders")] public List<RecapLeader> Leaders { get; set; } = new();
    }

    public sealed class RecapGame
    {
        [JsonPropertyName("key")] public string Key { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("minutes")] public int Minutes { get; set; }
    }

    public sealed class RecapWeek
    {
        [JsonPropertyName("week")] public string Week { get; set; } = "";
        [JsonPropertyName("startsAt")] public DateTime StartsAt { get; set; }
        [JsonPropertyName("minutes")] public int Minutes { get; set; }
    }

    public sealed class RecapLeader
    {
        [JsonPropertyName("username")] public string Username { get; set; } = "";
        [JsonPropertyName("minutes")] public int Minutes { get; set; }
    }

    internal static class YearRecapService
    {
        /// <summary>Null when the service has none (an older one, offline).</summary>
        public static async Task<YearRecap?> RecapAsync(int year)
        {
            try { return await RetroService.TryGetAsync<YearRecap>($"/recap/{year}"); }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return null;
            }
        }
    }
}
