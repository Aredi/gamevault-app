using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GameVault.Uploader;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace GameVault.Uploader.Tests
{
    /// <summary>Answers /api/users/me like the GameVault server: tokens "admin" and "user" are known.</summary>
    internal sealed class FakeGameVault : HttpMessageHandler
    {
        public int Calls;
        /// <summary>The accounts activated by the service, with the administrator's API key "admin-key".</summary>
        public readonly List<int> Activated = new();
        /// <summary>The players' progresses asked for; answered 500 while <see cref="ProgressesDown"/>.</summary>
        public int ProgressCalls;
        public bool ProgressesDown;
        /// <summary>When set, the activations are answered this, without activating.</summary>
        public HttpStatusCode? ActivationAnswer;
        /// <summary>Activates, then answers 500: the answer is lost.</summary>
        public bool ActivationAnswerLost;
        /// <summary>The list of the users answers 500 after this many reads.</summary>
        public int? UsersDownAfter;
        /// <summary>How long an activation takes.</summary>
        public TimeSpan ActivationDelay;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            string path = request.RequestUri!.AbsolutePath;
            // Sign-in: "admin:secret" is the only valid account
            if (path.EndsWith("/api/auth/basic/login"))
                return Task.FromResult(request.Headers.Authorization?.Parameter == Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("admin:secret"))
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token = "admin", refresh_token = "refresh-admin" }) }
                    : new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = JsonContent.Create(new { message = "Unauthorized" }) });
            if (path.EndsWith("/api/auth/refresh"))
                return Task.FromResult(request.Headers.Authorization?.Parameter == "refresh-admin"
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token = "admin", refresh_token = "refresh-admin" }) }
                    : new HttpResponseMessage(HttpStatusCode.Unauthorized));
            // Users: "newbie" (11) waits for its activation, "player" is active, "gone" (13) waits but was deleted
            if (path.EndsWith("/api/users") && request.Method == HttpMethod.Get && UsersDownAfter is int left && (UsersDownAfter = left - 1) < 0)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            if (path.EndsWith("/api/users") && request.Method == HttpMethod.Get)
                return Task.FromResult(!request.Headers.TryGetValues("X-Api-Key", out var key) || key.Single() != "admin-key"
                    ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    : new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new object[]
                        {
                            new { id = 2, username = "player", activated = true, deleted_at = (string?)null },
                            new { id = 11, username = "Newbie", activated = Activated.Contains(11), deleted_at = (string?)null },
                            new { id = 13, username = "gone", activated = false, deleted_at = "2025-01-01T00:00:00.000Z" },
                        }),
                    });
            if (path.StartsWith("/api/users/") && request.Method == HttpMethod.Put && ActivationAnswer is HttpStatusCode answer)
                return Task.FromResult(new HttpResponseMessage(answer) { Content = JsonContent.Create(new { message = "No" }) });
            if (path.StartsWith("/api/users/") && request.Method == HttpMethod.Put && request.Headers.TryGetValues("X-Api-Key", out var admin) && admin.Single() == "admin-key")
            {
                lock (Activated)
                    Activated.Add(int.Parse(path["/api/users/".Length..]));
                if (ActivationAnswerLost)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
                return Task.Delay(ActivationDelay, cancellationToken).ContinueWith(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { }) }, TaskScheduler.Default);
            }
            // The player 2 played the game 5 before; the game 6 was only opened
            if (path.EndsWith("/api/progresses") && Interlocked.Increment(ref ProgressCalls) is var _ && ProgressesDown)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            // Everybody's (the year's recap): the player 2 and Peach (3) this year, a deleted one
            if (path.EndsWith("/api/progresses") && !request.RequestUri.Query.Contains("filter", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        data = new object[]
                        {
                            new { minutes_played = 90, created_at = $"{DateTime.UtcNow.Year}-01-05T10:00:00.000Z", last_played_at = $"{DateTime.UtcNow.Year}-01-06T10:00:00.000Z", deleted_at = (string?)null, user = new { id = 2, username = "player" }, game = new { id = 5, title = "Escape from Duckov" } },
                            new { minutes_played = 300, created_at = $"{DateTime.UtcNow.Year}-02-05T10:00:00.000Z", last_played_at = $"{DateTime.UtcNow.Year}-02-06T10:00:00.000Z", deleted_at = (string?)null, user = new { id = 3, username = "Peach" }, game = new { id = 6, title = "Prey" } },
                            new { minutes_played = 999, created_at = $"{DateTime.UtcNow.Year}-02-05T10:00:00.000Z", last_played_at = $"{DateTime.UtcNow.Year}-02-06T10:00:00.000Z", deleted_at = "2026-03-01T00:00:00.000Z", user = new { id = 2, username = "player" }, game = new { id = 7, title = "Old" } },
                        },
                    }),
                });
            if (path.EndsWith("/api/progresses"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        data = request.RequestUri.Query.Contains("eq:2", StringComparison.Ordinal) || request.RequestUri.Query.Contains("eq%3A2", StringComparison.Ordinal)
                            ? new object[] { new { minutes_played = 30, game = new { id = 5 } }, new { minutes_played = 0, game = new { id = 6 } } }
                            : Array.Empty<object>(),
                    }),
                });
            if (path.EndsWith("/api/games/8"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 8, title = "Hades" }) });
            if (path.EndsWith("/api/games/9"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 9, title = "ELDEN RING (W_P)", metadata = new { title = "Elden Ring" } }) });
            if (path.EndsWith("/api/games/6"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 6, title = "Prey" }) });
            if (path.EndsWith("/api/games") && request.Headers.Authorization?.Parameter == "admin")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        data = new object[]
                        {
                            new { id = 5, title = "Escape from Duckov", version = (string?)null, release_date = (string?)null, deleted_at = (string?)null, metadata = new { title = "Escape From Duckov" } },
                            new { id = 6, title = "Prey", version = "v1.0", release_date = "2017-01-01T00:00:00.000Z", deleted_at = (string?)null },
                            new { id = 7, title = "Old", version = (string?)null, release_date = (string?)null, deleted_at = "2025-01-01T00:00:00.000Z" },
                        },
                    }),
                });
            string token = request.Headers.Authorization?.Parameter ?? "";
            object? user = token switch
            {
                "admin" => new { id = 1, username = "admin", role = 3 },
                "user" => new { id = 2, username = "player", role = 1 },
                // More players: "p10" is the player 10
                _ when token.StartsWith('p') && int.TryParse(token[1..], out int n) => new { id = n, username = token, role = 1 },
                _ => null,
            };
            return Task.FromResult(user == null
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(user) });
        }
    }

    /// <summary>PCGamingWiki's pages: Escape from Duckov plays in LAN with 4 players, Prey does not; its search; keeps the pages asked.</summary>
    internal sealed class FakeWiki : HttpMessageHandler
    {
        public readonly System.Collections.Concurrent.ConcurrentBag<string> Asked = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            if (query["list"] == "search")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { query = new { search = query["srsearch"]!.Contains("Duckov") ? new[] { new { title = "Escape from Duckov 2" }, new { title = "Escape from Duckov" } } : Array.Empty<object>() } }),
                });
            string title = query["page"] ?? "";
            Asked.Add(title);
            object page = title switch
            {
                "Escape from Duckov" => new { parse = new { wikitext = "{{Network/Multiplayer\n|local play           = false\n|lan play             = true\n|lan play players     = 4\n}}" } },
                "Prey" => new { parse = new { wikitext = "{{Network/Multiplayer\n|lan play             = false\n|lan play players     = \n}}" } },
                "Elden Ring" => new
                {
                    parse = new
                    {
                        title = "Elden Ring",
                        wikitext = "{{Infobox game\n|steam appid  = 1245620\n|steam appid side = \n}}",
                        sections = new object[]
                        {
                            new { level = "2", number = "3", line = "Essential improvements", anchor = "Essential_improvements" },
                            new { level = "3", number = "3.1", line = "Skip intro videos", anchor = "Skip_intro_videos" },
                            new { level = "2", number = "4", line = "Game data", anchor = "Game_data" },
                            new { level = "3", number = "4.1", line = "Save game data location", anchor = "Save_game_data_location" },
                            new { level = "2", number = "9", line = "Issues unresolved", anchor = "Issues_unresolved" },
                            new { level = "3", number = "9.1", line = "Random stutter in <i>open</i> areas", anchor = "Random_stutter_in_open_areas" },
                            new { level = "2", number = "10", line = "Issues fixed", anchor = "Issues_fixed" },
                            new { level = "3", number = "10.1", line = "Crash at Bandai Namco logo &amp; white screen", anchor = "Crash_at_Bandai_Namco_logo_&_white_screen" },
                            new { level = "4", number = "10.1.1", line = "A detail", anchor = "A_detail" },
                        },
                    },
                },
                _ => new { error = new { code = "missingtitle" } },
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(page) });
        }
    }

    /// <summary>Steam's achievements: Elden Ring (1245620) has two, a rare one; every other game none (403 with {}).</summary>
    internal sealed class FakeSteam : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.Contains("GetGlobalAchievementPercentagesForApp") && request.RequestUri.Query.Contains("gameid=1245620"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"achievementpercentages":{"achievements":[{"name":"ACH_A","percent":"74.6"},{"name":"ACH_B","percent":"2.04"}]}}"""),
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("{}") });
        }
    }

    /// <summary>
    /// Steam's store: searching "hollow" finds Hollow Knight (367520, out) and Silksong (1030300); the details of these,
    /// of a game coming next month (2000001), of one without a date (2000002) and of one out 3 months ago (2000003).
    /// </summary>
    internal sealed class FakeSteamStore : HttpMessageHandler
    {
        public static string Soon => DateTime.UtcNow.AddMonths(1).ToString("d MMM, yyyy", System.Globalization.CultureInfo.InvariantCulture);
        private static string Old => DateTime.UtcNow.AddMonths(-3).ToString("d MMM, yyyy", System.Globalization.CultureInfo.InvariantCulture);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath, query = request.RequestUri.Query;
            if (path == "/api/storesearch/")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"total":3,"items":[{"type":"app","name":"Hollow Knight","id":367520,"tiny_image":"https://img/367520.jpg"},{"type":"app","name":"Hollow Knight: Silksong","id":1030300},{"type":"sub","name":"Bundle","id":5}]}"""),
                });
            var games = new Dictionary<string, (string Name, bool Soon, string Date)>
            {
                ["367520"] = ("Hollow Knight", false, "24 Feb, 2017"),
                ["2000001"] = ("Next Month", true, Soon),
                ["2000002"] = ("Someday", true, "Coming soon"),
                ["2000003"] = ("Old News", false, Old),
            };
            var id = System.Text.RegularExpressions.Regex.Match(query, @"appids=(\d+)").Groups[1].Value;
            if (path == "/api/appdetails" && games.TryGetValue(id, out var game))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new Dictionary<string, object>
                    {
                        [id] = new { success = true, data = new { name = game.Name, header_image = $"https://img/{id}.jpg", release_date = new { coming_soon = game.Soon, date = game.Date } } },
                    }),
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new Dictionary<string, object> { [id] = new { success = false } }) });
        }
    }

    /// <summary>ProtonDB's summaries: Elden Ring (1245620) is gold, every other game has no report.</summary>
    internal sealed class FakeProtonDb : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(request.RequestUri!.AbsolutePath == "/api/v1/reports/summaries/1245620.json"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { bestReportedTier = "platinum", tier = "gold", total = 2116 }) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>The ZeroTier controller's API: keeps the calls it receives (with the "zt-secret" token), makes networks.</summary>
    internal sealed class FakeZeroTier : HttpMessageHandler
    {
        public readonly List<string> Calls = new();
        /// <summary>"DELETE /controller/network/..." calls answered 404: deleted on the controller already.</summary>
        public readonly HashSet<string> Gone = new();
        private int networks;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.Headers.TryGetValues("X-ZT1-Auth", out var token) || token.Single() != "zt-secret")
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            string path = request.RequestUri!.AbsolutePath;
            string call = $"{request.Method} {path} {(request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken))}".TrimEnd();
            lock (Calls)
                Calls.Add(call);
            if (Gone.Contains($"{request.Method} {path}"))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (path == "/status")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { address = "c4576f0616" }) };
            if (request.Method == HttpMethod.Post && path == "/controller/network/c4576f0616______")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = $"c4576f061600000{Interlocked.Increment(ref networks)}" }) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    /// <summary>The RomM-ComM bot's requests API: keeps what it receives, answers with the requester's list.</summary>
    internal sealed class FakeRequestsBot : HttpMessageHandler
    {
        public readonly List<string> Received = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Parameter != "bot-key")
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            Received.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {(request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken))}");
            return request.Method == HttpMethod.Post
                ? new HttpResponseMessage(HttpStatusCode.Created) { Content = JsonContent.Create(new { result = "created", request_id = 12 }) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { new { id = 12, game_name = "Hades", status = "pending" } }) };
        }
    }

    /// <summary>RomM: one platform with one game, a cover, and the game's file sent in parts.</summary>
    /// <summary>ScreenScraper and SteamGridDB, as the service asks them for logos.</summary>
    internal sealed class FakeLogos : HttpMessageHandler
    {
        public readonly List<string> Asked = new();

        /// <summary>A PNG's first bytes, then what tells which one it is.</summary>
        public static byte[] Png(byte id) => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, id };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            lock (Asked)
                Asked.Add(uri.Host + uri.AbsolutePath);
            HttpResponseMessage answer;
            if (uri.Host == "neoclone.screenscraper.fr" && uri.Query.Contains("devpassword=secret"))
                answer = new(HttpStatusCode.OK) { Content = new ByteArrayContent(Png(45)) };
            else if (uri.Host == "www.steamgriddb.com" && request.Headers.Authorization?.Parameter != "sgdb-key")
                answer = new(HttpStatusCode.Unauthorized);
            else if (uri.Host == "www.steamgriddb.com" && uri.AbsolutePath.StartsWith("/api/v2/search/autocomplete/"))
            {
                string name = Uri.UnescapeDataString(uri.AbsolutePath.Split('/').Last());
                object[] games = name switch { "Metroid" => new object[] { new { id = 888, name } }, "Hades" => new object[] { new { id = 999, name } }, _ => Array.Empty<object>() };
                answer = new(HttpStatusCode.OK) { Content = JsonContent.Create(new { success = true, data = games }) };
            }
            else if (uri.Host == "www.steamgriddb.com" && uri.AbsolutePath.StartsWith("/api/v2/heroes/game/"))
                answer = new(HttpStatusCode.OK) { Content = JsonContent.Create(new { success = true, data = new[] { new { url = $"https://cdn2.steamgriddb.com/hero/{uri.AbsolutePath.Split('/').Last()}.png" } } }) };
            else if (uri.Host == "www.steamgriddb.com" && uri.AbsolutePath.StartsWith("/api/v2/logos/game/"))
            {
                string id = uri.AbsolutePath.Split('/').Last();
                // The first one is not a picture: the next is taken
                answer = new(HttpStatusCode.OK) { Content = JsonContent.Create(new { success = true, data = new[] { new { url = "https://cdn2.steamgriddb.com/logo/broken.png" }, new { url = $"https://cdn2.steamgriddb.com/logo/{id}.png" } } }) };
            }
            else if (uri.Host == "cdn2.steamgriddb.com" && uri.AbsolutePath == "/logo/broken.png")
                answer = new(HttpStatusCode.OK) { Content = new StringContent("<html>not a picture</html>") };
            else if (uri.Host == "cdn2.steamgriddb.com")
                answer = new(HttpStatusCode.OK) { Content = new ByteArrayContent(Png((byte)(int.Parse(Path.GetFileNameWithoutExtension(uri.AbsolutePath)) % 256))) };
            else
                answer = new(HttpStatusCode.NotFound);
            return Task.FromResult(answer);
        }
    }

    internal sealed class FakeRomm : HttpMessageHandler
    {
        public static readonly byte[] Rom = System.Text.Encoding.ASCII.GetBytes("NES-ROM-CONTENT");
        /// <summary>How many times the NES games were listed.</summary>
        public int GamesListed;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Parameter != Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("viewer:pass")))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            string path = request.RequestUri!.PathAndQuery;
            if (path == "/api/roms?platform_ids=3&limit=1000&offset=0&order_by=name")
                Interlocked.Increment(ref GamesListed);
            // A platform of 1001 games: RomM sends 1000 at most per page
            if (path.StartsWith("/api/roms?platform_ids=5&limit=1000&offset=", StringComparison.Ordinal))
            {
                int offset = int.Parse(path.Split("offset=")[1].Split('&')[0]);
                var items = Enumerable.Range(offset, Math.Max(0, Math.Min(1000, 1001 - offset))).Select(i => new { id = 5000 + i, name = $"Game {i}" }).ToArray();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { items, total = 1001, limit = 1000, offset }) });
            }
            HttpResponseMessage answer = path switch
            {
                "/api/platforms" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new object[] { new { id = 3, slug = "nes", name = "Nintendo Entertainment System", display_name = "NES", rom_count = 1 }, new { id = 4, slug = "dos", name = "DOS", display_name = (string?)null, rom_count = 0 } }) },
                "/api/roms?platform_ids=3&limit=1000&offset=0&order_by=name" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { items = new[] { new { id = 40, name = "Zelda", fs_name = "Zelda (E).nes", fs_size_bytes = Rom.Length, path_cover_large = "/assets/romm/resources/roms/3/40/cover/big.png?ts=1", url_cover = "https://images.igdb.com/igdb/image/upload/t_cover_big/co1.jpg", summary = "A sword", has_multiple_files = false,
                    metadatum = new { genres = new[] { "Adventure" }, companies = new[] { "Nintendo", "Nintendo" }, first_release_date = 509328000000L, average_rating = 88.5, player_count = "1", game_modes = new[] { "Single player" } },
                    hltb_metadata = new { main_story = 32400 }, regions = new[] { "Europe" }, languages = new[] { "French" },
                    merged_screenshots = new[] { "/assets/romm/resources/roms/3/40/screenshots/0.jpg", "/assets/romm/resources/roms/3/40/../../9/secret.jpg" },
                    path_manual = "roms/3/40/manual/40.pdf", youtube_video_id = "abc123", ss_metadata = new { box2d_url = "https://example?devpassword=secret" } } } }) },
                "/api/collections/virtual?type=collection" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new object[] { new { name = "The Legend of Zelda", rom_ids = new[] { 40, 41 } }, new { name = "Alone", rom_ids = new[] { 40 } } }) },
                "/api/roms?order_by=id&order_dir=desc&limit=40" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { items = new[] { new { id = 40, name = "Zelda", platform_slug = "nes", platform_display_name = "NES", path_cover_large = "/assets/romm/resources/roms/3/40/cover/big.png?ts=1", created_at = "2026-10-20T18:00:00+00:00" } } }) },
                "/api/roms/40" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 40, fs_name = "Zelda (E).nes" }) },
                // A game in a folder: RomM names the file it sends
                "/api/roms/41" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 41, fs_name = "Bleach [RBLP8P]" }) },
                "/api/roms/41/content/Bleach%20%5BRBLP8P%5D" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Rom) { Headers = { ContentDisposition = new("attachment") { FileNameStar = "RBLP8P.wbfs" } } } },
                // A Switch game's folder with its update: one of its files, asked by its id
                "/api/roms/44" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 44, fs_name = "Zelda TOTK", full_path = "switch/Zelda TOTK", files = new[] { new { id = 901, file_name = "update.nsp", full_path = "switch/Zelda TOTK/update/update.nsp", file_size_bytes = Rom.Length, category = "update" } } }) },
                "/api/roms/901/files/content/update.nsp" => Part(request),
                "/api/roms/902/files/content/secret.nsp" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 6, 6, 6 }) },
                // A PS3 game's folder: RomM zips it as it sends it
                "/api/roms/43" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 43, fs_name = "Infamous", has_nested_single_file = true }) },
                "/api/roms/43/content/Infamous" => Part(request),
                "/api/firmware?platform_id=3" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new object[] { new { id = 7, file_name = "scph5501.bin", file_size_bytes = 4, missing_from_fs = false }, new { id = 8, file_name = "gone.bin", file_size_bytes = 4, missing_from_fs = true } }) },
                "/api/firmware/7" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 7, file_name = "scph5501.bin" }) },
                "/api/firmware/7/content/scph5501.bin" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3, 4 }) },
                "/api/roms/40/content/Zelda%20%28E%29.nes" => Part(request),
                "/assets/romm/resources/roms/3/40/cover/big.png" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 0x89, 0x50 }) { Headers = { ContentType = new("image/png") } } },
                // Logos: ScreenScraper's address (with RomM's keys), a picture RomM kept, SteamGridDB's id, a name only, nothing
                "/api/roms/45" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 45, name = "Castlevania", ss_metadata = new { logo_url = "https://neoclone.screenscraper.fr/api2/mediaJeu.php?devid=romm&devpassword=secret&media=wheel" } }) },
                "/api/roms/46" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 46, name = "Contra", ss_metadata = new { logo_path = "roms/3/46/logo/logo.png", logo_url = "https://neoclone.screenscraper.fr/unused" } }) },
                "/assets/romm/resources/roms/3/46/logo/logo.png" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(FakeLogos.Png(46)) },
                "/api/roms/47" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 47, name = "Kirby", sgdb_id = 777 }) },
                "/api/roms/48" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 48, name = "Metroid" }) },
                "/api/roms/49" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = 49, name = "Unknown Game", ss_metadata = new { logo_url = "https://evil.example/logo.png", logo_path = "roms/3/49/../../../secret.png" } }) },
                _ => new(HttpStatusCode.NotFound),
            };
            return Task.FromResult(answer);
        }

        private static HttpResponseMessage Part(HttpRequestMessage request)
        {
            long from = request.Headers.Range?.Ranges.First().From ?? 0;
            var answer = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new ByteArrayContent(Rom[(int)from..]) };
            answer.Headers.AcceptRanges.Add("bytes");
            if (from > 0)
                answer.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, Rom.Length - 1, Rom.Length);
            return answer;
        }
    }

    public sealed partial class UploaderTests : IDisposable
    {
        private readonly string files = Path.Combine(Path.GetTempPath(), $"gv-uploader-{Guid.NewGuid():N}");
        private readonly string profiles = Path.Combine(Path.GetTempPath(), $"gv-profiles-{Guid.NewGuid():N}");
        private readonly string saves = Path.Combine(Path.GetTempPath(), $"gv-saves-{Guid.NewGuid():N}");
        private readonly string remote = Path.Combine(Path.GetTempPath(), $"gv-remote-{Guid.NewGuid():N}");
        private readonly string retroSaves = Path.Combine(Path.GetTempPath(), $"gv-retro-saves-{Guid.NewGuid():N}");
        private readonly string retroPlayers = Path.Combine(Path.GetTempPath(), $"gv-retro-players-{Guid.NewGuid():N}");
        private readonly string rooms = Path.Combine(Path.GetTempPath(), $"gv-rooms-{Guid.NewGuid():N}");
        private readonly string reports = Path.Combine(Path.GetTempPath(), $"gv-reports-{Guid.NewGuid():N}");
        private readonly string invites = Path.Combine(Path.GetTempPath(), $"gv-invites-{Guid.NewGuid():N}");
        private readonly string hypervisor = Path.Combine(Path.GetTempPath(), $"gv-hypervisor-{Guid.NewGuid():N}");
        private readonly string passwords = Path.Combine(Path.GetTempPath(), $"gv-passwords-{Guid.NewGuid():N}");
        private readonly string emulators = Path.Combine(Path.GetTempPath(), $"gv-emulators-{Guid.NewGuid():N}");
        private readonly string chat = Path.Combine(Path.GetTempPath(), $"gv-chat-{Guid.NewGuid():N}");
        private readonly string challenges = Path.Combine(Path.GetTempPath(), $"gv-challenges-{Guid.NewGuid():N}");
        private readonly string logos = Path.Combine(Path.GetTempPath(), $"gv-logos-{Guid.NewGuid():N}");
        private readonly FakeLogos logoSites = new();
        private readonly FakeZeroTier zeroTier = new();
        private readonly FakeWiki wiki = new();
        private readonly FakeProtonDb protonDb = new();
        private readonly FakeSteam steam = new();
        private readonly FakeSteamStore steamStore = new();
        private readonly FakeGameVault gameVault = new();
        private readonly FakeRequestsBot bot = new();
        private readonly FakeRomm romm = new();
        private readonly WebApplicationFactory<Program> factory;

        public UploaderTests()
        {
            Directory.CreateDirectory(files);
            // The server's savefiles volume: player 2 has three saves of game 7, player 1 one
            string game7 = Path.Combine(saves, "users", "2", "games", "7");
            Directory.CreateDirectory(game7);
            File.WriteAllText(Path.Combine(game7, "1760000000000_aaaa-1111.zip"), "oldest");
            File.WriteAllText(Path.Combine(game7, "1760100000000_bbbb-2222.zip"), "middle");
            File.WriteAllText(Path.Combine(game7, "1760200000000_aaaa-1111.zip"), "newest");
            File.WriteAllText(Path.Combine(game7, "notes.txt"), "not a save");
            Directory.CreateDirectory(Path.Combine(saves, "users", "1", "games", "7"));
            File.WriteAllText(Path.Combine(saves, "users", "1", "games", "7", "1760300000000_cccc-3333.zip"), "admin's");
            AdminCheck.ClearCache();
            RommProxy.ClearCache();
            SteamAchievements.ClearCache();
            SteamStore.ClearCache();
            factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            {
                host.UseSetting("GAMEVAULT_URL", "http://gamevault.test");
                host.UseSetting("FILES_DIRECTORY", files);
                host.UseSetting("PROFILES_DIRECTORY", profiles);
                host.UseSetting("SAVEFILES_DIRECTORY", saves);
                host.UseSetting("REMOTE_INSTALLS_DIRECTORY", remote);
                host.UseSetting("RETRO_SAVES_DIRECTORY", retroSaves);
                host.UseSetting("RETRO_PLAYERS_DIRECTORY", retroPlayers);
                host.UseSetting("ROMM_COMM_URL", "http://romm-sync.test:8095");
                host.UseSetting("ROMM_COMM_API_KEY", "bot-key");
                host.UseSetting("ROMM_URL", "http://romm.test:8080");
                host.UseSetting("ROMM_USERNAME", "viewer");
                host.UseSetting("ROMM_PASSWORD", "pass");
                host.UseSetting("ROMM_PUBLIC_URL", "https://romm.example.com/");
                host.UseSetting("ZEROTIER_CONTROLLER_URL", "http://zerotier.test:9993");
                host.UseSetting("ZEROTIER_API_SECRET", "zt-secret");
                host.UseSetting("ROOMS_DIRECTORY", rooms);
                host.UseSetting("REPORTS_DIRECTORY", reports);
                host.UseSetting("INVITES_DIRECTORY", invites);
                host.UseSetting("HYPERVISOR_DIRECTORY", hypervisor);
                host.UseSetting("ARCHIVE_PASSWORDS_DIRECTORY", passwords);
                host.UseSetting("EMULATORS_DIRECTORY", emulators);
                host.UseSetting("CHAT_DIRECTORY", chat);
                host.UseSetting("CHALLENGES_DIRECTORY", challenges);
                host.UseSetting("LOGOS_DIRECTORY", logos);
                host.UseSetting("STEAMGRIDDB_API_KEY", "sgdb-key");
                host.UseSetting("GAMEVAULT_API_KEY", "admin-key");
                host.ConfigureServices(services =>
                {
                    services.AddHttpClient<AdminCheck>().ConfigurePrimaryHttpMessageHandler(() => gameVault);
                    services.AddHttpClient<GameVaultProxy>().ConfigurePrimaryHttpMessageHandler(() => gameVault);
                    services.AddHttpClient<GameRequestsProxy>().ConfigurePrimaryHttpMessageHandler(() => bot);
                    services.AddHttpClient<RommProxy>().ConfigurePrimaryHttpMessageHandler(() => romm);
                    services.AddHttpClient<GameLogos>().ConfigurePrimaryHttpMessageHandler(() => logoSites);
                    services.AddHttpClient<ZeroTierController>().ConfigurePrimaryHttpMessageHandler(() => zeroTier);
                    services.AddHttpClient<PcGamingWiki>().ConfigurePrimaryHttpMessageHandler(() => wiki);
                    services.AddHttpClient<ProtonDb>().ConfigurePrimaryHttpMessageHandler(() => protonDb);
                    services.AddHttpClient<SteamAchievements>().ConfigurePrimaryHttpMessageHandler(() => steam);
                    services.AddHttpClient<SteamStore>().ConfigurePrimaryHttpMessageHandler(() => steamStore);
                });
            });
        }

        public void Dispose()
        {
            factory.Dispose();
            try { Directory.Delete(files, true); } catch { }
            try { Directory.Delete(profiles, true); } catch { }
            try { Directory.Delete(saves, true); } catch { }
            try { Directory.Delete(remote, true); } catch { }
            try { Directory.Delete(retroSaves, true); } catch { }
            try { Directory.Delete(retroPlayers, true); } catch { }
            try { Directory.Delete(rooms, true); } catch { }
            try { Directory.Delete(reports, true); } catch { }
            try { Directory.Delete(invites, true); } catch { }
            try { Directory.Delete(hypervisor, true); } catch { }
            try { Directory.Delete(passwords, true); } catch { }
            try { Directory.Delete(emulators, true); } catch { }
            try { Directory.Delete(chat, true); } catch { }
            try { Directory.Delete(challenges, true); } catch { }
            try { Directory.Delete(logos, true); } catch { }
            try { File.Delete(chat + ".key"); } catch { }
        }

        private HttpClient Client(string? token)
        {
            HttpClient client = factory.CreateClient();
            if (token != null)
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        private static async Task<long> Received(HttpResponseMessage response) =>
            JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("received").GetInt64();

        [Fact]
        public async Task AnAdministrator_UploadsInChunks_AndTheFileAppearsOnlyWhenComplete()
        {
            var client = Client("admin");
            byte[] archive = new byte[3_000_000];
            Random.Shared.NextBytes(archive);
            const string name = "Hades (v1.38) (W_P) (2020).zip";
            string url = Uri.EscapeDataString(name);

            for (int offset = 0; offset < archive.Length; offset += 1_000_000)
            {
                var put = await client.PutAsync($"/uploads/{url}?offset={offset}&total={archive.Length}", new ByteArrayContent(archive, offset, 1_000_000));
                Assert.Equal(HttpStatusCode.OK, put.StatusCode);
                Assert.Equal(offset + 1_000_000, await Received(put));
                // Invisible for the GameVault server until it is complete
                Assert.False(File.Exists(Path.Combine(files, name)));
            }
            var complete = await client.PostAsync($"/uploads/{url}/complete?size={archive.Length}", null);

            Assert.Equal(HttpStatusCode.Created, complete.StatusCode);
            Assert.Equal(archive, File.ReadAllBytes(Path.Combine(files, name)));
            Assert.False(File.Exists(Path.Combine(files, name + ".partial")));
            // The admin check is cached, not repeated for every chunk
            Assert.Equal(1, gameVault.Calls);
        }

        [Fact]
        public async Task AnInterruptedUpload_ContinuesAtTheReceivedSize()
        {
            var client = Client("admin");
            await client.PutAsync("/uploads/Game.7z?offset=0", new ByteArrayContent(new byte[500]));

            var state = await client.GetFromJsonAsync<JsonElement>("/uploads/Game.7z");
            Assert.Equal(500, state.GetProperty("received").GetInt64());
            // A chunk sent twice (the answer got lost) is refused with the real position
            var again = await client.PutAsync("/uploads/Game.7z?offset=0", new ByteArrayContent(new byte[500]));
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            Assert.Equal(500, await Received(again));
            // Completing too early is refused too
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/uploads/Game.7z/complete?size=1000", null)).StatusCode);
        }

        /// <summary>A chunk whose connection breaks after some bytes.</summary>
        private sealed class CutStream(byte[] bytes, int cutAt) : Stream
        {
            private int position;
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (position >= cutAt)
                    throw new IOException("The connection was cut");
                int read = Math.Min(count, cutAt - position);
                Array.Copy(bytes, position, buffer, offset, read);
                position += read;
                return read;
            }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => bytes.Length;
            public override long Position { get => position; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        [Fact]
        public async Task AChunkCutMidway_KeepsWhatArrived_AndTheUploadContinuesThere()
        {
            byte[] archive = new byte[300_000];
            Random.Shared.NextBytes(archive);
            var store = factory.Services.GetRequiredService<UploadStore>();
            Assert.Equal((UploadStore.AppendResult.WrongOffset, 120_000L), await store.AppendAsync("Cut.zip", 0, archive.Length, new CutStream(archive, 120_000), default));

            var client = Client("admin");
            Assert.Equal(120_000, (await client.GetFromJsonAsync<JsonElement>("/uploads/Cut.zip")).GetProperty("received").GetInt64());
            var rest = await client.PutAsync($"/uploads/Cut.zip?offset=120000&total={archive.Length}", new ByteArrayContent(archive, 120_000, archive.Length - 120_000));
            Assert.Equal(archive.Length, await Received(rest));
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/uploads/Cut.zip/complete?size={archive.Length}", null)).StatusCode);
            Assert.Equal(archive, File.ReadAllBytes(Path.Combine(files, "Cut.zip")));
        }

        [Fact]
        public async Task AnExistingGame_IsOnlyReplacedWhenAsked()
        {
            File.WriteAllText(Path.Combine(files, "Celeste (L_P).zip"), "old");
            var client = Client("admin");
            await client.PutAsync("/uploads/Celeste%20(L_P).zip?offset=0", new StringContent("new"));

            Assert.True((await client.GetFromJsonAsync<JsonElement>("/uploads/Celeste%20(L_P).zip")).GetProperty("exists").GetBoolean());
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/uploads/Celeste%20(L_P).zip/complete?size=3", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/uploads/Celeste%20(L_P).zip/complete?size=3&overwrite=true", null)).StatusCode);
            Assert.Equal("new", File.ReadAllText(Path.Combine(files, "Celeste (L_P).zip")));
        }

        [Fact]
        public async Task OnlyAdministratorsMayUpload()
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).PutAsync("/uploads/a.zip?offset=0", new StringContent("x"))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client("forged").PutAsync("/uploads/a.zip?offset=0", new StringContent("x"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Client("user").PutAsync("/uploads/a.zip?offset=0", new StringContent("x"))).StatusCode);
            Assert.Empty(Directory.GetFiles(files));
            // The status is public: the client checks the address with it
            Assert.Equal(HttpStatusCode.OK, (await Client(null).GetAsync("/status")).StatusCode);
        }

        [Theory]
        [InlineData("..%2F..%2Fetc%2Fpasswd.zip")]
        [InlineData("sub%2Fgame.zip")]
        [InlineData(".hidden.zip")]
        [InlineData("game.exe")]
        [InlineData("game.zip.partial")]
        [InlineData("a%3Ab.zip")]
        public async Task FileNamesCanNotLeaveTheGamesFolder(string name)
        {
            var response = await Client("admin").PutAsync($"/uploads/{name}?offset=0", new StringContent("x"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(Directory.GetFiles(files, "*", SearchOption.AllDirectories));
        }

        [Fact]
        public void ArchiveNames_AreAccepted()
        {
            foreach (string name in new[] { "Hades (v1.38) (W_P) (2020).zip", "Celeste (L_P).tar.gz", "Game [GOG].7z", "Disc.iso" })
                Assert.True(UploadStore.IsValidName(name, out string error), $"{name}: {error}");
        }

        [Fact]
        public async Task Profiles_AreSeenByEveryPlayer_AndChangedOnlyByTheirOwner()
        {
            const string profile = "{\"tagline\":\"Speedrunner du dimanche\",\"modules\":[{\"type\":\"showcase\",\"games\":[4,8]}]}";
            Assert.Equal(HttpStatusCode.NotFound, (await Client("user").GetAsync("/profiles/2")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Client("user").PutAsync("/profiles/2", new StringContent(profile))).StatusCode);
            // Another player (here the administrator) sees it; nobody signed out does
            Assert.Equal(profile, await (await Client("admin").GetAsync("/profiles/2")).Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/profiles/2")).StatusCode);
            // A player can not change someone else's profile; an administrator can
            Assert.Equal(HttpStatusCode.Forbidden, (await Client("user").PutAsync("/profiles/1", new StringContent("{}"))).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Client("admin").PutAsync("/profiles/2", new StringContent("{}"))).StatusCode);
            Assert.Equal("{}", await (await Client("user").GetAsync("/profiles/2")).Content.ReadAsStringAsync());
            using JsonDocument status = JsonDocument.Parse(await Client(null).GetStringAsync("/status"));
            Assert.True(status.RootElement.GetProperty("profiles").GetBoolean());
            // Where the players link their RomM account
            Assert.Equal("https://romm.example.com", status.RootElement.GetProperty("rommUrl").GetString());
        }

        [Fact]
        public async Task Profiles_MustBeSmallJsonObjects()
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Client("user").PutAsync("/profiles/2", new StringContent("not json"))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await Client("user").PutAsync("/profiles/2", new StringContent("[1,2]"))).StatusCode);
            string huge = "{\"about\":\"" + new string('a', ProfileStore.MaxSize) + "\"}";
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Client("user").PutAsync("/profiles/2", new StringContent(huge))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Client("user").GetAsync("/profiles/2")).StatusCode);
            Assert.Empty(Directory.GetFiles(profiles, "*.json"));
        }

        [Fact]
        public async Task GameRequests_GoToTheBot_WithThePlayerTheServiceChecked()
        {
            var player = Client("user");
            var asked = await player.PostAsJsonAsync("/game-requests", new { game = " Hades ", details = "GOG" });
            Assert.Equal(HttpStatusCode.Created, asked.StatusCode);
            // The requester is the signed-in player, whatever the page says
            Assert.Contains("\"requester\":{\"id\":2,\"name\":\"player\"}", bot.Received[0]);
            Assert.Contains("\"game\":\"Hades\"", bot.Received[0]);

            using JsonDocument mine = JsonDocument.Parse(await player.GetStringAsync("/game-requests"));
            Assert.Equal("Hades", mine.RootElement[0].GetProperty("game_name").GetString());
            Assert.StartsWith("GET /api/requests?requester_id=2&requester_name=player", bot.Received[1]);

            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/game-requests", new { game = "" })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/game-requests")).StatusCode);
        }

        [Fact]
        public async Task ThePendingRequestsOfEveryone_AreForTheAdministratorsOnly()
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Client("user").GetAsync("/game-requests/pending")).StatusCode);
            Assert.Empty(bot.Received);
            using JsonDocument pending = JsonDocument.Parse(await Client("admin").GetStringAsync("/game-requests/pending"));
            Assert.Equal("Hades", pending.RootElement[0].GetProperty("game_name").GetString());
            Assert.StartsWith("GET /api/requests/pending", bot.Received[0]);
        }

        [Fact]
        public async Task ADiagnostic_IsReadByTheAdministratorsOnly_AndGoesWhenResolved()
        {
            var player = Client("user");
            var sent = await player.PostAsJsonAsync("/reports", new { kind = "retro", gameId = 12, platform = "switch", title = "Hades", category = "launch", context = "1.0", diagnostic = new { exitCode = -1073741819, log = "Render.Vulkan <Error> vkCreateDevice failed" } });
            Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
            string id, file;
            using (JsonDocument report = JsonDocument.Parse(await sent.Content.ReadAsStringAsync()))
            {
                id = report.RootElement.GetProperty("id").GetString()!;
                Assert.True(report.RootElement.GetProperty("hasDiagnostic").GetBoolean());
                Assert.DoesNotContain("vkCreateDevice", await player.GetStringAsync("/reports"));
                file = Path.Combine(reports, "diagnostics", id + ".json");
            }

            Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync($"/reports/{id}/diagnostic")).StatusCode);
            using (JsonDocument diagnostic = JsonDocument.Parse(await Client("admin").GetStringAsync($"/reports/{id}/diagnostic")))
                Assert.Equal("Render.Vulkan <Error> vkCreateDevice failed", diagnostic.RootElement.GetProperty("log").GetString());
            Assert.Equal(HttpStatusCode.NotFound, (await Client("admin").GetAsync("/reports/..%2Freports/diagnostic")).StatusCode);

            Assert.Equal(HttpStatusCode.NoContent, (await Client("admin").PostAsync($"/reports/{id}/resolve", null)).StatusCode);
            Assert.False(File.Exists(file));
            Assert.Equal(HttpStatusCode.NotFound, (await Client("admin").GetAsync($"/reports/{id}/diagnostic")).StatusCode);

            // A report without one stays as it was; one too big is refused, nothing kept
            var plain = await player.PostAsJsonAsync("/reports", new { kind = "pc", gameId = 3, title = "Celeste", category = "file" });
            using (JsonDocument report = JsonDocument.Parse(await plain.Content.ReadAsStringAsync()))
            {
                Assert.False(report.RootElement.GetProperty("hasDiagnostic").GetBoolean());
                Assert.Equal(HttpStatusCode.NotFound, (await Client("admin").GetAsync($"/reports/{report.RootElement.GetProperty("id").GetString()}/diagnostic")).StatusCode);
            }
            var tooBig = await player.PostAsJsonAsync("/reports", new { kind = "pc", gameId = 3, title = "Celeste", category = "launch", diagnostic = new { log = new string('x', ReportStore.MaxDiagnosticLength) } });
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooBig.StatusCode);
        }

        [Fact]
        public async Task AProblemReport_IsSeenByTheAdministrators_ThenResolved()
        {
            var player = Client("user");
            var sent = await player.PostAsJsonAsync("/reports", new { kind = "retro", gameId = 12, platform = "ps2", title = " God of War ", category = "match", details = "It is the first one", context = "1.0 · Windows 11" });
            Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
            string id = JsonDocument.Parse(await sent.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
            // The reporter is the signed-in player, whatever the client says
            using (JsonDocument all = JsonDocument.Parse(await Client("admin").GetStringAsync("/reports")))
            {
                JsonElement report = all.RootElement[0];
                Assert.Equal("player", report.GetProperty("username").GetString());
                Assert.Equal("God of War", report.GetProperty("title").GetString());
                Assert.Equal(JsonValueKind.Null, report.GetProperty("resolvedAt").ValueKind);
            }
            Assert.Equal(HttpStatusCode.Forbidden, (await player.PostAsync($"/reports/{id}/resolve", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Client("admin").PostAsync($"/reports/{id}/resolve", null)).StatusCode);
            // The player sees theirs, resolved
            using (JsonDocument mine = JsonDocument.Parse(await player.GetStringAsync("/reports")))
                Assert.Equal("admin", mine.RootElement[0].GetProperty("resolvedBy").GetString());

            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/reports", new { kind = "pc", gameId = 3, title = "Hades", category = "other" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/reports", new { kind = "pc", gameId = 3, title = "Hades", category = "broken" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Client("admin").PostAsync("/reports/nope/resolve", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/reports")).StatusCode);
        }

        [Fact]
        public async Task TheAdmins_GiveAGameAnEmulator_PlayersOnlyReadIt()
        {
            var admin = Client("admin");
            var player = Client("user");
            var starfox = new { name = "Eglantine Star Fox", console = "switch-2", windows = "https://github.com/x/Eglantine/releases/download/sf/e.zip", linux = (string?)null, mac = "", executable = " lichii.exe " };
            Assert.Equal(HttpStatusCode.Forbidden, (await player.PutAsJsonAsync("/retro/emulators/starfox", starfox)).StatusCode);
            // Its program is a file of its build: never outside it
            foreach (string program in new[] { "../evil.exe", "bin/../../evil.exe", "C:\\Windows\\evil.exe", "/usr/bin/evil", "lichii.exe;rm" })
                Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/retro/emulators/starfox", starfox with { executable = program })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/retro/emulators/starfox", starfox with { windows = "http://insecure/e.zip" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/retro/emulators/starfox", starfox with { console = "nes" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/retro/emulators/Star Fox", starfox)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/retro/emulators/starfox", starfox with { windows = "" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync("/retro/emulators/games/12", new { emulator = "starfox" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/retro/emulators/starfox", starfox)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/retro/emulators/other", starfox with { name = "Other" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await player.PutAsJsonAsync("/retro/emulators/games/12", new { emulator = "starfox" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/retro/emulators/games/12", new { emulator = "starfox" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/retro/emulators/games/13", new { emulator = "other" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/retro/emulators/games/14", new { emulator = "other" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/retro/emulators/games/14", new { emulator = (string?)null })).StatusCode);
            // Dropped: its games go back to their console's
            Assert.Equal(HttpStatusCode.Forbidden, (await player.DeleteAsync("/retro/emulators/other")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/retro/emulators/other")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync("/retro/emulators/other")).StatusCode);

            using JsonDocument seen = JsonDocument.Parse(await player.GetStringAsync("/retro/emulators"));
            JsonElement emulator = Assert.Single(seen.RootElement.GetProperty("emulators").EnumerateArray());
            Assert.Equal("starfox", emulator.GetProperty("id").GetString());
            Assert.Equal("switch-2", emulator.GetProperty("console").GetString());
            Assert.Equal(starfox.windows, emulator.GetProperty("windows").GetString());
            Assert.Equal(JsonValueKind.Null, emulator.GetProperty("mac").ValueKind);
            Assert.Equal("lichii.exe", emulator.GetProperty("executable").GetString());
            var games = seen.RootElement.GetProperty("games").EnumerateObject().ToList();
            Assert.Equal("12", Assert.Single(games).Name);
            Assert.Equal("starfox", games[0].Value.GetString());
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/retro/emulators")).StatusCode);
        }

        [Fact]
        public async Task TheAdmins_MarkHypervisorGames_AndWriteTheText_PlayersOnlyReadThem()
        {
            var admin = Client("admin");
            var player = Client("user");
            Assert.Equal(HttpStatusCode.Forbidden, (await player.PutAsJsonAsync("/hypervisor/games/7", new { on = true })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await player.PutAsJsonAsync("/hypervisor/text", new { text = "Mine" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/hypervisor/text", new { text = new string('a', 4001) })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/hypervisor/games/7", new { on = true })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/hypervisor/games/8", new { on = true })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/hypervisor/games/7", new { on = false })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/hypervisor/text", new { text = "Read this" })).StatusCode);

            using JsonDocument seen = JsonDocument.Parse(await player.GetStringAsync("/hypervisor"));
            Assert.Equal(8, Assert.Single(seen.RootElement.GetProperty("games").EnumerateArray()).GetInt32());
            Assert.Equal("Read this", seen.RootElement.GetProperty("text").GetString());
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/hypervisor")).StatusCode);
        }

        [Fact]
        public async Task TheAdmins_SetAGamesArchivePassword_ThePlayersReadItGameByGame()
        {
            var admin = Client("admin");
            var player = Client("user");
            Assert.Equal(HttpStatusCode.Forbidden, (await player.PutAsJsonAsync("/archive-passwords/games/7", new { password = "mine" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/archive-passwords/games/7", new { password = new string('a', 501) })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/archive-passwords/games/7", new { password = "elamigos" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/archive-passwords/games/8", new { password = "other" })).StatusCode);

            using JsonDocument seven = JsonDocument.Parse(await player.GetStringAsync("/archive-passwords/games/7"));
            Assert.Equal("elamigos", seven.RootElement.GetProperty("password").GetString());
            // Emptied: none any more
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/archive-passwords/games/8", new { password = "" })).StatusCode);
            using JsonDocument eight = JsonDocument.Parse(await player.GetStringAsync("/archive-passwords/games/8"));
            Assert.Equal(JsonValueKind.Null, eight.RootElement.GetProperty("password").ValueKind);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/archive-passwords/games/7")).StatusCode);
            // Shared by several games: offered for the ones without their own, and said so
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/archive-passwords/games/9", new { password = "elamigos" })).StatusCode);
            using JsonDocument usual = JsonDocument.Parse(await player.GetStringAsync("/archive-passwords/games/8"));
            Assert.Equal("elamigos", usual.RootElement.GetProperty("password").GetString());
            Assert.True(usual.RootElement.GetProperty("usual").GetBoolean());
            using JsonDocument own = JsonDocument.Parse(await player.GetStringAsync("/archive-passwords/games/9"));
            Assert.False(own.RootElement.GetProperty("usual").GetBoolean());
        }

        [Fact]
        public async Task AnInvitation_ActivatesOneWaitingAccount_Once_AndSaysWhoUsedIt()
        {
            var admin = Client("admin");
            Assert.Equal(HttpStatusCode.Forbidden, (await Client("user").PostAsJsonAsync("/invites", new { name = "Me" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/invites", new { name = " " })).StatusCode);
            var made = await admin.PostAsJsonAsync("/invites", new { name = "Cousin Lucas" });
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
            string code = JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString()!;
            Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$", code);

            // No sign-in: the account can not sign in before it is activated
            var anyone = Client(null);
            Assert.Equal(HttpStatusCode.NotFound, (await anyone.PostAsJsonAsync("/invites/redeem", new { code = "AAAA-BBBB-CCCC", username = "newbie" })).StatusCode);
            // An active account, a deleted one, or nobody: the code stays usable
            foreach (string username in new[] { "player", "gone", "nobody" })
                Assert.Equal(HttpStatusCode.NotFound, (await anyone.PostAsJsonAsync("/invites/redeem", new { code, username })).StatusCode);
            Assert.Empty(gameVault.Activated);
            // As typed: lower case, spaces
            Assert.Equal(HttpStatusCode.NoContent, (await anyone.PostAsJsonAsync("/invites/redeem", new { code = " " + code.ToLowerInvariant().Replace("-", " "), username = "newbie" })).StatusCode);
            Assert.Equal(new[] { 11 }, gameVault.Activated);
            Assert.Equal(HttpStatusCode.NotFound, (await anyone.PostAsJsonAsync("/invites/redeem", new { code, username = "newbie" })).StatusCode);

            using (JsonDocument list = JsonDocument.Parse(await admin.GetStringAsync("/invites")))
            {
                JsonElement invite = list.RootElement[0];
                Assert.Equal("Cousin Lucas", invite.GetProperty("name").GetString());
                Assert.Equal(11, invite.GetProperty("userId").GetInt32());
                Assert.Equal("Newbie", invite.GetProperty("username").GetString());
            }
            // A used code stays, to tell who came with it; an unused one goes
            Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/invites/{code}")).StatusCode);
            string other = JsonDocument.Parse(await (await admin.PostAsJsonAsync("/invites", new { name = "Unused" })).Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString()!;
            Assert.Equal(HttpStatusCode.Forbidden, (await Client("user").DeleteAsync($"/invites/{other}")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/invites/{other}")).StatusCode);
            Assert.Equal(1, JsonDocument.Parse(await admin.GetStringAsync("/invites")).RootElement.GetArrayLength());
            Assert.True(JsonDocument.Parse(await anyone.GetStringAsync("/status")).RootElement.GetProperty("invites").GetBoolean());
        }

        [Fact]
        public async Task AnInvitation_IsFreedWhenGameVaultRefuses_ButNotWhenItsAnswerIsLost()
        {
            string code = JsonDocument.Parse(await (await Client("admin").PostAsJsonAsync("/invites", new { name = "Cousin" })).Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString()!;
            var anyone = Client(null);
            // A clear refusal: the account is not active, the code can be tried again
            gameVault.ActivationAnswer = HttpStatusCode.BadRequest;
            Assert.Equal(HttpStatusCode.BadGateway, (await anyone.PostAsJsonAsync("/invites/redeem", new { code, username = "newbie" })).StatusCode);
            // A server error (or a timeout), and the account still waits: the code can be tried again
            gameVault.ActivationAnswer = HttpStatusCode.InternalServerError;
            Assert.Equal(HttpStatusCode.BadGateway, (await anyone.PostAsJsonAsync("/invites/redeem", new { code, username = "newbie" })).StatusCode);
            // Unsure, and the check fails too: the account may be active, the code is not given back
            gameVault.UsersDownAfter = 1;
            Assert.Equal(HttpStatusCode.BadGateway, (await anyone.PostAsJsonAsync("/invites/redeem", new { code, username = "newbie" })).StatusCode);
            gameVault.UsersDownAfter = null;
            gameVault.ActivationAnswer = null;
            Assert.Equal(HttpStatusCode.NotFound, (await anyone.PostAsJsonAsync("/invites/redeem", new { code, username = "newbie" })).StatusCode);
            Assert.Empty(gameVault.Activated);
        }

        [Fact]
        public async Task AnInvitation_WhoseAnswerIsLost_IsUsedWhenTheAccountIsActive()
        {
            string code = JsonDocument.Parse(await (await Client("admin").PostAsJsonAsync("/invites", new { name = "Cousin" })).Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString()!;
            gameVault.ActivationAnswerLost = true;
            Assert.Equal(HttpStatusCode.NoContent, (await Client(null).PostAsJsonAsync("/invites/redeem", new { code, username = "newbie" })).StatusCode);
            Assert.Equal(new[] { 11 }, gameVault.Activated);
            using JsonDocument list = JsonDocument.Parse(await Client("admin").GetStringAsync("/invites"));
            Assert.Equal(11, list.RootElement[0].GetProperty("userId").GetInt32());
        }

        [Fact]
        public async Task AnInvitation_RedeemedTwiceAtOnce_ActivatesOnce()
        {
            string code = JsonDocument.Parse(await (await Client("admin").PostAsJsonAsync("/invites", new { name = "Cousin" })).Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString()!;
            gameVault.ActivationDelay = TimeSpan.FromMilliseconds(300);
            var anyone = Client(null);
            var both = await Task.WhenAll(anyone.PostAsJsonAsync("/invites/redeem", new { code, username = "newbie" }), anyone.PostAsJsonAsync("/invites/redeem", new { code, username = "newbie" }));
            Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.NotFound }, both.Select(r => r.StatusCode).OrderBy(c => c));
            Assert.Equal(new[] { 11 }, gameVault.Activated);
        }

        [Fact]
        public async Task AHiddenGame_IsSeenByTheAdministrators_Only()
        {
            var player = Client("user");
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/activity/me", new { gameId = 6 })).StatusCode);
            Assert.Equal("[{\"user_id\":2,\"state\":\"PLAYING\",\"game_id\":6}]", await Client("admin").GetStringAsync("/activity/hidden"));
            Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync("/activity/hidden")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).PutAsJsonAsync("/activity/me", new { gameId = 6 })).StatusCode);
            // Stopped, or shown to all again
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/activity/me", new { gameId = (int?)null })).StatusCode);
            Assert.Equal("[]", await Client("admin").GetStringAsync("/activity/hidden"));
            // A client gone without saying it: forgotten
            var store = new HiddenPlayStore();
            store.Set(2, 6, DateTimeOffset.UtcNow - HiddenPlayStore.Fresh);
            Assert.Empty(store.Now(DateTimeOffset.UtcNow));
        }

        [Fact]
        public async Task RemoteInstalls_GoToThePCTheyAreAskedFor_AndKeepTheirOutcome()
        {
            var player = Client("user");
            // Two PCs of the player are open
            Assert.Equal(HttpStatusCode.NoContent, (await player.PostAsJsonAsync("/remote/devices", new { id = "salon-0001", name = "PC-SALON" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await player.PostAsJsonAsync("/remote/devices", new { id = "bureau-0001", name = "PC-BUREAU" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/remote/devices", new { id = "../x", name = "bad" })).StatusCode);
            using (JsonDocument devices = JsonDocument.Parse(await player.GetStringAsync("/remote/devices")))
            {
                Assert.Equal(new[] { "PC-BUREAU", "PC-SALON" }, devices.RootElement.EnumerateArray().Select(d => d.GetProperty("name").GetString()).Order());
                Assert.All(devices.RootElement.EnumerateArray(), d => Assert.True(d.GetProperty("online").GetBoolean()));
            }
            // The administrators see when the player last had the client open; the players do not
            using (JsonDocument seen = JsonDocument.Parse(await Client("admin").GetStringAsync("/users/last-seen")))
                Assert.True(DateTime.UtcNow - seen.RootElement.GetProperty("2").GetDateTime().ToUniversalTime() < TimeSpan.FromMinutes(1));
            Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync("/users/last-seen")).StatusCode);

            Assert.Equal(HttpStatusCode.Created, (await player.PostAsJsonAsync("/remote/installs", new { gameId = 6, title = "Prey", deviceId = "salon-0001" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await player.PostAsJsonAsync("/remote/installs", new { gameId = 6, title = "Prey", deviceId = "salon-0001" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/remote/installs", new { gameId = 6, title = "Prey", deviceId = "unknown-0001" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/remote/installs", new { gameId = 0, title = "", deviceId = "salon-0001" })).StatusCode);

            // Only the PC it was asked for takes it; another player sees nothing
            Assert.Equal("[]", await player.GetStringAsync("/remote/installs?device=bureau-0001"));
            string id;
            using (JsonDocument mine = JsonDocument.Parse(await player.GetStringAsync("/remote/installs?device=salon-0001")))
                id = Assert.Single(mine.RootElement.EnumerateArray()).GetProperty("id").GetString()!;
            Assert.Equal("[]", await Client("admin").GetStringAsync("/remote/installs"));
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/remote/installs")).StatusCode);

            // The PC says it failed: no longer to take, still shown with the reason
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PutAsJsonAsync($"/remote/installs/{id}", new { status = "done" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync($"/remote/installs/{id}", new { status = "failed", message = "Not enough space" })).StatusCode);
            Assert.Equal("[]", await player.GetStringAsync("/remote/installs?device=salon-0001"));
            using (JsonDocument all = JsonDocument.Parse(await player.GetStringAsync("/remote/installs")))
            {
                JsonElement entry = Assert.Single(all.RootElement.EnumerateArray());
                Assert.Equal(("failed", "Not enough space", "PC-SALON"), (entry.GetProperty("status").GetString(), entry.GetProperty("message").GetString(), entry.GetProperty("deviceName").GetString()));
            }
            Assert.Equal(HttpStatusCode.NotFound, (await Client("admin").PutAsJsonAsync($"/remote/installs/{id}", new { status = "started" })).StatusCode);

            // Asked again: a new request; dropped by the player
            Assert.Equal(HttpStatusCode.Created, (await player.PostAsJsonAsync("/remote/installs", new { gameId = 6, title = "Prey", deviceId = "salon-0001" })).StatusCode);
            using (JsonDocument again = JsonDocument.Parse(await player.GetStringAsync("/remote/installs")))
                id = Assert.Single(again.RootElement.EnumerateArray()).GetProperty("id").GetString()!;
            Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync($"/remote/installs/{id}")).StatusCode);
            Assert.Equal("[]", await player.GetStringAsync("/remote/installs"));
        }

        [Fact]
        public async Task RetroGames_OfABigPlatform_AreAllRead_PageByPage()
        {
            using JsonDocument games = JsonDocument.Parse(await Client("user").GetStringAsync("/retro/platforms/5/games"));
            Assert.Equal(1001, games.RootElement.GetArrayLength());
            Assert.Equal(6000, games.RootElement[1000].GetProperty("id").GetInt32());
        }

        [Fact]
        public async Task RetroGames_TheListsKept_GoWhenOld()
        {
            var player = Client("user");
            await player.GetAsync("/retro/platforms/3/games");
            await player.GetAsync("/retro/platforms/77/games");
            Assert.Equal(2, RommProxy.ListsKept);
            RommProxy.Clock = () => DateTime.UtcNow + RommProxy.ListTime + TimeSpan.FromMinutes(1);
            await player.GetAsync("/retro/platforms/78/games");
            Assert.Equal(1, RommProxy.ListsKept);
        }

        [Fact]
        public async Task RetroGames_ComeFromRomm_ForSignedInPlayers()
        {
            var player = Client("user");
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/retro/platforms")).StatusCode);

            // Only the platforms with games
            using (JsonDocument platforms = JsonDocument.Parse(await player.GetStringAsync("/retro/platforms")))
            {
                JsonElement nes = Assert.Single(platforms.RootElement.EnumerateArray());
                Assert.Equal((3, "nes", "NES"), (nes.GetProperty("id").GetInt32(), nes.GetProperty("slug").GetString(), nes.GetProperty("name").GetString()));
            }
            using (JsonDocument games = JsonDocument.Parse(await player.GetStringAsync("/retro/platforms/3/games")))
            {
                JsonElement zelda = Assert.Single(games.RootElement.EnumerateArray());
                Assert.Equal(("Zelda", "Zelda (E).nes", "roms/3/40/cover/big.png"), (zelda.GetProperty("name").GetString(), zelda.GetProperty("fileName").GetString(), zelda.GetProperty("cover").GetString()));
                // Its cover's version: the same as long as its source is (an admin's new match changes it)
                Assert.Equal(RommProxy.Version("https://images.igdb.com/igdb/image/upload/t_cover_big/co1.jpg"), zelda.GetProperty("coverVersion").GetString());
                Assert.NotEqual(RommProxy.Version("https://images.igdb.com/igdb/image/upload/t_cover_big/co2.jpg"), zelda.GetProperty("coverVersion").GetString());
                Assert.Equal((509328000000L, 88.5, "Adventure", "Nintendo", 32400L), (zelda.GetProperty("released").GetInt64(), zelda.GetProperty("rating").GetDouble(),
                    zelda.GetProperty("genres")[0].GetString(), zelda.GetProperty("companies")[0].GetString(), zelda.GetProperty("mainStory").GetInt64()));
                // Only RomM's own media paths; nothing of the providers' metadata (their keys) goes out
                Assert.Equal(new[] { "roms/3/40/screenshots/0.jpg" }, zelda.GetProperty("screenshots").EnumerateArray().Select(s => s.GetString()));
                Assert.Equal(("roms/3/40/manual/40.pdf", "abc123"), (zelda.GetProperty("manual").GetString(), zelda.GetProperty("video").GetString()));
                Assert.DoesNotContain("devpassword", games.RootElement.GetRawText());
                Assert.Single(zelda.GetProperty("companies").EnumerateArray());
            }
            // Asked again, by any player, even at the same time: RomM is not asked again for a while
            string[] again = await Task.WhenAll(player.GetStringAsync("/retro/platforms/3/games"), Client("admin").GetStringAsync("/retro/platforms/3/games"));
            Assert.All(again, list => Assert.Contains("Zelda (E).nes", list));
            Assert.Equal(1, romm.GamesListed);

            // Covers only: no other path of RomM goes through
            Assert.Equal("image/png", (await player.GetAsync("/retro/media/roms/3/40/cover/big.png")).Content.Headers.ContentType!.MediaType);
            Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync("/retro/media/roms/3/40/../../../api/users")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync("/retro/media/roms/3/40/manual/40.exe")).StatusCode);

            // The file, whole or from where a download stopped
            HttpResponseMessage whole = await player.GetAsync("/retro/games/40/content");
            Assert.Equal(FakeRomm.Rom, await whole.Content.ReadAsByteArrayAsync());
            Assert.Equal("Zelda (E).nes", whole.Content.Headers.ContentDisposition!.FileNameStar);
            using var rest = new HttpRequestMessage(HttpMethod.Get, "/retro/games/40/content");
            rest.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(4, null);
            HttpResponseMessage part = await player.SendAsync(rest);
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
            Assert.Equal(FakeRomm.Rom[4..], await part.Content.ReadAsByteArrayAsync());
            Assert.Equal(4, part.Content.Headers.ContentRange!.From);
            Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync("/retro/games/42/content")).StatusCode);
            // A file of a game in a folder, in parts too; a file of another game (or none) is not reached through this one
            HttpResponseMessage update = await player.GetAsync("/retro/games/44/files/901/content");
            Assert.Equal(FakeRomm.Rom, await update.Content.ReadAsByteArrayAsync());
            Assert.Equal("update.nsp", update.Content.Headers.ContentDisposition!.FileNameStar);
            using var updatePart = new HttpRequestMessage(HttpMethod.Get, "/retro/games/44/files/901/content");
            updatePart.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(4, null);
            Assert.Equal(FakeRomm.Rom[4..], await (await player.SendAsync(updatePart)).Content.ReadAsByteArrayAsync());
            Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync("/retro/games/40/files/901/content")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync("/retro/games/44/files/902/content")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/retro/games/44/files/901/content")).StatusCode);
            Assert.Equal("RBLP8P.wbfs", (await player.GetAsync("/retro/games/41/content")).Content.Headers.ContentDisposition!.FileNameStar);
            // A zip RomM makes while sending (a folder): never asked in parts, which RomM can not answer in time
            using var zipPart = new HttpRequestMessage(HttpMethod.Get, "/retro/games/43/content");
            zipPart.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(4, null);
            HttpResponseMessage zipped = await player.SendAsync(zipPart);
            Assert.Equal(HttpStatusCode.OK, zipped.StatusCode);
            Assert.Equal(FakeRomm.Rom, await zipped.Content.ReadAsByteArrayAsync());

            // The BIOS of a platform: the ones RomM still has
            using (JsonDocument firmware = JsonDocument.Parse(await player.GetStringAsync("/retro/platforms/3/firmware")))
                Assert.Equal("scph5501.bin", Assert.Single(firmware.RootElement.EnumerateArray()).GetProperty("fileName").GetString());
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, await player.GetByteArrayAsync("/retro/firmware/7/content"));
        }

        [Fact]
        public async Task RetroPlays_AddUp_AndShowInTheActivityOfAllPlayers()
        {
            var player = Client("user");
            var admin = Client("admin");
            object Play(int minutes) => new { romId = 40, platform = "nes", platformName = "NES", name = "Zelda", cover = "roms/3/40/cover/big.png", minutes };
            Assert.Equal(HttpStatusCode.NoContent, (await player.PostAsJsonAsync("/retro/players/me/plays", Play(25))).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await player.PostAsJsonAsync("/retro/players/me/plays", Play(5))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/retro/players/me/plays", Play(0))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/retro/players/me/plays", new { romId = 1, platform = "../x", name = "x", minutes = 3 })).StatusCode);

            using (JsonDocument me = JsonDocument.Parse(await player.GetStringAsync("/retro/players/me")))
            {
                JsonElement zelda = Assert.Single(me.RootElement.GetProperty("plays").EnumerateArray());
                Assert.Equal((30, "nes:40"), (zelda.GetProperty("minutes").GetInt32(), zelda.GetProperty("key").GetString()));
            }
            // Favorites: only valid keys are kept
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/retro/players/me/favorites", new[] { "nes:40", "bad key", "nes:40" })).StatusCode);
            using (JsonDocument me = JsonDocument.Parse(await player.GetStringAsync("/retro/players/me")))
                Assert.Equal(new[] { "nes:40" }, me.RootElement.GetProperty("favorites").EnumerateArray().Select(f => f.GetString()));

            // Every player sees the others' plays (profile, recent activity)
            using (JsonDocument theirs = JsonDocument.Parse(await admin.GetStringAsync("/retro/players/2")))
                Assert.Single(theirs.RootElement.GetProperty("plays").EnumerateArray());
            using (JsonDocument activity = JsonDocument.Parse(await admin.GetStringAsync("/retro/activity")))
            {
                JsonElement recent = Assert.Single(activity.RootElement.EnumerateArray());
                Assert.Equal(("player", "Zelda", 30), (recent.GetProperty("username").GetString(), recent.GetProperty("name").GetString(), recent.GetProperty("minutes").GetInt32()));
            }
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/retro/activity")).StatusCode);
            // Who played a game: its page shows them
            using (JsonDocument who = JsonDocument.Parse(await admin.GetStringAsync("/retro/games/nes/40/players")))
                Assert.Equal(("player", 30), (Assert.Single(who.RootElement.EnumerateArray()).GetProperty("username").GetString(), who.RootElement[0].GetProperty("minutes").GetInt32()));
            Assert.Equal("[]", await admin.GetStringAsync("/retro/games/nes/41/players"));

            // The newest games of RomM, for the notification
            using (JsonDocument latest = JsonDocument.Parse(await player.GetStringAsync("/retro/latest")))
            {
                JsonElement newest = Assert.Single(latest.RootElement.EnumerateArray());
                Assert.Equal(("nes", "roms/3/40/cover/big.png", "2026-10-20T18:00:00+00:00"), (newest.GetProperty("platform").GetString(), newest.GetProperty("cover").GetString(), newest.GetProperty("addedAt").GetString()));
            }
        }

        [Fact]
        public async Task ASetsOldVersions_AreTheOnlyOnesItRemoves()
        {
            string root = Path.Combine(Path.GetTempPath(), "gv-saves-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new RetroSaveStore(new UploaderOptions { GameVaultUrl = "http://gamevault.test/", FilesDirectory = root, RetroSavesDirectory = root }, Microsoft.Extensions.Logging.Abstractions.NullLogger<RetroSaveStore>.Instance);
                // A Switch 2 game's history: "switch-2-*.zip" names it too, as the history of the Switch game 2
                string history = Path.Combine(root, "7", "history");
                Directory.CreateDirectory(history);
                File.WriteAllText(Path.Combine(history, "switch-2-1000-1700000000000.zip"), "x");
                for (int i = 0; i <= RetroSaveStore.KeptVersions + 1; i++)
                {
                    Assert.NotNull(await store.SaveAsync(7, "switch-2", new MemoryStream(new byte[] { 1 }), default));
                    File.SetLastWriteTimeUtc(Path.Combine(root, "7", "switch-2.zip"), new DateTime(2026, 1, 1).AddMinutes(i));
                }
                Assert.True(File.Exists(Path.Combine(history, "switch-2-1000-1700000000000.zip")));
                Assert.Equal(RetroSaveStore.KeptVersions, store.History(7, "switch-2").Count);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };

        [Fact]
        public async Task TwoPlayers_Chat_AndOnlyThemReadIt()
        {
            var player = Client("user");// id 2
            var admin = Client("admin");// id 1
            Assert.Equal(HttpStatusCode.OK, (await player.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { text = " salut ! 🎮 " })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await player.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { text = "tu joues ce soir ?" })).StatusCode);

            using (JsonDocument list = JsonDocument.Parse(await admin.GetStringAsync("/chat/conversations")))
            {
                JsonElement direct = Assert.Single(list.RootElement.EnumerateArray());
                Assert.Equal(("d-1-2", 2, "tu joues ce soir ?"), (direct.GetProperty("id").GetString(), direct.GetProperty("unread").GetInt32(), direct.GetProperty("last").GetProperty("text").GetString()));
            }
            using (JsonDocument mine = JsonDocument.Parse(await player.GetStringAsync("/chat/conversations")))
                Assert.Equal(0, mine.RootElement[0].GetProperty("unread").GetInt32());// what one writes, one has read
            using (JsonDocument messages = JsonDocument.Parse(await admin.GetStringAsync("/chat/conversations/d-1-2/messages")))
            {
                Assert.Equal(new[] { "salut ! 🎮", "tu joues ce soir ?" }, messages.RootElement.EnumerateArray().Select(m => m.GetProperty("text").GetString()));
                Assert.Equal("player", messages.RootElement[0].GetProperty("senderName").GetString());
                // The page before a message: the ones sent before it
                string second = messages.RootElement[1].GetProperty("id").GetString()!;
                using JsonDocument before = JsonDocument.Parse(await admin.GetStringAsync($"/chat/conversations/d-1-2/messages?before={second}"));
                Assert.Equal("salut ! 🎮", Assert.Single(before.RootElement.EnumerateArray()).GetProperty("text").GetString());
            }
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync("/chat/conversations/d-1-2/read", null)).StatusCode);
            using (JsonDocument list = JsonDocument.Parse(await admin.GetStringAsync("/chat/conversations")))
                Assert.Equal(0, list.RootElement[0].GetProperty("unread").GetInt32());

            // Another player can neither read nor write it; a conversation before its first message is empty
            var other = Client("p5");
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/chat/conversations/d-1-2/messages")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { text = "hey" })).StatusCode);
            Assert.Equal("[]", await other.GetStringAsync("/chat/conversations"));
            Assert.Equal("[]", await other.GetStringAsync("/chat/conversations/d-1-5/messages"));
            // Wrong ids and texts
            Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync("/chat/conversations/d-2-1/messages")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync("/chat/conversations/..%2Fx/messages")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { text = "  " })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { text = new string('a', 2001) })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/chat/conversations")).StatusCode);
        }

        [Fact]
        public async Task AGroup_TalksWithPictures_AndWhoLeavesIsOut()
        {
            var player = Client("user");
            var five = Client("p5");
            HttpResponseMessage made = await player.PostAsJsonAsync("/chat/groups", new { name = " Soirée Mario Kart ", members = new[] { 1, 5, 2, 5 } });
            Assert.Equal(HttpStatusCode.OK, made.StatusCode);
            string id;
            using (JsonDocument group = JsonDocument.Parse(await made.Content.ReadAsStringAsync()))
            {
                id = group.RootElement.GetProperty("id").GetString()!;
                Assert.Equal("Soirée Mario Kart", group.RootElement.GetProperty("name").GetString());
                Assert.Equal(new[] { 1, 5, 2 }, group.RootElement.GetProperty("members").EnumerateArray().Select(m => m.GetInt32()));
            }
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/chat/groups", new { name = "Seul", members = new[] { 2 } })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/chat/groups", new { name = "", members = new[] { 1 } })).StatusCode);

            // A picture: only a real one is kept, and only the group sees it
            using (var png = new ByteArrayContent(Png))
                Assert.Equal(HttpStatusCode.OK, (await five.PostAsync($"/chat/conversations/{id}/pictures?text=regardez", png)).StatusCode);
            using (var page = new ByteArrayContent("<html><script>alert(1)</script>"u8.ToArray()))
                Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await five.PostAsync($"/chat/conversations/{id}/pictures", page)).StatusCode);
            string picture;
            using (JsonDocument messages = JsonDocument.Parse(await player.GetStringAsync($"/chat/conversations/{id}/messages")))
            {
                JsonElement sent = Assert.Single(messages.RootElement.EnumerateArray());
                Assert.Equal("regardez", sent.GetProperty("text").GetString());
                picture = sent.GetProperty("picture").GetString()!;
                Assert.EndsWith(".png", picture);
            }
            HttpResponseMessage shown = await player.GetAsync($"/chat/conversations/{id}/pictures/{picture}");
            Assert.Equal("image/png", shown.Content.Headers.ContentType!.MediaType);
            Assert.Equal(Png, await shown.Content.ReadAsByteArrayAsync());
            Assert.Equal(HttpStatusCode.NotFound, (await Client("p7").GetAsync($"/chat/conversations/{id}/pictures/{picture}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync($"/chat/conversations/{id}/pictures/..%2F..%2Fconversations.json")).StatusCode);

            // Renamed, a player added; who leaves can no longer write
            Assert.Equal(HttpStatusCode.OK, (await five.PutAsJsonAsync($"/chat/groups/{id}", new { name = "Mario Kart", add = new[] { 7 } })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Client("p7").GetAsync($"/chat/conversations/{id}/messages")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await five.DeleteAsync($"/chat/groups/{id}/members/me")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await five.PostAsJsonAsync($"/chat/conversations/{id}/messages", new { text = "re" })).StatusCode);
            Assert.Equal("[]", await five.GetStringAsync("/chat/conversations"));
            using (JsonDocument list = JsonDocument.Parse(await player.GetStringAsync("/chat/conversations")))
                Assert.Equal("Mario Kart", list.RootElement[0].GetProperty("name").GetString());
        }

        [Fact]
        public async Task TheChat_ForgetsWhatIsOlderThan90Days()
        {
            var player = Client("user");
            Assert.Equal(HttpStatusCode.OK, (await player.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { text = "vieux" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await player.PostAsJsonAsync("/chat/conversations/d-2-5/messages", new { text = "ancien" })).StatusCode);
            using (var png = new ByteArrayContent(Png))
                Assert.Equal(HttpStatusCode.OK, (await player.PostAsync("/chat/conversations/d-2-5/pictures", png)).StatusCode);
            var store = factory.Services.GetRequiredService<ChatStore>();
            store.Backdate("d-1-2", TimeSpan.FromDays(91));
            store.PruneNow();
            // The silent conversation goes; the other stays
            using (JsonDocument list = JsonDocument.Parse(await player.GetStringAsync("/chat/conversations")))
                Assert.Equal("d-2-5", Assert.Single(list.RootElement.EnumerateArray()).GetProperty("id").GetString());
            Assert.Equal("[]", await player.GetStringAsync("/chat/conversations/d-1-2/messages"));
            Assert.False(File.Exists(Path.Combine(chat, "messages", "d-1-2.jsonl")));
            Assert.Single(Directory.GetFiles(Path.Combine(chat, "pictures", "d-2-5")));
        }

        [Fact]
        public async Task TheNews_StaysAfter90DaysSilent_AndDoesNotPostAGameAgain()
        {
            var admin = Client("admin");
            var hades = new { kind = "pc", id = 12, title = "Hades" };
            Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/chat/news/games", hades)).StatusCode);
            var store = factory.Services.GetRequiredService<ChatStore>();
            store.Backdate("news", TimeSpan.FromDays(91));
            store.PruneNow();
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/chat/news/games", hades)).StatusCode);
        }

        [Fact]
        public async Task AConversationBetweenTwo_HasOneIdOnly()
        {
            var player = Client("user");
            Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync("/chat/conversations/d-02-5/messages", new { text = "bis" })).StatusCode);
            Assert.Null(ChatStore.DirectMembers("d-02-5"));
            Assert.Equal((2, 5), ChatStore.DirectMembers("d-2-5"));
        }

        [Fact]
        public async Task ThePicturesOfAPlayer_HaveADailyCap()
        {
            var store = factory.Services.GetRequiredService<ChatStore>();
            store.PicturesPerDay = Png.Length * 2;
            var player = Client("user");
            for (int n = 0; n < 2; n++)
                using (var png = new ByteArrayContent(Png))
                    Assert.Equal(HttpStatusCode.OK, (await player.PostAsync("/chat/conversations/d-2-5/pictures", png)).StatusCode);
            using (var png = new ByteArrayContent(Png))
                Assert.Equal(HttpStatusCode.TooManyRequests, (await player.PostAsync("/chat/conversations/d-2-5/pictures", png)).StatusCode);
            // Another player has their own
            using (var png = new ByteArrayContent(Png))
                Assert.Equal(HttpStatusCode.OK, (await Client("p5").PostAsync("/chat/conversations/d-2-5/pictures", png)).StatusCode);
        }

        [Fact]
        public async Task TheChat_IsSealedOnTheDisk_AndOpensWithItsKeyOnly()
        {
            var player = Client("user");
            Assert.Equal(HttpStatusCode.OK, (await player.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { text = "mon code secret : 4242" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await player.PostAsJsonAsync("/chat/groups", new { name = "Raid du jeudi", members = new[] { 1 } })).StatusCode);
            using (var png = new ByteArrayContent(Png))
                Assert.Equal(HttpStatusCode.OK, (await player.PostAsync("/chat/conversations/d-1-2/pictures", png)).StatusCode);

            // Nothing readable on the disk: the texts, the group's name, the picture
            string messages = File.ReadAllText(Path.Combine(chat, "messages", "d-1-2.jsonl"));
            Assert.DoesNotContain("4242", messages);
            Assert.DoesNotContain("player", messages);
            Assert.DoesNotContain("Raid", File.ReadAllText(Path.Combine(chat, "conversations.json")));
            byte[] stored = File.ReadAllBytes(Assert.Single(Directory.GetFiles(Path.Combine(chat, "pictures", "d-1-2"))));
            Assert.Null(ChatStore.PictureType(stored));
            // The key is beside the folder, not in it, and only the service reads it
            Assert.True(File.Exists(chat + ".key"));
            Assert.Empty(Directory.GetFiles(chat, "*.key", SearchOption.AllDirectories));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(chat + ".key"));

            // The service shows it opened, and opens it again after a restart
            using (JsonDocument shown = JsonDocument.Parse(await player.GetStringAsync("/chat/conversations/d-1-2/messages")))
                Assert.Equal("mon code secret : 4242", shown.RootElement[0].GetProperty("text").GetString());
            var options = new UploaderOptions { GameVaultUrl = "http://gamevault.test/", FilesDirectory = files, ChatDirectory = chat };
            var restarted = new ChatStore(options, Microsoft.Extensions.Logging.Abstractions.NullLogger<ChatStore>.Instance);
            Assert.Equal("mon code secret : 4242", restarted.Messages("d-1-2", null, 50)[0].Text);
            Assert.Contains(restarted.ListFor(2), s => s.Conversation.Name == "Raid du jeudi");

            // Another key opens nothing, and writes nothing over it
            string before = File.ReadAllText(Path.Combine(chat, "conversations.json"));
            var other = new ChatStore(new UploaderOptions { GameVaultUrl = "http://gamevault.test/", FilesDirectory = files, ChatDirectory = chat, ChatKey = Convert.ToBase64String(new byte[32]) },
                Microsoft.Extensions.Logging.Abstractions.NullLogger<ChatStore>.Instance);
            Assert.Throws<InvalidOperationException>(() => other.ListFor(2));
            Assert.Empty(other.Messages("d-1-2", null, 50));
            Assert.Equal(before, File.ReadAllText(Path.Combine(chat, "conversations.json")));
        }

        [Fact]
        public async Task ARetroGamePlayed_ShowsToTheOthers_UntilItStops()
        {
            var player = Client("user");
            var client = factory.Server.CreateWebSocketClient();
            client.ConfigureRequest = request => request.Headers.Authorization = "Bearer admin";
            using var socket = await client.ConnectAsync(new Uri(factory.Server.BaseAddress, "chat/live"), CancellationToken.None);
            var hub = factory.Services.GetRequiredService<ChatHub>();
            for (int i = 0; i < 100 && !hub.IsOnline(1); i++)
                await Task.Delay(20);

            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/activity/retro/me", new { platform = "switch-2", romId = 2777, name = "Star Fox", platformName = "Nintendo Switch 2" })).StatusCode);
            using (JsonDocument now = JsonDocument.Parse(await Client("p5").GetStringAsync("/activity/retro")))
            {
                JsonElement playing = Assert.Single(now.RootElement.EnumerateArray());
                Assert.Equal((2, "Star Fox", "Nintendo Switch 2"), (playing.GetProperty("userId").GetInt32(), playing.GetProperty("name").GetString(), playing.GetProperty("platformName").GetString()));
            }
            // The others hear it at once
            var buffer = new byte[4096];
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                var received = await socket.ReceiveAsync(buffer, timeout.Token);
                using JsonDocument live = JsonDocument.Parse(buffer.AsMemory(0, received.Count));
                Assert.Equal(("retroPlaying", 2, "Star Fox"), (live.RootElement.GetProperty("type").GetString(), live.RootElement.GetProperty("userId").GetInt32(), live.RootElement.GetProperty("playing").GetProperty("name").GetString()));
            }
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PutAsJsonAsync("/activity/retro/me", new { platform = "../x", romId = 1, name = "x" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/activity/retro/me", new { name = "" })).StatusCode);
            Assert.Equal("[]", await player.GetStringAsync("/activity/retro"));
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/activity/retro")).StatusCode);
        }

        [Fact]
        public async Task AMessage_ReachesTheOtherPlayer_AsItIsSent()
        {
            var client = factory.Server.CreateWebSocketClient();
            client.ConfigureRequest = request => request.Headers.Authorization = "Bearer admin";
            using var socket = await client.ConnectAsync(new Uri(factory.Server.BaseAddress, "chat/live"), CancellationToken.None);
            // The service keeps the link just after the handshake
            var hub = factory.Services.GetRequiredService<ChatHub>();
            for (int i = 0; i < 100 && !hub.IsOnline(1); i++)
                await Task.Delay(20);
            Assert.True(hub.IsOnline(1));
            Assert.Equal(HttpStatusCode.OK, (await Client("user").PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { text = "ping" })).StatusCode);
            var buffer = new byte[4096];
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var received = await socket.ReceiveAsync(buffer, timeout.Token);
            using JsonDocument live = JsonDocument.Parse(buffer.AsMemory(0, received.Count));
            Assert.Equal(("message", "ping"), (live.RootElement.GetProperty("type").GetString(), live.RootElement.GetProperty("message").GetProperty("text").GetString()));
            // Not signed in: no live link
            var anonymous = factory.Server.CreateWebSocketClient();
            await Assert.ThrowsAnyAsync<Exception>(() => anonymous.ConnectAsync(new Uri(factory.Server.BaseAddress, "chat/live"), CancellationToken.None));
        }

        [Fact]
        public async Task AMessage_IsAnswered_Reacted_Changed_AndTakenBack_ByItsSenderOnly()
        {
            var player = Client("user");// id 2
            var admin = Client("admin");// id 1
            static async Task<JsonElement> Body(HttpResponseMessage response)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
            }
            string first = (await Body(await player.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { text = "on se fait Hades ?" }))).GetProperty("id").GetString()!;

            // An answer carries a few words of the message answered
            JsonElement answer = await Body(await admin.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { text = "grave", replyTo = first }));
            Assert.Equal((first, "player", "on se fait Hades ?"), (answer.GetProperty("replyTo").GetProperty("id").GetString(),
                answer.GetProperty("replyTo").GetProperty("senderName").GetString(), answer.GetProperty("replyTo").GetProperty("text").GetString()));

            // An emoji: put, put by the other, taken away
            string reactions = $"/chat/conversations/d-1-2/messages/{first}/reactions";
            Assert.Equal(new[] { 1 }, (await Body(await admin.PutAsJsonAsync(reactions, new { emoji = "👍" }))).GetProperty("reactions").GetProperty("👍").EnumerateArray().Select(u => u.GetInt32()));
            Assert.Equal(2, (await Body(await player.PutAsJsonAsync(reactions, new { emoji = "👍" }))).GetProperty("reactions").GetProperty("👍").GetArrayLength());
            Assert.Equal(new[] { 2 }, (await Body(await admin.PutAsJsonAsync(reactions, new { emoji = "👍" }))).GetProperty("reactions").GetProperty("👍").EnumerateArray().Select(u => u.GetInt32()));
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(reactions, new { emoji = "hello" })).StatusCode);

            // Changed and taken back by its sender only
            string message = $"/chat/conversations/d-1-2/messages/{first}";
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync(message, new { text = "piraté" })).StatusCode);
            JsonElement edited = await Body(await player.PutAsJsonAsync(message, new { text = "on se fait Hades II ?" }));
            Assert.Equal("on se fait Hades II ?", edited.GetProperty("text").GetString());
            Assert.NotEqual(JsonValueKind.Null, edited.GetProperty("editedAt").ValueKind);
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.DeleteAsync(message)).StatusCode);
            JsonElement removed = await Body(await player.DeleteAsync(message));
            Assert.True(removed.GetProperty("deleted").GetBoolean());
            Assert.Equal(JsonValueKind.Null, removed.GetProperty("text").ValueKind);
            Assert.Equal(HttpStatusCode.NotFound, (await player.PutAsJsonAsync(message, new { text = "re" })).StatusCode);

            // As the service keeps it, after a restart too: the answer stays, the message taken back has no text
            using (JsonDocument messages = JsonDocument.Parse(await admin.GetStringAsync("/chat/conversations/d-1-2/messages")))
            {
                JsonElement[] all = messages.RootElement.EnumerateArray().ToArray();
                Assert.Equal((true, JsonValueKind.Null), (all[0].GetProperty("deleted").GetBoolean(), all[0].GetProperty("text").ValueKind));
                Assert.Equal("grave", all[1].GetProperty("text").GetString());
                // Its words go from the answer too
                Assert.Equal(JsonValueKind.Null, all[1].GetProperty("replyTo").GetProperty("text").ValueKind);
            }

            // A game shared, an invitation; a wrong game is refused
            JsonElement invite = await Body(await player.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { game = new { kind = "retro", id = 40, platform = "nes", platformName = "NES", title = "Zelda", cover = "roms/3/40/cover/big.png", invite = true } }));
            Assert.Equal(("retro", "Zelda", true), (invite.GetProperty("game").GetProperty("kind").GetString(), invite.GetProperty("game").GetProperty("title").GetString(), invite.GetProperty("game").GetProperty("invite").GetBoolean()));
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { game = new { kind = "retro", id = 40, platform = "../x", title = "Zelda" } })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { game = new { kind = "pc", id = 0, title = "Hades" } })).StatusCode);
            JsonElement evil = await Body(await player.PostAsJsonAsync("/chat/conversations/d-1-2/messages", new { game = new { kind = "retro", id = 41, platform = "nes", title = "X", cover = "../../etc/passwd" } }));
            Assert.Equal(JsonValueKind.Null, evil.GetProperty("game").GetProperty("cover").ValueKind);

            // "Seen": the reader's time, in the list
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync("/chat/conversations/d-1-2/read", null)).StatusCode);
            using (JsonDocument list = JsonDocument.Parse(await player.GetStringAsync("/chat/conversations")))
                Assert.True(list.RootElement[0].GetProperty("readAt").TryGetProperty("1", out _));
        }

        [Fact]
        public async Task TheAnnouncements_AreReadByAll_AndWrittenByTheAdministrators()
        {
            var player = Client("user");
            var admin = Client("admin");
            Assert.Equal(HttpStatusCode.Forbidden, (await player.PostAsJsonAsync("/chat/conversations/news/messages", new { text = "je suis admin" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/chat/conversations/news/messages", new { text = "Maintenance ce soir à 23 h" })).StatusCode);
            // A new game, told once whichever administrator's client saw it
            var hades = new { kind = "pc", id = 12, title = "Hades" };
            Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/chat/news/games", hades)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/chat/news/games", hades)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await player.PostAsJsonAsync("/chat/news/games", new { kind = "pc", id = 13, title = "Celeste" })).StatusCode);

            using (JsonDocument list = JsonDocument.Parse(await player.GetStringAsync("/chat/conversations")))
            {
                JsonElement news = list.RootElement.EnumerateArray().Single(c => c.GetProperty("id").GetString() == "news");
                Assert.Equal((2, "Hades"), (news.GetProperty("unread").GetInt32(), news.GetProperty("last").GetProperty("game").GetProperty("title").GetString()));
            }
            using (JsonDocument messages = JsonDocument.Parse(await Client("p5").GetStringAsync("/chat/conversations/news/messages")))
                Assert.Equal(2, messages.RootElement.GetArrayLength());
            // The players react; only an administrator takes a message back
            string id;
            using (JsonDocument messages = JsonDocument.Parse(await player.GetStringAsync("/chat/conversations/news/messages")))
                id = messages.RootElement[0].GetProperty("id").GetString()!;
            Assert.Equal(HttpStatusCode.OK, (await player.PutAsJsonAsync($"/chat/conversations/news/messages/{id}/reactions", new { emoji = "🎉" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await player.DeleteAsync($"/chat/conversations/news/messages/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync($"/chat/conversations/news/messages/{id}")).StatusCode);
        }

        [Fact]
        public async Task AStatus_AndTheTimePlayed_ShowToTheOthers_AndAnInvisiblePlayerIsOffline()
        {
            var player = Client("user");
            var admin = Client("admin");
            DateTimeOffset since = DateTimeOffset.UtcNow.AddMinutes(-25);
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/chat/presence/me", new { state = "busy", gameId = 12, gameSince = since })).StatusCode);
            using (JsonDocument all = JsonDocument.Parse(await admin.GetStringAsync("/chat/presence")))
            {
                JsonElement mine = all.RootElement.EnumerateArray().Single(s => s.GetProperty("userId").GetInt32() == 2);
                Assert.Equal(("busy", 12), (mine.GetProperty("state").GetString(), mine.GetProperty("gameId").GetInt32()));
                Assert.Equal(since.ToUnixTimeSeconds(), mine.GetProperty("gameSince").GetDateTimeOffset().ToUnixTimeSeconds());
            }
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/chat/presence/me", new { state = "invisible", gameId = 12, gameSince = since })).StatusCode);
            using (JsonDocument all = JsonDocument.Parse(await admin.GetStringAsync("/chat/presence")))
            {
                JsonElement mine = all.RootElement.EnumerateArray().Single(s => s.GetProperty("userId").GetInt32() == 2);
                Assert.Equal(("offline", JsonValueKind.Null), (mine.GetProperty("state").GetString(), mine.GetProperty("gameId").ValueKind));
            }
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PutAsJsonAsync("/chat/presence/me", new { state = "dancing" })).StatusCode);

            // A retro game keeps when it started while it is said again
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/activity/retro/me", new { platform = "nes", romId = 40, name = "Zelda", platformName = "NES" })).StatusCode);
            string started = JsonDocument.Parse(await admin.GetStringAsync("/activity/retro")).RootElement[0].GetProperty("since").GetString()!;
            await Task.Delay(30);
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/activity/retro/me", new { platform = "nes", romId = 40, name = "Zelda", platformName = "NES" })).StatusCode);
            Assert.Equal(started, JsonDocument.Parse(await admin.GetStringAsync("/activity/retro")).RootElement[0].GetProperty("since").GetString());
        }

        [Fact]
        public async Task WhoWrites_IsSeenLive_ByTheOtherOnly()
        {
            var client = factory.Server.CreateWebSocketClient();
            client.ConfigureRequest = request => request.Headers.Authorization = "Bearer admin";
            using var socket = await client.ConnectAsync(new Uri(factory.Server.BaseAddress, "chat/live"), CancellationToken.None);
            var hub = factory.Services.GetRequiredService<ChatHub>();
            for (int i = 0; i < 100 && !hub.IsOnline(1); i++)
                await Task.Delay(20);
            Assert.Equal(HttpStatusCode.NoContent, (await Client("user").PostAsync("/chat/conversations/d-1-2/typing", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Client("p5").PostAsync("/chat/conversations/d-1-2/typing", null)).StatusCode);
            var buffer = new byte[4096];
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var received = await socket.ReceiveAsync(buffer, timeout.Token);
            using JsonDocument live = JsonDocument.Parse(buffer.AsMemory(0, received.Count));
            Assert.Equal(("typing", "d-1-2", 2), (live.RootElement.GetProperty("type").GetString(), live.RootElement.GetProperty("conversationId").GetString(), live.RootElement.GetProperty("userId").GetInt32()));
        }

        [Fact]
        public void ARetroGamesKey_TakesAPlatformWithADash()
        {
            // The Switch 2 is "switch-2": its plays, favorites and achievements were refused, missing from the activity
            Assert.True(RetroPlayerStore.IsValidKey("switch-2:12"));
            Assert.True(RetroPlayerStore.IsValidKey("psx:2161"));
            Assert.False(RetroPlayerStore.IsValidKey("../x:1"));
            Assert.False(RetroPlayerStore.IsValidKey("bad key"));
            Assert.False(RetroPlayerStore.IsValidKey("Switch-2:12"));
            Assert.False(RetroPlayerStore.IsValidKey("switch-2:"));
        }

        [Fact]
        public async Task RetroPlays_CountNoMoreThanTheClock_AndAchievementsAreNotEarnedInTheFuture()
        {
            var player = Client("user");
            object Play(int minutes) => new { romId = 40, platform = "nes", platformName = "NES", name = "Zelda", minutes };
            // A day said twice at once: the second one could not have been played
            Assert.True((await player.PostAsJsonAsync("/retro/players/me/plays", Play(1440))).IsSuccessStatusCode);
            Assert.True((await player.PostAsJsonAsync("/retro/players/me/plays", Play(1440))).IsSuccessStatusCode);
            using (JsonDocument me = JsonDocument.Parse(await player.GetStringAsync("/retro/players/me")))
                Assert.InRange(Assert.Single(me.RootElement.GetProperty("plays").EnumerateArray()).GetProperty("minutes").GetInt32(), 1440, 1442);

            var future = new { title = "Forever first", date = new DateTime(9999, 12, 31, 0, 0, 0, DateTimeKind.Utc) };
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/retro/players/me/achievements/nes/40", new { name = "Zelda", earned = 1, total = 5, unlocks = new[] { future } })).StatusCode);
            using JsonDocument activity = JsonDocument.Parse(await player.GetStringAsync("/retro/activity/achievements"));
            Assert.True(Assert.Single(activity.RootElement.EnumerateArray()).GetProperty("date").GetDateTime().ToUniversalTime() <= DateTime.UtcNow);
        }

        [Fact]
        public async Task RetroPlays_KeepThe500LastGames()
        {
            Directory.CreateDirectory(retroPlayers);
            var old = Enumerable.Range(1, 600).Select(n => new { key = $"nes:{n}", romId = n, platform = "nes", platformName = "NES", name = $"Jeu {n}", minutes = 1, lastPlayed = DateTime.UtcNow.AddDays(-30).AddMinutes(n) });
            File.WriteAllText(Path.Combine(retroPlayers, "2.json"), JsonSerializer.Serialize(new { username = "player", plays = old }));
            var player = Client("user");
            Assert.Equal(HttpStatusCode.NoContent, (await player.PostAsJsonAsync("/retro/players/me/plays", new { romId = 9000, platform = "nes", platformName = "NES", name = "Zelda", minutes = 5 })).StatusCode);
            using JsonDocument me = JsonDocument.Parse(await player.GetStringAsync("/retro/players/me"));
            var keys = me.RootElement.GetProperty("plays").EnumerateArray().Select(p => p.GetProperty("key").GetString()).ToList();
            Assert.Equal(RetroPlayerStore.KeptPlays, keys.Count);
            Assert.Contains("nes:9000", keys);
            Assert.Contains("nes:600", keys);
            Assert.DoesNotContain("nes:1", keys);
        }

        [Fact]
        public async Task RetroAchievements_OfEachPlayer_ShowOnTheirProfileAndInTheActivity()
        {
            var player = Client("user");
            var admin = Client("admin");
            object Game(int earned, params object[] unlocks) => new { name = "Zelda", platformName = "NES", cover = "roms/3/40/cover/big.png", earned, total = 50, unlocks };
            var first = new { title = "First Sword", badge = "https://media.retroachievements.org/Badge/1.png", date = new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc) };
            // A badge elsewhere than RetroAchievements is not shown to the others
            var second = new { title = "Triforce", badge = "https://tracker.example.com/pixel.png", date = new DateTime(2026, 10, 2, 12, 0, 0, DateTimeKind.Utc) };
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/retro/players/me/achievements/nes/40", Game(2, first, second))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PutAsJsonAsync("/retro/players/me/achievements/nes/40", Game(51))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.PutAsJsonAsync("/retro/players/me/achievements/x..y/40", Game(1))).StatusCode);

            using (JsonDocument theirs = JsonDocument.Parse(await admin.GetStringAsync("/retro/players/2")))
            {
                JsonElement zelda = theirs.RootElement.GetProperty("achievements").GetProperty("nes:40");
                Assert.Equal((2, 50, 2), (zelda.GetProperty("earned").GetInt32(), zelda.GetProperty("total").GetInt32(), zelda.GetProperty("unlocks").GetArrayLength()));
            }
            using (JsonDocument activity = JsonDocument.Parse(await admin.GetStringAsync("/retro/activity/achievements")))
            {
                var unlocks = activity.RootElement.EnumerateArray().ToList();
                Assert.Equal(new[] { "Triforce", "First Sword" }, unlocks.Select(u => u.GetProperty("title").GetString()));
                Assert.Equal(("player", "Zelda", "nes", 40), (unlocks[0].GetProperty("username").GetString(), unlocks[0].GetProperty("name").GetString(), unlocks[0].GetProperty("platform").GetString(), unlocks[0].GetProperty("romId").GetInt32()));
                Assert.Equal(JsonValueKind.Null, unlocks[0].GetProperty("badge").ValueKind);
                Assert.Equal("https://media.retroachievements.org/Badge/1.png", unlocks[1].GetProperty("badge").GetString());
            }
            // None earned any more (account changed): the game goes
            Assert.Equal(HttpStatusCode.NoContent, (await player.PutAsJsonAsync("/retro/players/me/achievements/nes/40", Game(0))).StatusCode);
            Assert.Equal("[]", await admin.GetStringAsync("/retro/activity/achievements"));

            // The series of games, from RomM (one game alone is no series)
            using JsonDocument series = JsonDocument.Parse(await player.GetStringAsync("/retro/series"));
            JsonElement zeldas = Assert.Single(series.RootElement.EnumerateArray());
            Assert.Equal("The Legend of Zelda", zeldas.GetProperty("name").GetString());
            Assert.Equal(new long[] { 40, 41 }, zeldas.GetProperty("romIds").EnumerateArray().Select(i => i.GetInt64()));
        }

        [Fact]
        public async Task RetroDownloads_KeepTheirBytes_UnderASpeedLimit()
        {
            using var limited = new HttpRequestMessage(HttpMethod.Get, "/retro/games/40/content");
            limited.Headers.Add("X-Download-Speed-Limit", "1");
            Assert.Equal(FakeRomm.Rom, await (await Client("user").SendAsync(limited)).Content.ReadAsByteArrayAsync());
        }

        [Fact]
        public async Task RetroSaves_AreKeptPerPlayer()
        {
            var player = Client("user");
            var admin = Client("admin");
            Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync("/retro/saves/retroarch/info")).StatusCode);

            byte[] zip = { 0x50, 0x4B, 3, 4, 9 };
            HttpResponseMessage put = await player.PutAsync("/retro/saves/retroarch", new ByteArrayContent(zip));
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            long savedAt = JsonDocument.Parse(await put.Content.ReadAsStringAsync()).RootElement.GetProperty("savedAt").GetInt64();
            using (JsonDocument info = JsonDocument.Parse(await player.GetStringAsync("/retro/saves/retroarch/info")))
                Assert.Equal(savedAt, info.RootElement.GetProperty("savedAt").GetInt64());
            Assert.Equal(zip, await player.GetByteArrayAsync("/retro/saves/retroarch"));

            // Saved again: the previous one goes to the history, and can be taken back
            await Task.Delay(20);
            Assert.Equal(HttpStatusCode.OK, (await player.PutAsync("/retro/saves/retroarch", new ByteArrayContent(new byte[] { 0x50, 0x4B, 3, 4, 10 }))).StatusCode);
            using (JsonDocument history = JsonDocument.Parse(await player.GetStringAsync("/retro/saves/retroarch/history")))
            {
                JsonElement older = Assert.Single(history.RootElement.EnumerateArray());
                Assert.Equal(savedAt, older.GetProperty("savedAt").GetInt64());
                Assert.Equal(zip, await player.GetByteArrayAsync($"/retro/saves/retroarch/history/{older.GetProperty("name").GetString()}"));
            }
            Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync("/retro/saves/retroarch/history/..%2F..%2Fother.zip")).StatusCode);

            // Another player has their own; a bad name or no sign-in gets nothing
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/retro/saves/retroarch")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await player.GetAsync("/retro/saves/..%2Fprofiles")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/retro/saves/retroarch")).StatusCode);
        }

        [Fact]
        public async Task RetroSaves_SavedTwiceAtOnce_BothSucceed()
        {
            var player = Client("user");
            Assert.Equal(HttpStatusCode.OK, (await player.PutAsync("/retro/saves/retroarch", new ByteArrayContent(new byte[] { 0x50, 0x4B, 3, 4, 0 }))).StatusCode);
            var puts = await Task.WhenAll(Enumerable.Range(1, 30).Select(n => player.PutAsync("/retro/saves/retroarch", new ByteArrayContent(new byte[] { 0x50, 0x4B, 3, 4, (byte)n }))));
            Assert.All(puts, p => Assert.Equal(HttpStatusCode.OK, p.StatusCode));
            // Never two saves mixed: the current one and each older one is one of those sent
            static void OneOfThem(byte[] save) => Assert.True(save.Length == 5 && save[..4].SequenceEqual(new byte[] { 0x50, 0x4B, 3, 4 }) && save[4] <= 30, Convert.ToHexString(save));
            OneOfThem(await player.GetByteArrayAsync("/retro/saves/retroarch"));
            using JsonDocument history = JsonDocument.Parse(await player.GetStringAsync("/retro/saves/retroarch/history"));
            Assert.NotEmpty(history.RootElement.EnumerateArray());
            foreach (JsonElement older in history.RootElement.EnumerateArray())
                OneOfThem(await player.GetByteArrayAsync($"/retro/saves/retroarch/history/{older.GetProperty("name").GetString()}"));
        }

        [Fact]
        public async Task RetroSaves_ANewSetIsRefused_WhenThePlayerHasManyAlready()
        {
            string mine = Path.Combine(retroSaves, "2");
            Directory.CreateDirectory(mine);
            for (int n = 0; n < RetroSaveStore.MaxSets; n++)
                File.WriteAllText(Path.Combine(mine, $"set-{n}.zip"), "old");
            var player = Client("user");
            HttpResponseMessage refused = await player.PutAsync("/retro/saves/one-more", new ByteArrayContent(new byte[] { 0x50, 0x4B, 3, 4 }));
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains("sets", await refused.Content.ReadAsStringAsync());
            // The sets the player has can still be saved
            Assert.Equal(HttpStatusCode.OK, (await player.PutAsync("/retro/saves/set-3", new ByteArrayContent(new byte[] { 0x50, 0x4B, 3, 4 }))).StatusCode);
        }

        /// <summary>A save that takes a moment to come, like a real upload.</summary>
        private sealed class SlowSave : HttpContent
        {
            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            {
                await Task.Delay(300);
                await stream.WriteAsync(new byte[] { 0x50, 0x4B, 3, 4 });
            }

            protected override bool TryComputeLength(out long length) { length = 4; return true; }
        }

        [Fact]
        public async Task RetroSaves_NewSetsAtOnce_DoNotGoPastTheCap()
        {
            string mine = Path.Combine(retroSaves, "2");
            Directory.CreateDirectory(mine);
            for (int n = 0; n < RetroSaveStore.MaxSets - 1; n++)
                File.WriteAllText(Path.Combine(mine, $"set-{n}.zip"), "old");
            var player = Client("user");
            var puts = await Task.WhenAll(Enumerable.Range(1, 5).Select(n => player.PutAsync($"/retro/saves/new-{n}", new SlowSave())));
            Assert.Equal(1, puts.Count(p => p.StatusCode == HttpStatusCode.OK));
            Assert.Equal(RetroSaveStore.MaxSets, Directory.GetFiles(mine, "*.zip").Length);
        }

        [Fact]
        public async Task RetroSaves_PastTheTotal_TheOldestVersionsGo_ThenTheSetsThatStillTakeItAllAreRefused()
        {
            var store = factory.Services.GetRequiredService<RetroSaveStore>();
            long total = store.Total;
            string mine = Path.Combine(retroSaves, "2");
            try
            {
                // Another test's 200 small sets may be there too
                store.Total = 10_000;
                Directory.CreateDirectory(Path.Combine(mine, "history"));
                File.WriteAllBytes(Path.Combine(mine, "full.zip"), new byte[4000]);
                string old = Path.Combine(mine, "history", "full-1000.zip"), newer = Path.Combine(mine, "history", "full-2000.zip");
                File.WriteAllBytes(old, new byte[4000]);
                File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
                File.WriteAllBytes(newer, new byte[4000]);
                var player = Client("user");
                // An existing set: the oldest version goes, the save is taken
                HttpResponseMessage taken = await player.PutAsync("/retro/saves/full", new ByteArrayContent(new byte[] { 0x50, 0x4B, 3, 4 }));
                Assert.True(taken.IsSuccessStatusCode, await taken.Content.ReadAsStringAsync() + " " + string.Join(",", Directory.GetFiles(mine, "*", SearchOption.AllDirectories).Select(f => $"{Path.GetFileName(f)}={new FileInfo(f).Length}")));
                Assert.False(File.Exists(old));
                // The current saves alone take it all: refused, existing set or not
                File.WriteAllBytes(Path.Combine(mine, "big.zip"), new byte[20_000]);
                HttpResponseMessage refused = await player.PutAsync("/retro/saves/big", new ByteArrayContent(new byte[] { 0x50, 0x4B, 3, 4 }));
                Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
                Assert.Contains("GB", await refused.Content.ReadAsStringAsync());
            }
            finally
            {
                store.Total = total;
                foreach (string made in new[] { "full.zip", "big.zip" }.Select(f => Path.Combine(mine, f)).Concat(Directory.GetFiles(Path.Combine(mine, "history"), "full-*.zip")))
                    File.Delete(made);
            }
        }

        [Fact]
        public async Task TheWebPage_IsAlsoServedUnderTheGameVaultSite()
        {
            var noRedirect = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var moved = await noRedirect.GetAsync("/sanctuary?install=6");
            Assert.Equal(HttpStatusCode.Redirect, moved.StatusCode);
            Assert.Equal("/sanctuary/?install=6", moved.Headers.Location!.OriginalString);
            Assert.Contains("app.js", await Client(null).GetStringAsync("/sanctuary/"));
            Assert.Equal(HttpStatusCode.OK, (await Client(null).GetAsync("/sanctuary/inject.js")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Client(null).GetAsync("/sanctuary/status")).StatusCode);
            // The game asked from a game page of the GameVault site
            Assert.Contains("\"Prey\"", await Client("user").GetStringAsync("/sanctuary/games/6"));
        }

        [Fact]
        public async Task ThePlayersSaves_AreListedNewestFirst_AndOnlyTheirOwn()
        {
            using JsonDocument list = JsonDocument.Parse(await Client("user").GetStringAsync("/savefiles/7"));
            var names = list.RootElement.EnumerateArray().Select(s => s.GetProperty("name").GetString()).ToList();
            Assert.Equal(new[] { "1760200000000_aaaa-1111.zip", "1760100000000_bbbb-2222.zip", "1760000000000_aaaa-1111.zip" }, names);
            Assert.Equal("bbbb-2222", list.RootElement[1].GetProperty("installationId").GetString());
            Assert.Equal("middle", await Client("user").GetStringAsync("/savefiles/7/1760100000000_bbbb-2222.zip"));
            // Another player's save, a path, or nothing signed in: refused
            Assert.Equal(HttpStatusCode.NotFound, (await Client("user").GetAsync("/savefiles/7/1760300000000_cccc-3333.zip")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Client("user").GetAsync("/savefiles/7/..%2F..%2F1%2Fgames%2F7%2F1760300000000_cccc-3333.zip")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/savefiles/7")).StatusCode);
            Assert.Equal("[]", await Client("user").GetStringAsync("/savefiles/99"));
            using JsonDocument status = JsonDocument.Parse(await Client(null).GetStringAsync("/status"));
            Assert.True(status.RootElement.GetProperty("saveHistory").GetBoolean());
        }

        [Fact]
        public async Task TheWebPage_IsServed_AndSignsInWithTheGameVaultAccount()
        {
            string page = await Client(null).GetStringAsync("/");
            Assert.Contains("Publier un jeu", page);
            Assert.Contains("app.js", page);
            Assert.Equal(HttpStatusCode.OK, (await Client(null).GetAsync("/app.js")).StatusCode);
            // The invitation, without signing in
            string invite = await Client(null).GetStringAsync("/invite");
            Assert.Contains("Rejoignez SanctuaryVault", invite);
            // The names the release publishes (release.yml): the former GameVault-win-Setup.exe answered 404
            foreach (string file in new[] { "SanctuaryVault-win-Setup.exe", "SanctuaryVault.AppImage", "SanctuaryVault-SteamDeck.desktop" })
                Assert.Contains($"releases/latest/download/{file}\"", invite);

            var bad = await Client(null).PostAsJsonAsync("/auth/login", new { username = "admin", password = "wrong" });
            Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
            var good = await Client(null).PostAsJsonAsync("/auth/login", new { username = "admin", password = "secret" });
            Assert.Equal(HttpStatusCode.OK, good.StatusCode);
            using JsonDocument pair = JsonDocument.Parse(await good.Content.ReadAsStringAsync());
            Assert.Equal("admin", pair.RootElement.GetProperty("access_token").GetString());

            var refreshing = Client("refresh-admin");
            Assert.Equal(HttpStatusCode.OK, (await refreshing.PostAsync("/auth/refresh", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).PostAsync("/auth/refresh", null)).StatusCode);

            using JsonDocument me = JsonDocument.Parse(await Client("admin").GetStringAsync("/me"));
            Assert.True(me.RootElement.GetProperty("admin").GetBoolean());
            using JsonDocument player = JsonDocument.Parse(await Client("user").GetStringAsync("/me"));
            Assert.False(player.RootElement.GetProperty("admin").GetBoolean());
        }

        [Fact]
        public async Task TheGamesOfTheServer_AreFoundForTheWebPage()
        {
            using JsonDocument games = JsonDocument.Parse(await Client("admin").GetStringAsync("/games?search=escape"));
            var list = games.RootElement.EnumerateArray().ToList();
            Assert.Equal(2, list.Count);// the deleted one is left out
            Assert.Equal("Escape from Duckov", list[0].GetProperty("title").GetString());
            Assert.Equal(2017, list[1].GetProperty("year").GetInt32());
            Assert.Equal("[]", await Client("admin").GetStringAsync("/games?search=e"));
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/games?search=escape")).StatusCode);
        }

        /// <summary>
        /// A LAN room: made with its ZeroTier network (broadcast on) and its owner's PC let in; a private room is joined
        /// by its code only; the 8th player fills it; leaving shuts the PC out, passes the room on, then deletes the network.
        /// </summary>
        [Fact]
        public async Task ARoom_LetsItsPlayersPcsInItsNetwork_ThenGoesWithTheLast()
        {
            HttpClient owner = Client("user"), other = Client("admin");
            Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/rooms", new { name = "Soirée", nodeId = "not-a-node" })).StatusCode);
            var made = await owner.PostAsJsonAsync("/rooms", new { name = "Soirée AoE", gameId = 6, gameTitle = "Age of Empires II", @public = false, nodeId = "aaaaaaaa01" });
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
            string id, code;
            using (JsonDocument room = JsonDocument.Parse(await made.Content.ReadAsStringAsync()))
            {
                id = room.RootElement.GetProperty("id").GetString()!;
                code = room.RootElement.GetProperty("code").GetString()!;
                Assert.Equal("10.147.1.1", Assert.Single(room.RootElement.GetProperty("members").EnumerateArray()).GetProperty("ip").GetString());
            }
            Assert.Equal("c4576f0616000001", id);
            Assert.Contains(zeroTier.Calls, c => c.StartsWith("POST /controller/network/c4576f0616______") && c.Contains("\"enableBroadcast\":true") && c.Contains("10.147.1.0/24"));
            Assert.Contains("POST /controller/network/c4576f0616000001/member/aaaaaaaa01 {\"authorized\":true,\"ipAssignments\":[\"10.147.1.1\"]}", zeroTier.Calls);

            // Private: the others do not see it, nor join it by its id; by its code (any case, any dash) they do
            Assert.Equal("[]", await other.GetStringAsync("/rooms"));
            Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync("/rooms/join", new { roomId = id, nodeId = "bbbbbbbb02" })).StatusCode);
            var joined = await other.PostAsJsonAsync("/rooms/join", new { code = code[..3].ToLowerInvariant() + "-" + code[3..], nodeId = "bbbbbbbb02" });
            Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
            Assert.Contains("POST /controller/network/c4576f0616000001/member/bbbbbbbb02 {\"authorized\":true,\"ipAssignments\":[\"10.147.1.2\"]}", zeroTier.Calls);
            using (JsonDocument mine = JsonDocument.Parse(await other.GetStringAsync("/rooms")))
                Assert.Equal(2, Assert.Single(mine.RootElement.EnumerateArray()).GetProperty("members").GetArrayLength());

            // Full at 8
            for (int n = 10; n < 16; n++)
                Assert.Equal(HttpStatusCode.OK, (await Client($"p{n}").PostAsJsonAsync("/rooms/join", new { code, nodeId = $"cccccccc{n}" })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await Client("p16").PostAsJsonAsync("/rooms/join", new { code, nodeId = "cccccccc16" })).StatusCode);

            // Only the owner chooses the game; the owner leaves: shut out, the room passes on
            Assert.Equal(HttpStatusCode.Forbidden, (await other.PutAsJsonAsync($"/rooms/{id}/game", new { gameId = 5, gameTitle = "Duckov" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/rooms/{id}/leave", null)).StatusCode);
            Assert.Contains("POST /controller/network/c4576f0616000001/member/aaaaaaaa01 {\"authorized\":false}", zeroTier.Calls);
            Assert.Contains("DELETE /controller/network/c4576f0616000001/member/aaaaaaaa01", zeroTier.Calls);
            Assert.Equal("[]", await owner.GetStringAsync("/rooms"));
            Assert.Equal(HttpStatusCode.NoContent, (await other.PutAsJsonAsync($"/rooms/{id}/game", new { gameId = 5, gameTitle = "Duckov" })).StatusCode);

            // The last one leaves: the network goes
            for (int n = 10; n < 16; n++)
                Assert.Equal(HttpStatusCode.NoContent, (await Client($"p{n}").PostAsync($"/rooms/{id}/leave", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await other.PostAsync($"/rooms/{id}/leave", null)).StatusCode);
            Assert.Contains("DELETE /controller/network/c4576f0616000001", zeroTier.Calls);
            Assert.Equal("[]", await other.GetStringAsync("/rooms"));

            // A public room: seen and joined by its id
            using (JsonDocument room = JsonDocument.Parse(await (await owner.PostAsJsonAsync("/rooms", new { name = "Ouverte", @public = true, nodeId = "aaaaaaaa01" })).Content.ReadAsStringAsync()))
                id = room.RootElement.GetProperty("id").GetString()!;
            Assert.Equal(HttpStatusCode.OK, (await other.PostAsJsonAsync("/rooms/join", new { roomId = id, nodeId = "bbbbbbbb02" })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/rooms")).StatusCode);
        }

        [Fact]
        public async Task TheGamesPlayableInLan_AreFoundOnPcGamingWiki_ThenAnAdministratorDecides()
        {
            // The library read on the wiki in the background, each game once, by its metadata's title: "Escape From Duckov" has
            // no page, the wiki's search finds "Escape from Duckov" (not its sequel), in LAN with 4 players
            string found = await Client("admin").GetStringAsync("/lan-games");
            for (int i = 0; i < 200 && (found != """[{"id":5,"players":4}]""" || wiki.Asked.Count < 3); i++)
            {
                await Task.Delay(50);
                found = await Client("admin").GetStringAsync("/lan-games");
            }
            Assert.Equal("""[{"id":5,"players":4}]""", found);
            Assert.Equal(new[] { "Escape From Duckov", "Escape from Duckov", "Prey" }, wiki.Asked.Order(StringComparer.Ordinal));

            // Only an administrator decides, and wins over the wiki both ways
            Assert.Equal(HttpStatusCode.Forbidden, (await Client("user").PutAsJsonAsync("/lan-games/6", new { lan = true })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Client("admin").PutAsJsonAsync("/lan-games/6", new { lan = true })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Client("admin").PutAsJsonAsync("/lan-games/5", new { lan = false })).StatusCode);
            Assert.Equal("""[{"id":6,"players":null}]""", await Client("user").GetStringAsync("/lan-games"));
        }

        [Fact]
        public async Task AGamesPage_GetsItsKnownProblemsFromPcGamingWiki_AndHowItRunsOnLinux()
        {
            PcGameHelpEndpoints.Cache.Clear();
            // By its metadata's title: the issues and the essential improvements, each a link to its place on the page
            using JsonDocument help = JsonDocument.Parse(await Client("user").GetStringAsync("/pc-games/9/help"));
            JsonElement root = help.RootElement;
            Assert.Equal("https://www.pcgamingwiki.com/wiki/Elden_Ring", root.GetProperty("wiki").GetString());
            Assert.Equal(new[]
            {
                "improvement|Skip intro videos|https://www.pcgamingwiki.com/wiki/Elden_Ring#Skip_intro_videos",
                "unresolved|Random stutter in open areas|https://www.pcgamingwiki.com/wiki/Elden_Ring#Random_stutter_in_open_areas",
                "fixed|Crash at Bandai Namco logo & white screen|https://www.pcgamingwiki.com/wiki/Elden_Ring#Crash_at_Bandai_Namco_logo_%26_white_screen",
            }, root.GetProperty("issues").EnumerateArray().Select(i => $"{i.GetProperty("kind").GetString()}|{i.GetProperty("title").GetString()}|{i.GetProperty("url").GetString()}"));
            Assert.Equal(1245620, root.GetProperty("steamAppId").GetInt32());
            Assert.Equal("gold", root.GetProperty("protonDb").GetProperty("tier").GetString());
            Assert.Equal(2116, root.GetProperty("protonDb").GetProperty("total").GetInt32());
            Assert.Equal(0, root.GetProperty("linux").GetProperty("worked").GetInt32());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("linux").GetProperty("mine").ValueKind);

            // A player says it worked on a Steam Deck; asked twice, the last answer is kept
            Assert.Equal(HttpStatusCode.OK, (await Client("user").PutAsJsonAsync("/pc-games/9/linux-report", new { worked = false, device = "Steam Deck" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Client("user").PutAsJsonAsync("/pc-games/9/linux-report", new { worked = true, note = " Parfait avec Proton 9 ", device = "Steam Deck" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await Client("user").PutAsJsonAsync("/pc-games/9/linux-report", new { worked = true, note = new string('a', 301) })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).PutAsJsonAsync("/pc-games/9/linux-report", new { worked = true })).StatusCode);

            using JsonDocument mine = JsonDocument.Parse(await Client("user").GetStringAsync("/pc-games/9/help"));
            Assert.Equal("Parfait avec Proton 9", mine.RootElement.GetProperty("linux").GetProperty("mine").GetProperty("note").GetString());
            Assert.Empty(mine.RootElement.GetProperty("linux").GetProperty("reports").EnumerateArray());
            using JsonDocument other = JsonDocument.Parse(await Client("admin").GetStringAsync("/pc-games/9/help"));
            JsonElement linux = other.RootElement.GetProperty("linux");
            Assert.Equal(1, linux.GetProperty("worked").GetInt32());
            Assert.Equal(0, linux.GetProperty("failed").GetInt32());
            JsonElement report = Assert.Single(linux.GetProperty("reports").EnumerateArray());
            Assert.Equal("player", report.GetProperty("username").GetString());
            Assert.Equal("Steam Deck", report.GetProperty("device").GetString());
            // The wiki and ProtonDB asked once for the three pages
            Assert.Single(wiki.Asked, "Elden Ring");
            Assert.Equal(1, protonDb.Calls);

            // A game the wiki knows without problems, nor a Steam number
            using JsonDocument prey = JsonDocument.Parse(await Client("user").GetStringAsync("/pc-games/6/help"));
            Assert.Empty(prey.RootElement.GetProperty("issues").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, prey.RootElement.GetProperty("protonDb").ValueKind);
            Assert.Equal(HttpStatusCode.NotFound, (await Client("user").GetAsync("/pc-games/404/help")).StatusCode);
        }

        [Fact]
        public async Task TheYearsRecap_CountsThePlayersTime_AndRanksThem()
        {
            int year = DateTime.UtcNow.Year;
            using JsonDocument recap = JsonDocument.Parse(await Client("user").GetStringAsync($"/recap/{year}"));
            JsonElement root = recap.RootElement;
            Assert.Equal(90, root.GetProperty("minutes").GetInt32());
            Assert.Equal("Escape from Duckov", root.GetProperty("top")[0].GetProperty("name").GetString());
            Assert.Equal(2, root.GetProperty("rank").GetInt32());
            Assert.Equal(2, root.GetProperty("players").GetInt32());
            Assert.Equal("Peach", root.GetProperty("leaders")[0].GetProperty("username").GetString());
            Assert.Equal(HttpStatusCode.NotFound, (await Client("user").GetAsync($"/recap/{year + 1}")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync($"/recap/{year}")).StatusCode);
        }

        [Fact]
        public async Task ACrackedGamesAchievements_AreCountedWithSteams_AndShownToTheOthers()
        {
            using JsonDocument steamList = JsonDocument.Parse(await Client("user").GetStringAsync("/steam/achievements/1245620"));
            Assert.Equal(2, steamList.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(2.0, steamList.RootElement.GetProperty("achievements")[1].GetProperty("percent").GetDouble());
            using JsonDocument none = JsonDocument.Parse(await Client("user").GetStringAsync("/steam/achievements/42"));
            Assert.Equal(0, none.RootElement.GetProperty("total").GetInt32());

            // The first time a game is told, nothing is new; then what was earned since
            var first = await Client("user").PutAsJsonAsync("/pc-achievements/9/me", new { total = 2, earned = new[] { new { name = "ACH_A", displayName = "Premiers pas", at = (DateTime?)new DateTime(2026, 12, 1) } } });
            Assert.Equal(0, JsonDocument.Parse(await first.Content.ReadAsStringAsync()).RootElement.GetProperty("fresh").GetInt32());
            var second = await Client("user").PutAsJsonAsync("/pc-achievements/9/me", new
            {
                total = 2,
                earned = new[] { new { name = "ACH_A", displayName = "Premiers pas", at = (DateTime?)new DateTime(2026, 12, 1) }, new { name = "ACH_B", displayName = "Rare", at = (DateTime?)new DateTime(2026, 12, 30) } },
            });
            Assert.Equal(1, JsonDocument.Parse(await second.Content.ReadAsStringAsync()).RootElement.GetProperty("fresh").GetInt32());
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).PutAsJsonAsync("/pc-achievements/9/me", new { earned = Array.Empty<object>() })).StatusCode);

            using JsonDocument game = JsonDocument.Parse(await Client("admin").GetStringAsync("/pc-achievements/9"));
            JsonElement row = Assert.Single(game.RootElement.EnumerateArray());
            Assert.Equal("player", row.GetProperty("username").GetString());
            Assert.Equal(2, row.GetProperty("earned").GetInt32());
            Assert.Equal("Rare", row.GetProperty("last")[0].GetProperty("displayName").GetString());
            using JsonDocument mine = JsonDocument.Parse(await Client("admin").GetStringAsync("/pc-achievements/players/2"));
            Assert.Equal(2, mine.RootElement.GetProperty("earned").GetInt32());
            Assert.Equal(1, mine.RootElement.GetProperty("complete").GetInt32());
        }

        [Fact]
        public async Task AWishlist_FindsGamesOnSteam_AndTheCalendarShowsWhatComes_WithWhoWaits()
        {
            using JsonDocument found = JsonDocument.Parse(await Client("user").GetStringAsync("/steam/search?q=hollow"));
            Assert.Equal(new[] { 367520, 1030300 }, found.RootElement.EnumerateArray().Select(f => f.GetProperty("appId").GetInt32()));// not the bundle

            Assert.Equal(HttpStatusCode.OK, (await Client("user").PutAsync("/wishlist/2000001", null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Client("user").PutAsync("/wishlist/2000002", null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Client("user").PutAsync("/wishlist/367520", null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Client("admin").PutAsync("/wishlist/2000001", null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Client("admin").PutAsync("/wishlist/2000003", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Client("user").PutAsync("/wishlist/99", null)).StatusCode);// Steam does not know it
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).PutAsync("/wishlist/367520", null)).StatusCode);

            using JsonDocument mine = JsonDocument.Parse(await Client("user").GetStringAsync("/wishlist"));
            var list = mine.RootElement.EnumerateArray().ToList();
            Assert.Equal(new[] { 367520, 2000002, 2000001 }, list.Select(w => w.GetProperty("appId").GetInt32()));// the last added first
            Assert.True(list[0].GetProperty("isOut").GetBoolean());
            Assert.Equal("2017-02-24", list[0].GetProperty("release").GetProperty("date").GetString());
            Assert.Equal(JsonValueKind.Null, list[1].GetProperty("release").ValueKind);
            Assert.Equal("Coming soon", list[1].GetProperty("dateText").GetString());
            Assert.False(list[2].GetProperty("isOut").GetBoolean());

            // The calendar: what is to come, dated first, with who waits; not the games out long ago
            using JsonDocument calendar = JsonDocument.Parse(await Client("user").GetStringAsync("/wishlist/calendar"));
            var rows = calendar.RootElement.EnumerateArray().ToList();
            Assert.Equal(new[] { 2000001, 2000002 }, rows.Select(r => r.GetProperty("game").GetProperty("appId").GetInt32()));
            Assert.Equal(2, rows[0].GetProperty("players").GetArrayLength());

            Assert.Equal(HttpStatusCode.OK, (await Client("user").DeleteAsync("/wishlist/2000001")).StatusCode);
            using JsonDocument after = JsonDocument.Parse(await Client("user").GetStringAsync("/wishlist/calendar"));
            Assert.Equal(1, after.RootElement[0].GetProperty("players").GetArrayLength());
        }

        [Theory]
        [InlineData("4 Sep, 2025", "2025-09-04", "day")]
        [InlineData("Sep 4, 2025", "2025-09-04", "day")]
        [InlineData("March 2027", "2027-03-01", "month")]
        [InlineData("Q2 2027", "2027-04-01", "quarter")]
        [InlineData("2027", "2027-01-01", "year")]
        [InlineData("Coming soon", null, null)]
        [InlineData("To be announced", null, null)]
        public void SteamsReleaseDates_AreRead_WithHowPreciseTheyAre(string text, string? date, string? precision)
        {
            var release = SteamStore.ParseRelease(text);
            Assert.Equal(date, release?.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(precision, release?.Precision);
        }
    }
}
