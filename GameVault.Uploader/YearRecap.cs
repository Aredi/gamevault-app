namespace GameVault.Uploader
{
    /// <summary>
    /// A player's year on the server ("Votre 2026 sur le Sanctuary"): the time played, the most played games, the
    /// challenges done, the retro achievements, and where the player stands among the others.
    /// </summary>
    public static class YearRecap
    {
        /// <summary>A GameVault progress: a player's time on a game of the library, all years together.</summary>
        public sealed record PcProgress(int UserId, string Username, int GameId, string Title, int Minutes, DateTime? CreatedAt, DateTime? LastPlayedAt);

        /// <summary>A player's time on a retro game, all years together.</summary>
        public sealed record RetroPlay(int UserId, string Username, string Key, string Name, int Minutes, DateTime LastPlayed);

        public sealed record Game(string Key, string Name, int Minutes);
        public sealed record BigWeek(string Week, DateTime StartsAt, int Minutes);
        public sealed record Leader(string Username, int Minutes);

        public sealed record Player(int UserId, string Username, int Minutes, int PcMinutes, int RetroMinutes, int Games,
            List<Game> Top, BigWeek? BiggestWeek, int Challenges, int Achievements);

        public sealed record Result(int Year, Player Me, int Rank, int Players, List<Leader> Leaders);

        public const int TopGames = 5, Leaders = 3;

        /// <summary>
        /// The time of a game in the year. The weekly log (the challenges', since November 2026) is exact but young;
        /// the totals are all years together. So: a progress begun in the year counts whole; one begun before counts
        /// what the weekly log saw of it. A retro game counts whole when it was played in the year and the log never
        /// saw it before the year, else what the log saw.
        /// shortcut: a retro game played before the log began (before November 2026) and again a later year counts
        /// whole that year; the log alone counts once it covers whole years.
        /// </summary>
        public static Result Compute(int year, int me, IEnumerable<PcProgress> pc, IEnumerable<RetroPlay> retro,
            IEnumerable<ChallengeStore.Week> weeks, IReadOnlyDictionary<int, IEnumerable<DateTime>> unlocks)
        {
            string prefix = $"{year}-W";
            var allWeeks = weeks.ToList();
            var ofYear = allWeeks.Where(w => w.Id.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            var before = allWeeks.Where(w => string.CompareOrdinal(w.Id, prefix) < 0).ToList();

            int Logged(int userId, string key) => ofYear.Sum(w => w.Players.TryGetValue(userId, out var e) ? e.Minutes.GetValueOrDefault(key) : 0);
            bool LoggedBefore(int userId, string key) => before.Any(w => w.Players.TryGetValue(userId, out var e) && e.Minutes.GetValueOrDefault(key) > 0);
            bool InYear(DateTime? date) => date?.Year == year;

            var games = new Dictionary<int, List<(Game Game, bool Pc)>>();
            var names = new Dictionary<int, string>();
            void Add(int userId, string username, Game game, bool isPc)
            {
                if (game.Minutes <= 0)
                    return;
                names.TryAdd(userId, username);
                if (!games.TryGetValue(userId, out var list))
                    games[userId] = list = new();
                list.Add((game, isPc));
            }

            foreach (var p in pc)
            {
                string key = ChallengeStore.LibraryKey(p.GameId);
                int minutes = InYear(p.CreatedAt) ? p.Minutes : InYear(p.LastPlayedAt) ? Logged(p.UserId, key) : 0;
                Add(p.UserId, p.Username, new Game(key, p.Title, minutes), true);
            }
            foreach (var r in retro)
            {
                int minutes = !InYear(r.LastPlayed) ? Logged(r.UserId, r.Key)
                    : LoggedBefore(r.UserId, r.Key) ? Logged(r.UserId, r.Key) : Math.Max(r.Minutes, Logged(r.UserId, r.Key));
                Add(r.UserId, r.Username, new Game(r.Key, r.Name, minutes), false);
            }

            var players = games.Select(g => new
            {
                UserId = g.Key,
                Minutes = g.Value.Sum(x => x.Game.Minutes),
                Pc = g.Value.Where(x => x.Pc).Sum(x => x.Game.Minutes),
            }).OrderByDescending(p => p.Minutes).ThenBy(p => p.UserId).ToList();

            var mine = games.GetValueOrDefault(me) ?? new();
            int myMinutes = mine.Sum(x => x.Game.Minutes);
            int myPc = mine.Where(x => x.Pc).Sum(x => x.Game.Minutes);
            BigWeek? biggest = ofYear
                .Select(w => (w.Id, Minutes: w.Players.TryGetValue(me, out var e) ? e.Minutes.Values.Sum() : 0))
                .Where(w => w.Minutes > 0)
                .OrderByDescending(w => w.Minutes).ThenBy(w => w.Id, StringComparer.Ordinal)
                .Select(w => new BigWeek(w.Id, ChallengeStore.StartOf(w.Id), w.Minutes))
                .FirstOrDefault();
            int challenges = ofYear.Count(w => w.Players.TryGetValue(me, out var e) && e.DoneAt != null);
            int achievements = unlocks.TryGetValue(me, out var dates) ? dates.Count(d => d.Year == year) : 0;
            string username = names.GetValueOrDefault(me) ?? "";

            var player = new Player(me, username, myMinutes, myPc, myMinutes - myPc, mine.Count,
                mine.Select(x => x.Game).OrderByDescending(g => g.Minutes).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Take(TopGames).ToList(),
                biggest, challenges, achievements);
            int rank = myMinutes > 0 ? players.FindIndex(p => p.UserId == me) + 1 : 0;
            var leaders = players.Take(Leaders).Select(p => new Leader(names[p.UserId], p.Minutes)).ToList();
            return new Result(year, player, rank, players.Count, leaders);
        }

        /// <summary>The years a recap is asked for: none before the service's first one, none in the future.</summary>
        public static bool IsAskable(int year, DateTime now) => year >= 2024 && year <= now.Year;

        public static void MapYearRecapEndpoints(this WebApplication app)
        {
            // GET /recap/{year}: the player's year, and the first players of the server by their time
            app.MapGet("/recap/{year:int}", async (int year, HttpRequest request, AdminCheck users, GameVaultProxy gameVault, RetroPlayerStore retro, ChallengeStore challenges, CancellationToken ct) =>
            {
                var (refused, player) = await ChatEndpoints.PlayerAsync(request, users, true, "", ct);
                if (refused != null)
                    return refused;
                if (!IsAskable(year, DateTime.UtcNow))
                    return Results.Json(new { error = "There is no recap of this year." }, statusCode: StatusCodes.Status404NotFound);
                List<PcProgress>? progresses = await gameVault.ProgressesAsync(request.Headers.Authorization!, ct);
                if (progresses == null)
                    return Results.Json(new { error = "GameVault did not give the play times, try again later." }, statusCode: StatusCodes.Status502BadGateway);
                var plays = retro.Recent(int.MaxValue).Select(a => new RetroPlay(a.UserId, a.Username, a.Play.Key, a.Play.Name, a.Play.Minutes, a.Play.LastPlayed)).ToList();
                var weeks = challenges.Enabled ? challenges.AllWeeks() : new();
                var myUnlocks = retro.Get(player.Id).Achievements.Values.SelectMany(a => a.Unlocks.Select(u => u.Date))
                    .Concat(weeks.SelectMany(w => w.Players.TryGetValue(player.Id, out var e) ? e.Unlocks.Values.SelectMany(d => d) : Enumerable.Empty<DateTime>()))
                    .Distinct().ToList();
                Result recap = Compute(year, player.Id, progresses, plays, weeks, new Dictionary<int, IEnumerable<DateTime>> { [player.Id] = myUnlocks });
                return Results.Json(new
                {
                    year = recap.Year,
                    minutes = recap.Me.Minutes,
                    pcMinutes = recap.Me.PcMinutes,
                    retroMinutes = recap.Me.RetroMinutes,
                    games = recap.Me.Games,
                    top = recap.Me.Top.Select(g => new { key = g.Key, name = g.Name, minutes = g.Minutes }),
                    biggestWeek = recap.Me.BiggestWeek == null ? null : new { week = recap.Me.BiggestWeek.Week, startsAt = recap.Me.BiggestWeek.StartsAt, minutes = recap.Me.BiggestWeek.Minutes },
                    challenges = recap.Me.Challenges,
                    achievements = recap.Me.Achievements,
                    rank = recap.Rank,
                    players = recap.Players,
                    leaders = recap.Leaders.Select(l => new { username = l.Username, minutes = l.Minutes }),
                });
            });
        }
    }
}
