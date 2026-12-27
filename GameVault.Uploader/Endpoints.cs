using System.Text.Json;

namespace GameVault.Uploader
{
    /// <summary>
    /// GET  /invite                               the page to send to a new player (download, sign in)
    /// GET  /status                               uploader version, free space
    /// GET  /uploads/{name}                       bytes received so far, whether the file exists
    /// PUT  /uploads/{name}?offset=N&amp;total=T  appends a chunk (at most 64 MB) at offset N
    /// POST /uploads/{name}/complete?size=S       makes the file visible to the GameVault server
    /// DELETE /uploads/{name}                     drops an unfinished upload
    /// GET  /profiles/{userId}                    the profile chosen by a player (any signed-in player)
    /// PUT  /profiles/{userId}                    saves it (the player themselves, or an administrator)
    /// POST /remote/devices, GET /remote/devices  a client of the signed-in player says it is open / the player's PCs
    /// GET  /remote/installs[?device=]            the player's "install on my PC" requests (or the ones a PC has to take)
    /// POST /remote/installs                      asks one of the player's PCs to install a game
    /// PUT  /remote/installs/{id}, DELETE ...     the PC says what became of it / the player drops it
    /// GET  /game-requests, POST /game-requests   the signed-in player's game requests / asks for a game (RomM-ComM bot)
    /// GET  /game-requests/pending                every player's pending requests, for an administrator
    /// GET  /savefiles/{gameId}                   the cloud saves the server keeps for the signed-in player
    /// GET  /savefiles/{gameId}/{name}            one of them (to restore an older save)
    /// POST /auth/login, POST /auth/refresh       the GameVault sign-in for the web page (forwarded to the server)
    /// GET  /me, GET /games?search=, /games/{id}  the signed-in user, the games already on the server (web page)
    /// GET  /retro/series                         the series of games (RomM's virtual collections)
    /// PUT  /retro/players/me/achievements/{platform}/{romId}, GET /retro/activity/achievements   a game's achievements of the player / the last ones of all
    /// GET  /rooms, POST /rooms                   the LAN rooms the player sees (public, or theirs) / makes one (its ZeroTier network)
    /// POST /rooms/join, POST /rooms/{id}/leave   lets the player's PC in a room (by its code, or a public room) / out of it
    /// PUT  /rooms/{id}/game                      the room's game (its owner)
    /// GET  /lan-games, PUT /lan-games/{gameId}   the games playable in LAN (PCGamingWiki, read in the background) / an administrator marks or unmarks one
    /// POST /reports, GET /reports                a player reports a problem on a game / the reports (all for an administrator, else the player's)
    /// GET  /reports/{id}/diagnostic              what an administrator reads of a report's diagnostic
    /// POST /reports/{id}/resolve                 an administrator says a report is handled
    /// GET  /retro/games/{romId}/logo             a retro game's logo (RomM's from ScreenScraper, else SteamGridDB's); 404 without one
    /// GET  /retro/games/{romId}/hero             a retro game's large picture (ScreenScraper's fanart in RomM, else SteamGridDB's hero); 404 without one
    /// GET  /retro/games/{romId}/files            a retro game's files in RomM (path in its folder, size, category: "update"...)
    /// GET  /retro/games/{romId}/files/{fileId}/content   one of them, in parts when asked
    /// GET  /logos/pc/{gameId}                   a library game's logo from SteamGridDB (STEAMGRIDDB_API_KEY); 404 without one
    /// GET  /retro/emulators                      the emulators given to retro games instead of their console's, and their games
    /// PUT|DELETE /retro/emulators/{id}           an administrator adds, changes or drops one (its builds' https links by system, its program's name; kind "recomp": a program that reads the game's files, with its arguments)
    /// PUT  /retro/emulators/games/{romId}        an administrator gives a RomM game one ({ emulator: null }: its console's again)
    /// GET  /invites, POST /invites, DELETE /invites/{code}   an administrator's invitation codes / a new one, named / an unused one dropped
    /// POST /invites/redeem                       a new account waiting for its activation gives its code (no sign-in: it can not yet)
    /// Uploads need the Authorization header of a GameVault administrator, profiles the one of any GameVault user.
    /// </summary>
    public static class Endpoints
    {
        /// <summary>What any request may send (Kestrel's limit, set in Program): a JSON body is read before the sign-in is checked.</summary>
        public const long MaxBody = 1024 * 1024;

        /// <summary>A route that takes more than <see cref="MaxBody"/>: the routing raises Kestrel's limit for its requests.</summary>
        internal static RouteHandlerBuilder TakesUpTo(this RouteHandlerBuilder route, long bytes) =>
            route.WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(bytes));

