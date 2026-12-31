using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameVault.Uploader
{
    /// <summary>
    /// Whether a PC game plays in LAN, from its PCGamingWiki page (its "lan play" fields). The wiki's database queries
    /// need a permission: the page's text is read instead.
    /// </summary>
    public sealed partial class PcGamingWiki(HttpClient wiki, ILogger<PcGamingWiki> logger)
    {
        /// <summary>Lan: "true" or "limited" on the wiki; Players: its count, when given.</summary>
        public sealed record Detected(bool Lan, int? Players);

        [GeneratedRegex(@"^\|lan play\s*=\s*(\w*)", RegexOptions.Multiline)]
        private static partial Regex LanPlay();

        [GeneratedRegex(@"^\|lan play players\s*=\s*(\d+)", RegexOptions.Multiline)]
        private static partial Regex LanPlayers();

        /// <summary>A page of the wiki: its title, its text and its sections (none when the wiki did not give them).</summary>
        public sealed record Page(string Title, string Wikitext, List<(int Level, string Number, string Line, string Anchor)> Sections);

        /// <summary>A known problem, or an essential improvement, of a game: a section of its page.</summary>
        public sealed record Issue(string Kind, string Title, string Url);

        /// <summary>What the game page shows: the wiki's page, its problems and fixes, its Steam number (for ProtonDB).</summary>
        public sealed record Help(string Url, List<Issue> Issues, int? SteamAppId);

        /// <summary>
        /// A game's page, by its title (the wiki's redirects followed), else the wiki's search when it finds the same title
        /// but for its punctuation and case ("Ghost of Tsushima: Director's Cut", "CloverPit"). No page: not in LAN.
        /// Null when the wiki did not answer.
        /// </summary>
        public async Task<Detected?> LanAsync(string title, CancellationToken cancellationToken)
        {
            try { return Parse((await FindAsync(title, cancellationToken))?.Wikitext); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                logger.LogInformation("PCGamingWiki did not answer for {Title}: {Error}", title, ex.Message);
                return null;
            }
        }

        /// <summary>The game's problems and fixes; an empty help without its page; null when the wiki did not answer.</summary>
        public async Task<Help?> HelpAsync(string title, CancellationToken cancellationToken)
        {
            try
            {
                Page? page = await FindAsync(title, cancellationToken);
                return page == null ? new Help("", new(), null) : ParseHelp(page);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                logger.LogInformation("PCGamingWiki did not answer for {Title}: {Error}", title, ex.Message);
                return null;
            }
        }

        private async Task<Page?> FindAsync(string title, CancellationToken cancellationToken)
        {
            Page? page = await PageAsync(title, cancellationToken);
            if (page != null)
                return page;
            using JsonDocument found = JsonDocument.Parse(await wiki.GetStringAsync($"api.php?action=query&list=search&srnamespace=0&srlimit=3&format=json&formatversion=2&srsearch={Uri.EscapeDataString(title)}", cancellationToken));
            string? same = found.RootElement.GetProperty("query").GetProperty("search").EnumerateArray()
                .Select(r => r.GetProperty("title").GetString()).FirstOrDefault(t => t != null && Letters(t) == Letters(title));
            return same != null ? await PageAsync(same, cancellationToken) : null;
        }

        private async Task<Page?> PageAsync(string page, CancellationToken cancellationToken)
        {
            using JsonDocument json = JsonDocument.Parse(await wiki.GetStringAsync($"api.php?action=parse&prop=wikitext%7Csections&redirects=1&format=json&formatversion=2&page={Uri.EscapeDataString(page)}", cancellationToken));
            if (!json.RootElement.TryGetProperty("parse", out var parsed))
                return null;
            var sections = new List<(int, string, string, string)>();
            if (parsed.TryGetProperty("sections", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (JsonElement section in list.EnumerateArray())
                    sections.Add((int.TryParse(section.GetProperty("level").ToString(), out int level) ? level : 0,
                        section.GetProperty("number").GetString() ?? "", section.GetProperty("line").GetString() ?? "", section.GetProperty("anchor").GetString() ?? ""));
            string title = parsed.TryGetProperty("title", out var named) ? named.GetString() ?? page : page;
            return new Page(title, parsed.GetProperty("wikitext").GetString() ?? "", sections);
        }

        private static string Letters(string title) => new string(title.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        public static Detected Parse(string? wikitext)
        {
            string lan = wikitext != null ? LanPlay().Match(wikitext).Groups[1].Value : "";
            Match players = wikitext != null ? LanPlayers().Match(wikitext) : Match.Empty;
            return new Detected(lan is "true" or "limited", players.Success && int.TryParse(players.Groups[1].Value, out int count) ? count : null);
        }

        [GeneratedRegex(@"^\|steam appid\s*=\s*(\d+)", RegexOptions.Multiline)]
        private static partial Regex SteamAppId();

        [GeneratedRegex("<[^>]+>")]
        private static partial Regex Tag();

        /// <summary>The sections under "Essential improvements", "Issues unresolved" and "Issues fixed", each a link to its place on the page.</summary>
        public static Help ParseHelp(Page page)
        {
            string url = "https://www.pcgamingwiki.com/wiki/" + Uri.EscapeDataString(page.Title.Replace(' ', '_')).Replace("%2F", "/");
            var kinds = new Dictionary<string, string>();
            foreach (var section in page.Sections.Where(s => s.Level == 2))
            {
                string? kind = Clean(section.Line) switch
                {
                    "Essential improvements" => "improvement",
                    "Issues unresolved" => "unresolved",
                    "Issues fixed" => "fixed",
                    _ => null,
                };
                if (kind != null)
                    kinds[section.Number] = kind;
            }
            var issues = page.Sections
                .Where(s => s.Level == 3 && s.Number.Contains('.') && kinds.ContainsKey(s.Number[..s.Number.IndexOf('.')]))
                .Select(s => new Issue(kinds[s.Number[..s.Number.IndexOf('.')]], Clean(s.Line), url + "#" + Uri.EscapeDataString(s.Anchor)))
                .ToList();
            Match steam = SteamAppId().Match(page.Wikitext);
            return new Help(url, issues, steam.Success && int.TryParse(steam.Groups[1].Value, out int appId) ? appId : null);
        }

        private static string Clean(string line) => WebUtility.HtmlDecode(Tag().Replace(line, "")).Trim();
    }
}
