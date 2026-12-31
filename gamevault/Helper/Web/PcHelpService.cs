using GameVault.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    public sealed class PcGameHelp
    {
        [JsonPropertyName("wiki")] public string? Wiki { get; set; }
        [JsonPropertyName("issues")] public List<PcGameIssue> Issues { get; set; } = new();
        [JsonPropertyName("steamAppId")] public int? SteamAppId { get; set; }
        [JsonPropertyName("protonDb")] public ProtonDbRating? ProtonDb { get; set; }
        [JsonPropertyName("linux")] public LinuxReports Linux { get; set; } = new();
    }

    public sealed class PcGameIssue
    {
        /// <summary>"unresolved", "fixed" or "improvement".</summary>
        [JsonPropertyName("kind")] public string Kind { get; set; } = "";
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("url")] public string Url { get; set; } = "";
    }

    public sealed class ProtonDbRating
    {
        [JsonPropertyName("tier")] public string Tier { get; set; } = "";
        [JsonPropertyName("total")] public int Total { get; set; }
    }

    public sealed class LinuxReports
    {
        [JsonPropertyName("enabled")] public bool Enabled { get; set; }
        [JsonPropertyName("worked")] public int Worked { get; set; }
        [JsonPropertyName("failed")] public int Failed { get; set; }
        [JsonPropertyName("reports")] public List<LinuxReport> Reports { get; set; } = new();
        [JsonPropertyName("mine")] public LinuxReport? Mine { get; set; }
    }

    public sealed class LinuxReport
    {
        [JsonPropertyName("username")] public string Username { get; set; } = "";
        [JsonPropertyName("worked")] public bool Worked { get; set; }
        [JsonPropertyName("note")] public string? Note { get; set; }
        [JsonPropertyName("device")] public string? Device { get; set; }
        [JsonPropertyName("at")] public DateTime At { get; set; }
    }

    /// <summary>A PC game's known problems (PCGamingWiki) and how it runs on Linux (ProtonDB, the server's players), by the service.</summary>
    internal static class PcHelpService
    {
        /// <summary>Null when the service has none (an older one, offline, the wiki not answering).</summary>
        public static async Task<PcGameHelp?> HelpAsync(int gameId)
        {
            try { return await RetroService.TryGetAsync<PcGameHelp>($"/pc-games/{gameId}/help"); }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return null;
            }
        }

        public static async Task ReportAsync(int gameId, bool worked, string? note)
        {
            using HttpResponseMessage response = await RetroService.SendAsync(HttpMethod.Put, $"/pc-games/{gameId}/linux-report", RetroService.Json(new { worked, note, device = Device }));
            if (response.IsSuccessStatusCode)
                return;
            string? error = null;
            try { error = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString(); }
            catch (Exception) { }
            throw new HttpRequestException(error ?? response.ReasonPhrase, null, response.StatusCode);
        }

        /// <summary>"Steam Deck" in its Gaming Mode or on its board (Jupiter, Galileo), else "Linux".</summary>
        public static string Device
        {
            get
            {
                if (Platform.PlatformInfo.IsGamingMode)
                    return "Steam Deck";
                try
                {
                    string board = File.ReadAllText("/sys/class/dmi/id/product_name").Trim();
                    if (board is "Jupiter" or "Galileo")
                        return "Steam Deck";
                }
                catch (Exception ex) { Log.Ignored(ex); }
                return "Linux";
            }
        }
    }
}