        public static void MapUploadEndpoints(this WebApplication app)
        {
            // The page sent to a new player: download and sign in
            app.MapGet("/invite", (IWebHostEnvironment web) => Results.File(web.WebRootFileProvider.GetFileInfo("invite.html").CreateReadStream(), "text/html; charset=utf-8"));

            app.MapGet("/status", (UploadStore store, ProfileStore profiles, SaveStore saves, RemoteInstallStore remote, GameRequestsProxy requests, RommProxy romm, RetroSaveStore retroSaves, RetroPlayerStore retroPlayers, RoomStore rooms, ZeroTierController zeroTier, ReportStore reports, InviteStore invites, GameEmulatorStore emulators, ChatStore chat, ChallengeStore challenges, UploaderOptions options) => Results.Json(new { status = "OK", rommUrl = options.RommPublicUrl?.TrimEnd('/'), version = UploaderOptions.Version, freeSpace = store.FreeSpace(), profiles = profiles.Enabled, saveHistory = saves.Enabled, remoteInstalls = remote.Enabled, gameRequests = requests.Enabled, retro = romm.Enabled, retroSaves = retroSaves.Enabled, retroPlayers = retroPlayers.Enabled, rooms = rooms.Enabled && zeroTier.Enabled, reports = reports.Enabled, invites = invites.Enabled, emulators = emulators.Enabled, chat = chat.Enabled, challenges = challenges.Enabled }));

            // Game requests, kept by the RomM-ComM bot with the ones made in Discord
            app.MapGet("/game-requests", async (HttpRequest request, AdminCheck users, GameRequestsProxy requests, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!requests.Enabled)
                    return Results.Json(new { error = "Game requests are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                var answer = await requests.ListAsync(check.Id, check.User, ct);
                return Results.Content(answer.Body, "application/json", statusCode: answer.Status);
            });

            app.MapGet("/game-requests/pending", async (HttpRequest request, AdminCheck admins, GameRequestsProxy requests, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!requests.Enabled)
                    return Results.Json(new { error = "Game requests are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                var answer = await requests.PendingAsync(ct);
                return Results.Content(answer.Body, "application/json", statusCode: answer.Status);
            });

            app.MapPost("/game-requests", async (GameRequest asked, HttpRequest request, AdminCheck users, GameRequestsProxy requests, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!requests.Enabled)
                    return Results.Json(new { error = "Game requests are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                string game = (asked.Game ?? "").Trim();
                if (game.Length is 0 or > 200)
                    return Results.Json(new { error = "Enter the name of the game." }, statusCode: StatusCodes.Status400BadRequest);
                string? details = asked.Details?.Trim() is { Length: > 0 } d ? d[..Math.Min(d.Length, 1000)] : null;
                var answer = await requests.AskAsync(check.Id, check.User, game, details, ct);
                return Results.Content(answer.Body, "application/json", statusCode: answer.Status);
            });

            // The games of the other platforms, from RomM, for every signed-in player
            app.MapGet("/retro/platforms", (HttpContext context, AdminCheck users, RommProxy romm, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => Results.Json(await romm.PlatformsAsync(ct))));
            app.MapGet("/retro/platforms/{platformId:int}/games", (int platformId, HttpContext context, AdminCheck users, RommProxy romm, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => Results.Json(await romm.GamesAsync(platformId, ct))));
            app.MapGet("/retro/media/{**path}", (string path, HttpContext context, AdminCheck users, RommProxy romm, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => { await romm.MediaAsync(path, context.Response, ct); return Results.Empty; }));
            // The games' logos for the living-room mode: fetched once, kept, and sent as pictures
            app.MapGet("/retro/games/{romId:int}/logo", (int romId, HttpContext context, AdminCheck users, RommProxy romm, GameLogos logos, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => Logo(context, await logos.RetroAsync(romId, ct))));
            app.MapGet("/retro/games/{romId:int}/hero", (int romId, HttpContext context, AdminCheck users, RommProxy romm, GameLogos logos, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => Logo(context, await logos.RetroHeroAsync(romId, ct))));
            app.MapGet("/logos/pc/{gameId:int}", async (int gameId, HttpContext context, AdminCheck users, GameVaultProxy gameVault, GameLogos logos, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(context.Request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!logos.HasSteamGrid)
                    return Results.NotFound();
                // The game's title as the server has it: a player does not choose what is searched
                var game = await gameVault.GetGameAsync(context.Request.Headers.Authorization.ToString(), gameId, ct);
                return game == null ? Results.NotFound() : Logo(context, await logos.PcAsync(gameId, game.Title, ct));
            });
            app.MapGet("/retro/platforms/{platformId:int}/firmware", (int platformId, HttpContext context, AdminCheck users, RommProxy romm, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => Results.Json(await romm.FirmwareAsync(platformId, ct))));
            app.MapGet("/retro/firmware/{id:int}/content", (int id, HttpContext context, AdminCheck users, RommProxy romm, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => { await romm.FirmwareContentAsync(id, context.Response, ct); return Results.Empty; }));

            // The saves of the retro games: each player has their own, kept here (RomM only sees the service's account)
            app.MapGet("/retro/saves/{set}/info", (string set, HttpRequest request, AdminCheck users, RetroSaveStore saves, CancellationToken ct) =>
                AsSaverAsync(set, request, users, saves, ct, id =>
                    saves.Get(id, set) is { } found ? Results.Json(new { savedAt = found.SavedAt }) : Results.NotFound()));
            app.MapGet("/retro/saves/{set}", (string set, HttpRequest request, AdminCheck users, RetroSaveStore saves, CancellationToken ct) =>
                AsSaverAsync(set, request, users, saves, ct, id =>
                    saves.Get(id, set) is { } found ? Results.File(found.File, "application/zip", $"{set}.zip") : Results.NotFound()));
            app.MapPut("/retro/saves/{set}", async (string set, HttpContext context, AdminCheck users, RetroSaveStore saves, CancellationToken ct) =>
            {
                // Bigger than the upload chunks Kestrel is limited to
                if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                    limit.MaxRequestBodySize = RetroSaveStore.MaxSize + 1;
                var (refused, id) = await SaverAsync(set, context.Request, users, saves, ct);
                if (refused != null)
                    return refused;
                // One at a time per player: saves at once would all pass the caps before any is written
                SemaphoreSlim saving = saves.SavingOf(id);
                await saving.WaitAsync(ct);
                try
                {
                    if (saves.Refusal(id, set) is string full)
                        return Results.Json(new { error = full }, statusCode: StatusCodes.Status409Conflict);
                    return await saves.SaveAsync(id, set, context.Request.Body, ct) is long savedAt
                        ? Results.Json(new { savedAt })
                        : Results.Json(new { error = $"Saves can have at most {RetroSaveStore.MaxSize >> 20} MB." }, statusCode: StatusCodes.Status413PayloadTooLarge);
                }
                finally { saving.Release(); }
            });
            app.MapGet("/retro/latest", (HttpContext context, AdminCheck users, RommProxy romm, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => Results.Json(await romm.LatestAsync(ct))));

            // The older versions of the retro saves, to go back to one
            app.MapGet("/retro/saves/{set}/history", (string set, HttpRequest request, AdminCheck users, RetroSaveStore saves, CancellationToken ct) =>
                AsSaverAsync(set, request, users, saves, ct, id =>
                    Results.Json(saves.History(id, set).Select(v => new { name = v.Name, savedAt = v.SavedAt, size = v.Size }))));
            app.MapGet("/retro/saves/{set}/history/{name}", (string set, string name, HttpRequest request, AdminCheck users, RetroSaveStore saves, CancellationToken ct) =>
                AsSaverAsync(set, request, users, saves, ct, id =>
                    saves.HistoryFile(id, set, name) is string file ? Results.File(file, "application/zip", name) : Results.NotFound()));

            // Each player's time on the retro games and favorites; the recent plays of all of them
            app.MapGet("/retro/players/me", (HttpRequest request, AdminCheck users, RetroPlayerStore players, CancellationToken ct) =>
                AsRetroPlayerAsync(request, users, players, ct, check => Results.Json(players.Get(check.Id))));
            app.MapGet("/retro/players/{userId:int}", (int userId, HttpRequest request, AdminCheck users, RetroPlayerStore players, CancellationToken ct) =>
                AsRetroPlayerAsync(request, users, players, ct, _ =>
                {
                    var player = players.Get(userId);
                    return Results.Json(new { plays = player.Plays, achievements = player.Achievements });
                }));
            app.MapPut("/retro/players/me/achievements/{platform}/{romId:int}", (string platform, int romId, RetroPlayerStore.GameAchievements game, HttpRequest request, AdminCheck users, RetroPlayerStore players, ChallengeStore challenges, CancellationToken ct) =>
                AsRetroPlayerAsync(request, users, players, ct, check =>
                {
                    string key = $"{platform}:{romId}";
                    if (!RetroPlayerStore.IsValidKey(key) || string.IsNullOrWhiteSpace(game.Name) || game.Total is < 0 or > 10000 || game.Earned < 0 || game.Earned > game.Total)
                        return Results.Json(new { error = "Achievements need a game and 0 to its total earned." }, statusCode: StatusCodes.Status400BadRequest);
                    game.Name = game.Name.Trim()[..Math.Min(game.Name.Trim().Length, 200)];
                    game.PlatformName = (game.PlatformName ?? "")[..Math.Min((game.PlatformName ?? "").Length, 80)];
                    game.Cover = RommProxy.IsMedia(game.Cover) ? game.Cover : null;
                    // Earned in the future: now, so a made-up date does not stay on top of the activity
                    DateTime now = DateTime.UtcNow;
                    game.Unlocks = (game.Unlocks ?? new()).Where(u => !string.IsNullOrWhiteSpace(u.Title))
                        .Select(u => new RetroPlayerStore.Unlock { Title = u.Title.Trim()[..Math.Min(u.Title.Trim().Length, 200)], Badge = RetroPlayerStore.IsBadge(u.Badge) ? u.Badge : null, Date = u.Date.ToUniversalTime() > now ? now : u.Date })
                        .OrderByDescending(u => u.Date).Take(RetroPlayerStore.KeptUnlocks)
                        .ToList();
                    players.SetAchievements(check.Id, check.User, key, game);
                    return ChallengeEndpoints.Told(challenges.Enabled && challenges.SetUnlocks(check.Id, check.User, key, game.Unlocks.Select(u => u.Date)));
                }));
            app.MapGet("/retro/activity/achievements", (HttpRequest request, AdminCheck users, RetroPlayerStore players, CancellationToken ct) =>
                AsRetroPlayerAsync(request, users, players, ct, _ => Results.Json(players.RecentUnlocks(30).Select(a => new
                {
                    userId = a.UserId, username = a.Username, romId = int.Parse(a.Key.Split(':')[1]), platform = a.Key.Split(':')[0],
                    platformName = a.Game.PlatformName, name = a.Game.Name, cover = a.Game.Cover, title = a.Unlock.Title, badge = a.Unlock.Badge, date = a.Unlock.Date,
                }))));
            // The series of games (IGDB's, as RomM groups them): Zelda, Pokémon...
            app.MapGet("/retro/series", (HttpContext context, AdminCheck users, RommProxy romm, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => Results.Json(await romm.SeriesAsync(ct))));
            app.MapPost("/retro/players/me/plays", async (RetroPlayerStore.Play played, HttpRequest request, AdminCheck users, RetroPlayerStore players, ChallengeStore challenges, GameVaultProxy gameVault, CancellationToken ct) =>
            {
                var who = await users.CheckUserAsync(request, ct);
                if (who.Allowed && players.Enabled)
                    // Before the play is kept: the game may be one the player discovers
                    await ChallengeEndpoints.SeedAsync(who.Id, request, challenges, gameVault, players, ct);
                return await AsRetroPlayerAsync(request, users, players, ct, check =>
                {
                    played.Key = $"{played.Platform}:{played.RomId}";
                    if (!RetroPlayerStore.IsValidKey(played.Key) || played.Minutes is < 1 or > 1440 || string.IsNullOrWhiteSpace(played.Name))
                        return Results.Json(new { error = "A play needs a game and 1 to 1440 minutes." }, statusCode: StatusCodes.Status400BadRequest);
                    played.Name = played.Name.Trim()[..Math.Min(played.Name.Trim().Length, 200)];
                    played.PlatformName = (played.PlatformName ?? "")[..Math.Min((played.PlatformName ?? "").Length, 80)];
                    played.Cover = RommProxy.IsMedia(played.Cover) ? played.Cover : null;
                    // Minutes the clock says were not played are not counted, and not refused: the client would send them again
                    int minutes = players.AddPlay(check.Id, check.User, played);
                    if (minutes == 0)
                        return Results.NoContent();
                    return ChallengeEndpoints.Told(challenges.Enabled && challenges.AddPlay(check.Id, check.User, played.Key, minutes));
                });
            });
            app.MapPut("/retro/players/me/favorites", (string[] favorites, HttpRequest request, AdminCheck users, RetroPlayerStore players, CancellationToken ct) =>
                AsRetroPlayerAsync(request, users, players, ct, check =>
                {
                    players.SetFavorites(check.Id, check.User, favorites);
                    return Results.NoContent();
                }));
            app.MapGet("/retro/games/{platform}/{romId:int}/players", (string platform, int romId, HttpRequest request, AdminCheck users, RetroPlayerStore players, CancellationToken ct) =>
                AsRetroPlayerAsync(request, users, players, ct, _ => Results.Json(players.PlayersOf($"{platform}:{romId}").Select(a => new
                {
                    userId = a.UserId, username = a.Username, minutes = a.Play.Minutes, lastPlayed = a.Play.LastPlayed,
                }))));
            app.MapGet("/retro/activity", (HttpRequest request, AdminCheck users, RetroPlayerStore players, CancellationToken ct) =>
                AsRetroPlayerAsync(request, users, players, ct, _ => Results.Json(players.Recent(30).Select(a => new
                {
                    userId = a.UserId, username = a.Username, romId = a.Play.RomId, platform = a.Play.Platform, platformName = a.Play.PlatformName,
                    name = a.Play.Name, cover = a.Play.Cover, minutes = a.Play.Minutes, lastPlayed = a.Play.LastPlayed,
                }))));

            app.MapGet("/retro/games/{id:int}/content", (int id, HttpContext context, AdminCheck users, RommProxy romm, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => { await romm.ContentAsync(id, context.Request, context.Response, ct); return Results.Empty; }));
            // A game in a folder: its files, and one of them (an update added after it was installed)
            app.MapGet("/retro/games/{id:int}/files", (int id, HttpContext context, AdminCheck users, RommProxy romm, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => await romm.FilesAsync(id, ct) is object files ? Results.Json(files) : (IResult)Results.NotFound()));
            app.MapGet("/retro/games/{id:int}/files/{fileId:int}/content", (int id, int fileId, HttpContext context, AdminCheck users, RommProxy romm, CancellationToken ct) =>
                FromRommAsync(context, users, romm, ct, async () => { await romm.FileContentAsync(id, fileId, context.Request, context.Response, ct); return Results.Empty; }));

            // "Install on my PC": the player's clients say they are open, the web page asks one of them for a game,
            // that client takes it and says what became of it (each player sees only their own PCs and requests)
            app.MapPost("/remote/devices", (RemoteDevice device, HttpRequest request, AdminCheck users, RemoteInstallStore remote, CancellationToken ct) =>
                AsPlayerAsync(request, users, remote, ct, id =>
                {
                    string name = (device.Name ?? "").Trim();
                    if (!RemoteInstallStore.IsValidDeviceId(device.Id) || name.Length == 0)
                        return Results.Json(new { error = "A device needs an id and a name." }, statusCode: StatusCodes.Status400BadRequest);
                    remote.Seen(id, device.Id!, name[..Math.Min(name.Length, 64)]);
                    return Results.NoContent();
                }));

            app.MapGet("/remote/devices", (HttpRequest request, AdminCheck users, RemoteInstallStore remote, CancellationToken ct) =>
                AsPlayerAsync(request, users, remote, ct, id =>
                    Results.Json(remote.Devices(id).Select(d => new { id = d.Id, name = d.Name, lastSeen = d.LastSeen, online = d.Online }))));

            // LAN rooms: one ZeroTier network each, the players' PCs let in by the service
            app.MapGet("/rooms", (HttpContext context, AdminCheck users, RoomStore rooms, ZeroTierController zeroTier, CancellationToken ct) =>
                AsRoomPlayerAsync(context, users, rooms, zeroTier, ct, async player => Results.Json((await rooms.VisibleAsync(player.Id)).Select(r => RoomJson(r, player.Id)))));

            app.MapPost("/rooms", (RoomRequest asked, HttpContext context, AdminCheck users, RoomStore rooms, ZeroTierController zeroTier, CancellationToken ct) =>
                AsRoomPlayerAsync(context, users, rooms, zeroTier, ct, async player =>
                {
                    string name = (asked.Name ?? "").Trim();
                    if (name.Length is 0 or > 60)
                        return Results.Json(new { error = "Give the room a name." }, statusCode: StatusCodes.Status400BadRequest);
                    if (!RoomStore.IsValidNodeId(asked.NodeId))
                        return Results.Json(new { error = "This PC's ZeroTier address is missing." }, statusCode: StatusCodes.Status400BadRequest);
                    var (outcome, room) = await rooms.CreateAsync(zeroTier, player.Id, player.User, asked.NodeId!, name, asked.GameId > 0 ? asked.GameId : null, Cut(asked.GameTitle, 200), asked.Public, ct);
                    return outcome == RoomStore.Outcome.Done
                        ? Results.Json(RoomJson(room!, player.Id), statusCode: StatusCodes.Status201Created)
                        : Results.Json(new { error = $"At most {RoomStore.MaxRoomsPerOwner} rooms per player: leave one first." }, statusCode: StatusCodes.Status409Conflict);
                }));

            app.MapPost("/rooms/join", (RoomJoin asked, HttpContext context, AdminCheck users, RoomStore rooms, ZeroTierController zeroTier, CancellationToken ct) =>
                AsRoomPlayerAsync(context, users, rooms, zeroTier, ct, async player =>
                {
                    if (!RoomStore.IsValidNodeId(asked.NodeId))
                        return Results.Json(new { error = "This PC's ZeroTier address is missing." }, statusCode: StatusCodes.Status400BadRequest);
                    var (outcome, room) = await rooms.JoinAsync(zeroTier, player.Id, player.User, asked.NodeId!, asked.RoomId, asked.Code, ct);
                    return outcome switch
                    {
                        RoomStore.Outcome.Done => Results.Json(RoomJson(room!, player.Id)),
                        RoomStore.Outcome.Full => Results.Json(new { error = $"This room is full ({RoomStore.MaxMembers} players)." }, statusCode: StatusCodes.Status409Conflict),
                        _ => Results.Json(new { error = "No room has this code." }, statusCode: StatusCodes.Status404NotFound),
                    };
                }));

            app.MapPost("/rooms/{roomId}/leave", (string roomId, HttpContext context, AdminCheck users, RoomStore rooms, ZeroTierController zeroTier, CancellationToken ct) =>
                AsRoomPlayerAsync(context, users, rooms, zeroTier, ct, async player =>
                    await rooms.LeaveAsync(zeroTier, player.Id, roomId, ct) == RoomStore.Outcome.Done ? Results.NoContent() : Results.NotFound()));

            app.MapPut("/rooms/{roomId}/game", (string roomId, RoomGame asked, HttpContext context, AdminCheck users, RoomStore rooms, ZeroTierController zeroTier, CancellationToken ct) =>
                AsRoomPlayerAsync(context, users, rooms, zeroTier, ct, async player =>
                    await rooms.SetGameAsync(player.Id, roomId, asked.GameId > 0 ? asked.GameId : null, Cut(asked.GameTitle, 200)) switch
                    {
                        RoomStore.Outcome.Done => Results.NoContent(),
                        RoomStore.Outcome.NotOwner => Results.Json(new { error = "Only the room's owner chooses its game." }, statusCode: StatusCodes.Status403Forbidden),
                        _ => Results.NotFound(),
                    }));

            app.MapGet("/lan-games", (HttpContext context, AdminCheck users, RoomStore rooms, ZeroTierController zeroTier, GameVaultProxy gameVault, PcGamingWiki wiki, ILogger<RoomStore> logger, CancellationToken ct) =>
                AsRoomPlayerAsync(context, users, rooms, zeroTier, ct, async _ =>
                {
                    string authorization = context.Request.Headers.Authorization!;
                    rooms.Detect(() => gameVault.AllGamesAsync(authorization, CancellationToken.None), wiki, logger);
                    return Results.Json((await rooms.LanGamesAsync()).Select(g => new { id = g.Id, players = g.Players }));
                }));

            app.MapPut("/lan-games/{gameId:int}", async (int gameId, LanGame asked, HttpContext context, AdminCheck admins, RoomStore rooms, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(context.Request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!rooms.Enabled)
                    return Results.Json(new { error = "LAN rooms are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                await rooms.SetLanGameAsync(gameId, asked.Lan);
                return Results.NoContent();
            });

            // The game of a player who hides what they play: the administrators see it all the same
            app.MapPut("/activity/me", async (HiddenPlay played, HttpRequest request, AdminCheck users, HiddenPlayStore hidden, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                hidden.Set(check.Id, played.GameId, DateTimeOffset.UtcNow);
                return Results.NoContent();
            });

            app.MapGet("/activity/hidden", async (HttpRequest request, AdminCheck admins, HiddenPlayStore hidden, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                return Results.Json(hidden.Now(DateTimeOffset.UtcNow).Select(p => new { user_id = p.UserId, state = "PLAYING", game_id = p.GameId }));
            });

            // Problems reported on a game, for the administrators' console
            app.MapPost("/reports", async (ProblemReport asked, HttpRequest request, AdminCheck users, ReportStore reports, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!reports.Enabled)
                    return Results.Json(new { error = "Problem reports are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                string title = (asked.Title ?? "").Trim();
                if (asked.Kind is not ("pc" or "retro") || title.Length is 0 or > 200 || !ReportStore.Categories.Contains(asked.Category)
                    || asked.Category == "other" && string.IsNullOrWhiteSpace(asked.Details))
                    return Results.Json(new { error = "Describe the problem." }, statusCode: StatusCodes.Status400BadRequest);
                string? diagnostic = asked.Diagnostic?.ValueKind == JsonValueKind.Object ? asked.Diagnostic.Value.GetRawText() : null;
                if (diagnostic?.Length > ReportStore.MaxDiagnosticLength)
                    return Results.Json(new { error = "The diagnostic is too big." }, statusCode: StatusCodes.Status413PayloadTooLarge);
                var added = reports.Add(new ReportStore.Report("", asked.Kind, asked.GameId, Cut(asked.Platform, 50), title, asked.Category!, Cut(asked.Details, 1000), Cut(asked.Context, 300),
                    check.Id, check.User, default, null, null), diagnostic);
                return added == null
                    ? Results.Json(new { error = "You already have many open reports: wait for some to be handled." }, statusCode: StatusCodes.Status409Conflict)
                    : Results.Json(added, statusCode: StatusCodes.Status201Created);
            }).TakesUpTo(4 * ReportStore.MaxDiagnosticLength + MaxBody);// its diagnostic, escaped in the JSON

            app.MapGet("/reports", async (HttpRequest request, AdminCheck users, ReportStore reports, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!reports.Enabled)
                    return Results.Json(new { error = "Problem reports are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                return Results.Json(reports.List(check.Admin ? null : check.Id));
            });

            app.MapGet("/reports/{id}/diagnostic", async (string id, HttpRequest request, AdminCheck admins, ReportStore reports, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                return reports.Diagnostic(id) is string diagnostic ? Results.Text(diagnostic, "application/json") : Results.Json(new { error = "This report no longer exists." }, statusCode: StatusCodes.Status404NotFound);
            });

            app.MapPost("/reports/{id}/resolve", async (string id, HttpRequest request, AdminCheck admins, ReportStore reports, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                return reports.Resolve(id, check.User) ? Results.NoContent() : Results.Json(new { error = "This report no longer exists." }, statusCode: StatusCodes.Status404NotFound);
            });

            // The games using a hypervisor: their first download shows the administrators' text
            app.MapGet("/hypervisor", async (HttpRequest request, AdminCheck users, HypervisorStore hypervisor, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                return hypervisor.Enabled ? Results.Json(hypervisor.Get()) : HypervisorOff();
            });

            app.MapPut("/hypervisor/games/{gameId:int}", async (int gameId, HypervisorGame asked, HttpRequest request, AdminCheck admins, HypervisorStore hypervisor, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!hypervisor.Enabled)
                    return HypervisorOff();
                hypervisor.SetGame(gameId, asked.On);
                return Results.NoContent();
            });

            // The password of a game's archive: read by the players downloading it, set by an administrator
            app.MapGet("/archive-passwords/games/{gameId:int}", async (int gameId, HttpRequest request, AdminCheck users, ArchivePasswordStore passwords, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!passwords.Enabled)
                    return ArchivePasswordsOff();
                string? own = passwords.Get(gameId), usual = own == null ? passwords.Usual() : null;
                // "usual": not the game's own, only worth trying
                return Results.Json(new { password = own ?? usual, usual = usual != null });
            });

            app.MapPut("/archive-passwords/games/{gameId:int}", async (int gameId, ArchivePassword asked, HttpRequest request, AdminCheck admins, ArchivePasswordStore passwords, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!passwords.Enabled)
                    return ArchivePasswordsOff();
                if (asked.Password?.Length > ArchivePasswordStore.MaxLength)
                    return Results.Json(new { error = $"The password is {ArchivePasswordStore.MaxLength} characters at most." }, statusCode: StatusCodes.Status400BadRequest);
                passwords.Set(gameId, asked.Password);
                return Results.NoContent();
            });

            // The emulators given to some retro games instead of their console's, and the games they play
            app.MapGet("/retro/emulators", async (HttpRequest request, AdminCheck users, GameEmulatorStore emulators, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                return emulators.Enabled ? Results.Json(emulators.Get()) : EmulatorsOff();
            });

            app.MapPut("/retro/emulators/{id}", async (string id, GameEmulatorStore.Emulator asked, HttpRequest request, AdminCheck admins, GameEmulatorStore emulators, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!emulators.Enabled)
                    return EmulatorsOff();
                var emulator = asked with { Id = id };
                if (GameEmulatorStore.Invalid(emulator) is string invalid)
                    return Results.Json(new { error = invalid }, statusCode: StatusCodes.Status400BadRequest);
                emulators.Set(emulator);
                return Results.NoContent();
            });

            app.MapDelete("/retro/emulators/{id}", async (string id, HttpRequest request, AdminCheck admins, GameEmulatorStore emulators, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!emulators.Enabled)
                    return EmulatorsOff();
                return emulators.Delete(id) ? Results.NoContent() : Results.NotFound();
            });

            app.MapPut("/retro/emulators/games/{romId:int}", async (int romId, GameEmulatorChoice asked, HttpRequest request, AdminCheck admins, GameEmulatorStore emulators, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!emulators.Enabled)
                    return EmulatorsOff();
                return emulators.SetGame(romId, string.IsNullOrEmpty(asked.Emulator) ? null : asked.Emulator)
                    ? Results.NoContent()
                    : Results.Json(new { error = "There is no such emulator." }, statusCode: StatusCodes.Status404NotFound);
            });

            app.MapPut("/hypervisor/text", async (HypervisorText asked, HttpRequest request, AdminCheck admins, HypervisorStore hypervisor, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!hypervisor.Enabled)
                    return HypervisorOff();
                if ((asked.Text ?? "").Length > 4000)
                    return Results.Json(new { error = "The text is too long." }, statusCode: StatusCodes.Status400BadRequest);
                hypervisor.SetText(asked.Text ?? "");
                return Results.NoContent();
            });

            // Invitation codes: a new account is activated only with one, which then says who used it
            app.MapGet("/invites", async (HttpRequest request, AdminCheck admins, InviteStore invites, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                return invites.Enabled ? Results.Json(invites.List()) : InvitesOff();
            });

            app.MapPost("/invites", async (NewInvite asked, HttpRequest request, AdminCheck admins, InviteStore invites, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!invites.Enabled)
                    return InvitesOff();
                string name = (asked.Name ?? "").Trim();
                if (name.Length is 0 or > 60)
                    return Results.Json(new { error = "Give the invitation a name (who it is for)." }, statusCode: StatusCodes.Status400BadRequest);
                return Results.Json(invites.Create(name, check.User), statusCode: StatusCodes.Status201Created);
            });

