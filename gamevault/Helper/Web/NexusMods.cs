using GameVault.Core;
using GameVault.Core.Library;
using gamevault.Helper.Integrations;
using gamevault.Localization;
using gamevault.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace gamevault.Helper
{
    /// <summary>A file's download allowed by the site for a free account: the key of its "nxm://" link.</summary>
    internal sealed record NexusLink(string Domain, int ModId, int FileId, string Key, long Expires)
    {
        /// <summary>"nxm://stardewvalley/mods/2400/files/12345?key=...&amp;expires=...&amp;user_id=..."; null when it is not one.</summary>
        public static NexusLink? Parse(string link)
        {
            Match match = Regex.Match(link.Trim(), @"^nxm://(?<domain>[a-z0-9]+)/mods/(?<mod>\d+)/files/(?<file>\d+)/?\?(?<query>.*)$", RegexOptions.IgnoreCase);
            if (!match.Success || !int.TryParse(match.Groups["mod"].Value, out int mod) || !int.TryParse(match.Groups["file"].Value, out int file))
                return null;
            var query = HttpUtility.ParseQueryString(match.Groups["query"].Value);
            return query["key"] is { Length: > 0 } key && long.TryParse(query["expires"], out long expires)
                ? new NexusLink(match.Groups["domain"].Value.ToLowerInvariant(), mod, file, key, expires)
                : null;
        }
    }

    /// <summary>
    /// Nexus Mods (nexusmods.com): the mods found without an account, their files downloaded with the player's own API
    /// key. A Premium member's file comes in one click; a free account's comes by the site's "Slow download" button,
    /// whose "nxm://" link SanctuaryVault takes, as Vortex does.
    /// </summary>
    internal sealed class NexusSource : ModSource
    {
        /// <summary>Other addresses in the tests.</summary>
        public static string Api { get; set; } = "https://api.nexusmods.com";
        public static string Site { get; set; } = "https://www.nexusmods.com";
        public const string KeyPage = "https://www.nexusmods.com/users/myaccount?tab=api";
        private const int PerPage = 20;

        private string? domain;
        private int gameId;

        public override string Id => "nexus";
        public override string Name => "Nexus Mods";
        /// <summary>"skyrimspecialedition-266" → "266", as the lists name it.</summary>
        public override string KeyOf(PcMod mod) => mod.Key[(mod.Key.LastIndexOf('-') + 1)..];
        public string? Domain => domain;

        private static string Config => LoginManager.Instance.GetUserProfile().UserConfigFile;
        public static string ApiKey => Preferences.Get(AppConfigKey.NexusApiKey, Config, true);
        /// <summary>Whether the key is a Premium member's, once it was checked; null before.</summary>
        public static bool? Premium { get; private set; }

        private static HttpRequestMessage Request(HttpMethod method, string url)
        {
            var request = new HttpRequestMessage(method, url);
            request.Headers.TryAddWithoutValidation("Application-Name", "SanctuaryVault");
            request.Headers.TryAddWithoutValidation("Application-Version", typeof(NexusSource).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
            if (ApiKey.Length > 0)
                request.Headers.TryAddWithoutValidation("apikey", ApiKey);
            return request;
        }

        private static async Task<JsonNode?> GraphAsync(string query, object variables)
        {
            using var request = Request(HttpMethod.Post, Api + "/v2/graphql");
            request.Content = new StringContent(JsonSerializer.Serialize(new { query, variables }), Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await HttpClients.Shared.SendAsync(request);
            response.EnsureSuccessStatusCode();
            JsonNode? answer = JsonNode.Parse(await response.Content.ReadAsStringAsync());
            // A refused query: said, not taken for "no mods"
            if (answer?["data"] == null && answer?["errors"]?[0]?["message"]?.GetValue<string>() is string error)
                throw new HttpRequestException("Nexus Mods: " + error);
            return answer?["data"];
        }

        /// <summary>Checks the player's key with the site and keeps it.</summary>
        /// <returns>Null when kept, else why not.</returns>
        public static async Task<string?> SetKeyAsync(string key)
        {
            key = key.Trim();
            using var request = Request(HttpMethod.Get, Api + "/v1/users/validate.json");
            request.Headers.Remove("apikey");
            request.Headers.TryAddWithoutValidation("apikey", key);
            using HttpResponseMessage response = await HttpClients.Shared.SendAsync(request);
            if ((int)response.StatusCode is 401 or 403 or 404)
                return Loc.T("Nexus Mods does not know this key: copy it again from your account's page.");
            response.EnsureSuccessStatusCode();
            var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync());
            Premium = answer?["is_premium"]?.GetValue<bool>() == true;
            Preferences.Set(AppConfigKey.NexusApiKey, key, Config, true);
            return null;
        }

        /// <summary>The key's kind, checked once a session.</summary>
        public static async Task<bool> IsPremiumAsync()
        {
            if (Premium is bool known)
                return known;
            using var request = Request(HttpMethod.Get, Api + "/v1/users/validate.json");
            using HttpResponseMessage response = await HttpClients.Shared.SendAsync(request);
            // A key taken back on the site: forgotten, asked again
            if ((int)response.StatusCode is 401 or 403)
            {
                ForgetKey();
                throw new UnauthorizedAccessException(Loc.T("Nexus Mods does not know this key: copy it again from your account's page."));
            }
            response.EnsureSuccessStatusCode();
            Premium = JsonNode.Parse(await response.Content.ReadAsStringAsync())?["is_premium"]?.GetValue<bool>() == true;
            return Premium.Value;
        }

        public static void ForgetKey()
        {
            Preferences.DeleteKey(AppConfigKey.NexusApiKey, Config);
            Premium = null;
        }

        public override async Task<bool> FindGameAsync(string game)
        {
            if (domain != null)
                return true;
            string simple = GameBanana.Simple(game);
            if (simple.Length == 0)
                return false;
            var data = await GraphAsync("query($name:String!){ games(filter:{name:[{value:$name, op: WILDCARD}]}, count: 20){ nodes{ id name domainName } } }", new { name = game.Trim() });
            var games = data?["games"]?["nodes"]?.AsArray().Select(n => (Id: n!["id"]!.GetValue<int>(), Name: n["name"]!.GetValue<string>(), Domain: n["domainName"]!.GetValue<string>())).ToList() ?? new();
            var found = games.FirstOrDefault(g => GameBanana.Simple(g.Name) == simple);
            if (found.Domain == null)
                return false;
            (domain, gameId) = (found.Domain, found.Id);
            return true;
        }

        public override async Task<(List<ModItem> Mods, bool More)> ModsAsync(string? search, int page)
        {
            bool byWords = !string.IsNullOrWhiteSpace(search);
            string byName = byWords ? ", name:[{value:$search, op: WILDCARD}]" : "";
            var data = await GraphAsync(
                $"query($domain:String!{(byWords ? ", $search:String!" : "")}, $offset:Int){{ mods(filter:{{gameDomainName:[{{value:$domain}}], adultContent:[{{value:false}}]{byName}}}, sort:[{{downloads:{{direction:DESC}}}}], count:{PerPage}, offset:$offset){{ totalCount nodes{{ modId name downloads thumbnailUrl modCategory{{name}} }} }} }}",
                new { domain, search = search?.Trim(), offset = (page - 1) * PerPage });
            var mods = data?["mods"];
            var items = mods?["nodes"]?.AsArray().Select(n => new ModItem
            {
                Id = n!["modId"]!.GetValue<int>().ToString(),
                Name = n["name"]?.GetValue<string>() ?? "",
                Image = n["thumbnailUrl"]?.GetValue<string>(),
                CategoryName = n["modCategory"]?["name"]?.GetValue<string>() ?? "",
                Score = "⬇ " + Count(n["downloads"]?.GetValue<long>() ?? 0),
            }).ToList() ?? new();
            int total = mods?["totalCount"]?.GetValue<int>() ?? 0;
            return (items, page * PerPage < total);
        }

        /// <summary>"[b]SMAPI[/b] is...&lt;br /&gt;" → "SMAPI is...": the site's tags taken off.</summary>
        internal static string Plain(string? text) =>
            Regex.Replace(Regex.Replace(HttpUtility.HtmlDecode(Regex.Replace(text ?? "", @"<br\s*/?>", "")), @"\[/?[a-z*]+(=[^\]]*)?[^\]]*\]", "", RegexOptions.IgnoreCase), @"\n{3,}", "\n\n").Trim();

        public override async Task<ModDetail?> ModAsync(ModItem mod)
        {
            int modId = int.Parse(mod.Id);
            var data = await GraphAsync(
                "query($mod:ID!, $game:ID!){ mod(modId:$mod, gameId:$game){ name summary } modFiles(modId:$mod, gameId:$game){ fileId name version category sizeInBytes date description } }",
                new { mod = modId, game = gameId });
            if (data?["mod"] is not JsonNode page)
                return null;
            // The files to play with: the main ones, then the optional ones, the newest first (not the old versions)
            var files = data["modFiles"]?.AsArray()
                .Where(f => f!["category"]?.GetValue<string>() is "MAIN" or "OPTIONAL" or "UPDATE" or "MISCELLANEOUS")
                .OrderBy(f => f!["category"]!.GetValue<string>() == "MAIN" ? 0 : 1).ThenByDescending(f => f!["date"]?.GetValue<long>() ?? 0)
                .Select(f => new ModFileItem
                {
                    Id = f!["fileId"]!.GetValue<int>().ToString(),
                    Name = f["name"]?.GetValue<string>() ?? "",
                    Size = long.TryParse(f["sizeInBytes"]?.ToString(), out long size) ? size : 0,
                    Description = Plain(f["version"]?.GetValue<string>() is { Length: > 0 } v ? Loc.F("Version {0}", v) : f["description"]?.GetValue<string>()),
                    AddedAt = f["date"]?.GetValue<long>() ?? 0,
                }).ToList() ?? new();
            return new ModDetail
            {
                Id = mod.Id,
                Name = page["name"]?.GetValue<string>() ?? mod.Name,
                Description = Plain(page["summary"]?.GetValue<string>()),
                Url = $"{Site}/{domain}/mods/{modId}",
                Files = files,
            };
        }

        /// <summary>The file's page, where a free account's "Slow download" gives SanctuaryVault its link.</summary>
        public string FilePage(ModDetail mod, ModFileItem file) => $"{Site}/{domain}/mods/{mod.Id}?tab=files&file_id={file.Id}&nmm=1";

        public override async Task<List<ModPiece>> DownloadAsync(ModDetail mod, ModFileItem file, string folder, IReadOnlySet<string> installed, IProgress<double>? progress, CancellationToken ct)
        {
            if (ApiKey.Length == 0)
                throw new InvalidOperationException(Loc.T("Nexus Mods gives its files with your API key only."));
            string url = $"{Api}/v1/games/{domain}/mods/{mod.Id}/files/{file.Id}/download_link.json"
                + (file.Raw is NexusLink link ? $"?key={Uri.EscapeDataString(link.Key)}&expires={link.Expires}" : "");
            using var request = Request(HttpMethod.Get, url);
            using HttpResponseMessage response = await HttpClients.Shared.SendAsync(request, ct);
            if ((int)response.StatusCode == 403)
                throw new InvalidOperationException(Loc.T("Nexus Mods gives a file in one click to its Premium members only: click \"Slow download\" on its page."));
            response.EnsureSuccessStatusCode();
            string? uri = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))?.AsArray().Select(n => n?["URI"]?.GetValue<string>()).FirstOrDefault(u => u != null);
            if (uri == null || !(uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith(Api, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Not a Nexus Mods download");
            Directory.CreateDirectory(folder);
            // The site's name of the file ("SMAPI 4.1.1-2400-4-1-1.zip"): its extension says how to open it
            string named = Uri.UnescapeDataString(Path.GetFileName(new Uri(uri).AbsolutePath));
            string archive = Path.Combine(folder, GameVault.Core.Retro.SwitchMods.FolderName(Path.GetFileNameWithoutExtension(named)) + Path.GetExtension(named));
            await RetroArchManager.DownloadAsync(uri, archive, done => progress?.Report(Math.Min(1, done)), ct);
            return new() { new(archive, new PcMod { Source = Id, Key = $"{domain}-{mod.Id}", FileId = int.Parse(file.Id), Name = mod.Name }, false) };
        }

        /// <summary>The mod whose "Slow download" the player is to click, with what installs it once its link comes.</summary>
        private static (string Domain, int ModId, Func<NexusLink, Task> Install)? expected;

        public static void Expect(string domain, int modId, Func<NexusLink, Task> install) => expected = (domain, modId, install);

        public static void StopExpecting(Func<NexusLink, Task> install)
        {
            if (expected?.Install == install)
                expected = null;
        }

        /// <summary>An "nxm://" link the browser gave: installed when it is the mod expected, else the player is told where to start.</summary>
        public static async Task ReceivedAsync(string text)
        {
            NexusLink? link = NexusLink.Parse(text);
            if (link == null)
                return;
            if (expected is { } wait && wait.Domain == link.Domain && wait.ModId == link.ModId)
            {
                expected = null;
                await wait.Install(link);
                return;
            }
            ViewModels.MainWindowViewModel.Instance.AppBarText = Loc.T("Open the game's mods in SanctuaryVault, then click Install on the Nexus Mods file.");
        }
    }
}