            app.MapDelete("/invites/{code}", async (string code, HttpRequest request, AdminCheck admins, InviteStore invites, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                return invites.Delete(code) switch
                {
                    null => Results.NoContent(),
                    "used" => Results.Json(new { error = "This invitation code was used: it stays, to tell who came with it." }, statusCode: StatusCodes.Status409Conflict),
                    _ => Results.Json(new { error = "This invitation code no longer exists." }, statusCode: StatusCodes.Status404NotFound),
                };
            });

            app.MapPost("/invites/redeem", async (RedeemInvite asked, InviteStore invites, GameVaultProxy gameVault, ILogger<InviteStore> logger, CancellationToken ct) =>
            {
                if (!invites.Enabled)
                    return InvitesOff();
                if (string.IsNullOrWhiteSpace(asked.Username) || InviteStore.Normalize(asked.Code).Length == 0)
                    return Results.Json(new { error = "Type your username and your invitation code." }, statusCode: StatusCodes.Status400BadRequest);
                // shortcut: no limit on wrong codes, 60 bits of code can not be guessed; add one if usernames must not be probed
                if (invites.Reserve(asked.Code!) is not InviteStore.Invite invite)
                    return Results.Json(new { error = "This invitation code is not valid or was already used." }, statusCode: StatusCodes.Status404NotFound);
                try
                {
                    if (await gameVault.PendingUserAsync(asked.Username, ct) is not (int id, string username))
                    {
                        invites.Release(invite.Code);
                        return Results.Json(new { error = "No account of this name waits for its activation." }, statusCode: StatusCodes.Status404NotFound);
                    }
                    try
                    {
                        // Not stopped halfway when the player leaves: GameVault may activate the account anyway
                        await gameVault.ActivateAsync(id, CancellationToken.None);
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode is not { } status || (int)status >= 500)
                    {
                        // No clear refusal (timeout, unreachable, server error): the account may be active, asked again
                        try
                        {
                            if (await gameVault.PendingUserAsync(username, CancellationToken.None) is not null)
                            {
                                invites.Release(invite.Code);
                                logger.LogWarning(ex, "The activation of {User} by the invitation {Name} failed: its code is free again", username, invite.Name);
                                return Results.Json(new { error = "The game server could not activate the account. Try again." }, statusCode: StatusCodes.Status502BadGateway);
                            }
                        }
                        catch (Exception again) when (again is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException)
                        {
                            // Still unsure: the code stays reserved
                            logger.LogError(ex, "The activation of {User} by the invitation {Name} is unsure: its code stays reserved", username, invite.Name);
                            return Results.Json(new { error = "The game server could not activate the account." }, statusCode: StatusCodes.Status502BadGateway);
                        }
                    }
                    invites.Use(invite.Code, id, username);
                    logger.LogInformation("Invitation {Name} activated the account {User} ({Id})", invite.Name, username, id);
                    return Results.NoContent();
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException)
                {
                    invites.Release(invite.Code);
                    logger.LogWarning(ex, "An invitation could not activate {User}", asked.Username);
                    return Results.Json(new { error = "The game server could not activate the account." }, statusCode: StatusCodes.Status502BadGateway);
                }
            });

            // The administrators see when each player last had the client open
            app.MapGet("/users/last-seen", async (HttpRequest request, AdminCheck admins, RemoteInstallStore remote, CancellationToken ct) =>
            {
                var check = await admins.CheckAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                return remote.Enabled ? Results.Json(remote.LastSeen()) : Results.Json(new { error = "Remote installs are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            });

            app.MapGet("/remote/installs", (string? device, HttpRequest request, AdminCheck users, RemoteInstallStore remote, CancellationToken ct) =>
                AsPlayerAsync(request, users, remote, ct, id =>
                    Results.Json(remote.List(id, device).Select(e => new
                    {
                        id = e.Id, gameId = e.GameId, title = e.Title, deviceId = e.DeviceId, deviceName = e.DeviceName,
                        status = e.Status, message = e.Message, requestedAt = e.RequestedAt, updatedAt = e.UpdatedAt,
                    }))));

            app.MapPost("/remote/installs", (RemoteInstallRequest asked, HttpRequest request, AdminCheck users, RemoteInstallStore remote, CancellationToken ct) =>
                AsPlayerAsync(request, users, remote, ct, id =>
                {
                    if (asked.GameId <= 0)
                        return Results.Json(new { error = "Choose a game." }, statusCode: StatusCodes.Status400BadRequest);
                    string title = (asked.Title ?? "").Trim();
                    if (title.Length > 200)
                        title = title[..200];
                    return remote.Add(id, asked.GameId, title, asked.DeviceId ?? "") switch
                    {
                        RemoteInstallStore.AddResult.Added => Results.StatusCode(StatusCodes.Status201Created),
                        RemoteInstallStore.AddResult.AlreadyAsked => Results.NoContent(),
                        RemoteInstallStore.AddResult.Full => Results.Json(new { error = $"At most {RemoteInstallStore.MaxPerUser} games can wait." }, statusCode: StatusCodes.Status409Conflict),
                        RemoteInstallStore.AddResult.UnknownDevice => Results.Json(new { error = "Choose one of your PCs." }, statusCode: StatusCodes.Status400BadRequest),
                        _ => Results.Json(new { error = "Remote installs are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable),
                    };
                }));

            // The PC says what became of a request: started, or failed with the reason
            app.MapPut("/remote/installs/{installId}", (string installId, RemoteInstallReport report, HttpRequest request, AdminCheck users, RemoteInstallStore remote, CancellationToken ct) =>
                AsPlayerAsync(request, users, remote, ct, id =>
                {
                    if (report.Status is not (RemoteInstallStore.Started or RemoteInstallStore.Failed))
                        return Results.Json(new { error = "The status is started or failed." }, statusCode: StatusCodes.Status400BadRequest);
                    string? message = report.Message?.Trim() is { Length: > 0 } m ? m[..Math.Min(m.Length, 300)] : null;
                    return remote.Report(id, installId, report.Status!, message) ? Results.NoContent() : Results.NotFound();
                }));

            app.MapDelete("/remote/installs/{installId}", (string installId, HttpRequest request, AdminCheck users, RemoteInstallStore remote, CancellationToken ct) =>
                AsPlayerAsync(request, users, remote, ct, id =>
                {
                    remote.Remove(id, installId);
                    return Results.NoContent();
                }));

            // The web page signs in with the GameVault account through here: same origin, nothing to allow on the server
            app.MapPost("/auth/login", async (LoginRequest login, HttpRequest request, GameVaultProxy gameVault, CancellationToken ct) =>
            {
                if (string.IsNullOrWhiteSpace(login.Username) || string.IsNullOrEmpty(login.Password))
                    return Results.Json(new { message = "Enter the user name and the password." }, statusCode: StatusCodes.Status400BadRequest);
                var answer = await gameVault.LoginAsync(login.Username.Trim(), login.Password, request.Headers.UserAgent.ToString(), ct);
                if (answer.Status != 200)
                    await Task.Delay(800, ct);// a little slower to guess passwords
                return Results.Content(answer.Body, "application/json", statusCode: answer.Status);
            });

            app.MapPost("/auth/refresh", async (HttpRequest request, GameVaultProxy gameVault, CancellationToken ct) =>
            {
                string? authorization = request.Headers.Authorization;
                if (string.IsNullOrEmpty(authorization))
                    return Results.Json(new { message = "Sign in again." }, statusCode: StatusCodes.Status401Unauthorized);
                var answer = await gameVault.RefreshAsync(authorization, ct);
                return Results.Content(answer.Body, "application/json", statusCode: answer.Status);
            });

            app.MapGet("/me", async (HttpRequest request, AdminCheck users, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                return check.Allowed
                    ? Results.Json(new { id = check.Id, username = check.User, admin = check.Admin })
                    : Results.Json(new { error = check.Message }, statusCode: check.Status);
            });

            app.MapGet("/games", async (string? search, HttpRequest request, AdminCheck users, GameVaultProxy gameVault, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (string.IsNullOrWhiteSpace(search) || search.Trim().Length < 2)
                    return Results.Json(Array.Empty<object>());
                var games = await gameVault.SearchGamesAsync(request.Headers.Authorization!, search.Trim(), ct);
                return Results.Json(games.Select(g => new { id = g.Id, title = g.Title, version = g.Version, year = g.Year }));
            });

            app.MapGet("/games/{id:int}", async (int id, HttpRequest request, AdminCheck users, GameVaultProxy gameVault, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                var game = await gameVault.GetGameAsync(request.Headers.Authorization!, id, ct);
                return game == null ? Results.NotFound() : Results.Json(new { id = game.Id, title = game.Title });
            });

            app.MapGet("/savefiles/{gameId:int}", async (int gameId, HttpRequest request, AdminCheck users, SaveStore saves, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!saves.Enabled)
                    return Results.Json(new { error = "The save history is not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                return Results.Json(saves.List(check.Id, gameId).Select(s => new { name = s.Name, savedAt = s.SavedAt, size = s.Size, installationId = s.InstallationId }));
            });

            app.MapGet("/savefiles/{gameId:int}/{name}", async (int gameId, string name, HttpRequest request, AdminCheck users, SaveStore saves, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                // Only the signed-in player's own saves
                string? path = saves.PathOf(check.Id, gameId, name);
                return path == null ? Results.NotFound() : Results.File(path, "application/zip", name);
            });

            app.MapGet("/profiles/{userId:int}", async (int userId, HttpRequest request, AdminCheck users, ProfileStore profiles, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (!profiles.Enabled)
                    return Results.Json(new { error = "Profiles are not kept by this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                string? profile = profiles.Get(userId);
                return profile == null ? Results.NotFound() : Results.Content(profile, "application/json");
            });

            app.MapPut("/profiles/{userId:int}", async (int userId, HttpRequest request, AdminCheck users, ProfileStore profiles, CancellationToken ct) =>
            {
                var check = await users.CheckUserAsync(request, ct);
                if (!check.Allowed)
                    return Results.Json(new { error = check.Message }, statusCode: check.Status);
                if (check.Id != userId && !check.Admin)
                    return Results.Json(new { error = "Only this player or an administrator can change this profile." }, statusCode: StatusCodes.Status403Forbidden);
                return await profiles.SaveAsync(userId, request.Body, ct) switch
                {
                    ProfileStore.SaveResult.Saved => Results.NoContent(),
                    ProfileStore.SaveResult.TooLarge => Results.Json(new { error = $"A profile can have at most {ProfileStore.MaxSize} bytes." }, statusCode: StatusCodes.Status413PayloadTooLarge),
                    ProfileStore.SaveResult.Disabled => Results.Json(new { error = "Profiles are not kept by this server." }, statusCode: StatusCodes.Status503ServiceUnavailable),
                    _ => Results.Json(new { error = "A profile is a JSON object." }, statusCode: StatusCodes.Status400BadRequest),
                };
            });

            app.MapGet("/uploads/{name}", async (string name, HttpRequest request, AdminCheck admins, UploadStore store, CancellationToken ct) =>
                await Guarded(name, request, admins, ct, () =>
                {
                    var state = store.GetState(name);
                    return Results.Json(new { received = state.Received, exists = state.Exists, freeSpace = state.FreeSpace });
                }));

            app.MapPut("/uploads/{name}", async (string name, long offset, long? total, HttpRequest request, AdminCheck admins, UploadStore store, ILoggerFactory logs, CancellationToken ct) =>
                await GuardedAsync(name, request, admins, ct, async user =>
                {
                    if (offset == 0)
                        logs.CreateLogger("Uploads").LogInformation("{User} uploads {Name} ({Total} bytes)", user, name, total);
                    var (result, received) = await store.AppendAsync(name, offset, total, request.Body, ct);
                    return result switch
                    {
                        UploadStore.AppendResult.Appended => Results.Json(new { received }),
                        UploadStore.AppendResult.WrongOffset => Results.Json(new { received, error = "The upload continues at another position." }, statusCode: StatusCodes.Status409Conflict),
                        UploadStore.AppendResult.NoSpace => Results.Json(new { received, error = "Not enough free space on the server." }, statusCode: StatusCodes.Status507InsufficientStorage),
                        _ => Results.Json(new { received, error = $"A chunk can have at most {UploadStore.MaxChunkSize} bytes." }, statusCode: StatusCodes.Status413PayloadTooLarge),
                    };
                })).TakesUpTo(UploadStore.MaxChunkSize + 1024);

            app.MapPost("/uploads/{name}/complete", async (string name, long size, bool? overwrite, HttpRequest request, AdminCheck admins, UploadStore store, ILoggerFactory logs, CancellationToken ct) =>
                await GuardedAsync(name, request, admins, ct, async user =>
                {
                    var result = await store.CompleteAsync(name, size, overwrite == true);
                    if (result == UploadStore.CompleteResult.Completed)
                        logs.CreateLogger("Uploads").LogInformation("{User} published {Name}", user, name);
                    return result switch
                    {
                        UploadStore.CompleteResult.Completed => Results.Json(new { name }, statusCode: StatusCodes.Status201Created),
                        UploadStore.CompleteResult.Exists => Results.Json(new { error = "A file with this name already exists on the server." }, statusCode: StatusCodes.Status409Conflict),
                        UploadStore.CompleteResult.WrongSize => Results.Json(new { error = "The upload is not complete." }, statusCode: StatusCodes.Status409Conflict),
                        _ => Results.Json(new { error = "There is no upload with this name." }, statusCode: StatusCodes.Status404NotFound),
                    };
                }));

            app.MapDelete("/uploads/{name}", async (string name, HttpRequest request, AdminCheck admins, UploadStore store, CancellationToken ct) =>
                await GuardedAsync(name, request, admins, ct, async _ =>
                {
                    await store.CancelAsync(name);
                    return Results.NoContent();
                }));
        }

        private static Task<IResult> Guarded(string name, HttpRequest request, AdminCheck admins, CancellationToken ct, Func<IResult> action) =>
            GuardedAsync(name, request, admins, ct, _ => Task.FromResult(action()));

        /// <summary>Remote installs of the signed-in player: checks the sign-in and that the service keeps them.</summary>
        private static async Task<IResult> AsPlayerAsync(HttpRequest request, AdminCheck users, RemoteInstallStore remote, CancellationToken ct, Func<int, IResult> action)
        {
            var check = await users.CheckUserAsync(request, ct);
            if (!check.Allowed)
                return Results.Json(new { error = check.Message }, statusCode: check.Status);
            if (!remote.Enabled)
                return Results.Json(new { error = "Remote installs are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            return action(check.Id);
        }

        private static async Task<IResult> AsRoomPlayerAsync(HttpContext context, AdminCheck users, RoomStore rooms, ZeroTierController zeroTier, CancellationToken ct, Func<AdminCheck.Result, Task<IResult>> action)
        {
            var check = await users.CheckUserAsync(context.Request, ct);
            if (!check.Allowed)
                return Results.Json(new { error = check.Message }, statusCode: check.Status);
            if (!rooms.Enabled || !zeroTier.Enabled)
                return Results.Json(new { error = "LAN rooms are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            try
            {
                return await action(check);
            }
            catch (ZeroTierController.ControllerException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status502BadGateway);
            }
        }

        /// <summary>A room as a player sees it: its code only for its members (a private room is joined by its code).</summary>
        private static object RoomJson(RoomStore.Room room, int userId)
        {
            bool member = room.Members.Any(m => m.UserId == userId);
            return new
            {
                id = room.Id, code = member || room.Public ? room.Code : null, name = room.Name, ownerId = room.OwnerId, ownerName = room.OwnerName,
                gameId = room.GameId, gameTitle = room.GameTitle, @public = room.Public, maxMembers = RoomStore.MaxMembers, member,
                members = room.Members.Select(m => new { userId = m.UserId, userName = m.UserName, nodeId = m.NodeId, ip = m.Ip }),
            };
        }

        private static async Task<IResult> AsRetroPlayerAsync(HttpRequest request, AdminCheck users, RetroPlayerStore players, CancellationToken ct, Func<AdminCheck.Result, IResult> action)
        {
            var check = await users.CheckUserAsync(request, ct);
            if (!check.Allowed)
                return Results.Json(new { error = check.Message }, statusCode: check.Status);
            if (!players.Enabled)
                return Results.Json(new { error = "Retro play times are not kept by this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            return action(check);
        }

        /// <returns>The player's id, or why they can not use these saves.</returns>
        private static async Task<(IResult? Refused, int Id)> SaverAsync(string set, HttpRequest request, AdminCheck users, RetroSaveStore saves, CancellationToken ct)
        {
            var check = await users.CheckUserAsync(request, ct);
            if (!check.Allowed)
                return (Results.Json(new { error = check.Message }, statusCode: check.Status), 0);
            if (!saves.Enabled)
                return (Results.Json(new { error = "Retro saves are not kept by this server." }, statusCode: StatusCodes.Status503ServiceUnavailable), 0);
            return RetroSaveStore.IsValidSet(set) ? (null, check.Id) : (Results.Json(new { error = "Unknown set of saves." }, statusCode: StatusCodes.Status400BadRequest), 0);
        }

        private static async Task<IResult> AsSaverAsync(string set, HttpRequest request, AdminCheck users, RetroSaveStore saves, CancellationToken ct, Func<int, IResult> action)
        {
            var (refused, id) = await SaverAsync(set, request, users, saves, ct);
            return refused ?? action(id);
        }

        private static async Task<IResult> FromRommAsync(HttpContext context, AdminCheck users, RommProxy romm, CancellationToken ct, Func<Task<IResult>> action)
        {
            var check = await users.CheckUserAsync(context.Request, ct);
            if (!check.Allowed)
                return Results.Json(new { error = check.Message }, statusCode: check.Status);
            if (!romm.Enabled)
                return Results.Json(new { error = "The games of the other platforms are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            try
            {
                return await action();
            }
            catch (RommProxy.RommException ex) when (!context.Response.HasStarted)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status502BadGateway);
            }
        }

        private static IResult Logo(HttpContext context, string? file)
        {
            if (file == null)
                return Results.NotFound();
            byte[] start = new byte[12];
            using (FileStream stream = File.OpenRead(file))
                stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
            // Kept by the client too: a game's logo does not change
            context.Response.Headers.CacheControl = "private, max-age=604800";
            return Results.File(file, GameLogos.TypeOf(start) ?? "application/octet-stream");
        }

        private static IResult EmulatorsOff() => Results.Json(new { error = "Emulators by game are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);

        private static IResult ArchivePasswordsOff() => Results.Json(new { error = "Archive passwords are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);

        private static IResult HypervisorOff() => Results.Json(new { error = "Hypervisor notices are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);

        private static IResult InvitesOff() => Results.Json(new { error = "Invitation codes are not available on this server." }, statusCode: StatusCodes.Status503ServiceUnavailable);

        private static string? Cut(string? text, int length) => text?.Trim() is { Length: > 0 } t ? t[..Math.Min(t.Length, length)] : null;

        private static async Task<IResult> GuardedAsync(string name, HttpRequest request, AdminCheck admins, CancellationToken ct, Func<string, Task<IResult>> action)
        {
            if (!UploadStore.IsValidName(name, out string error))
                return Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);
            var check = await admins.CheckAsync(request, ct);
            if (!check.Allowed)
                return Results.Json(new { error = check.Message }, statusCode: check.Status);
            return await action(check.User);
        }
    }

    public sealed record LoginRequest(string? Username, string? Password);
    public sealed record RemoteInstallRequest(int GameId, string? Title, string? DeviceId);
    public sealed record RemoteInstallReport(string? Status, string? Message);
    public sealed record RemoteDevice(string? Id, string? Name);
    public sealed record GameRequest(string? Game, string? Details);
    public sealed record RoomRequest(string? Name, int? GameId, string? GameTitle, bool Public, string? NodeId);
    public sealed record RoomJoin(string? RoomId, string? Code, string? NodeId);
    public sealed record RoomGame(int? GameId, string? GameTitle);
    public sealed record LanGame(bool Lan);
    public sealed record HiddenPlay(int? GameId);
    public sealed record HypervisorGame(bool On);

    public sealed record ArchivePassword(string? Password);

    public sealed record HypervisorText(string? Text);

    public sealed record GameEmulatorChoice(string? Emulator);

    public sealed record NewInvite(string? Name);
    public sealed record RedeemInvite(string? Code, string? Username);
    public sealed record ProblemReport(string? Kind, int GameId, string? Platform, string? Title, string? Category, string? Details, string? Context, JsonElement? Diagnostic = null);
}
