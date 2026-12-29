using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameVault.Core.Library
{
    /// <summary>A game played once on this device. <see cref="Game"/>: "pc:793", "retro:psx:2161", as the captures'.</summary>
    public sealed record PlaySession(
        [property: JsonPropertyName("game")] string Game,
        [property: JsonPropertyName("start")] DateTime Start,
        [property: JsonPropertyName("end")] DateTime End,
        [property: JsonPropertyName("minutes")] int Minutes);

    /// <summary>
    /// When a profile's games were played on this device, in a JSON file beside its config: the server only keeps each
    /// game's total and its last time.
    /// </summary>
    public sealed class PlayJournal
    {
        /// <summary>Seen again within this time (a slow server, a game started again at once): the same session.</summary>
        private static readonly TimeSpan Gap = TimeSpan.FromMinutes(5);
        /// <summary>Years of them; the oldest ones go first.</summary>
        public const int Most = 5000;

        private readonly string file;
        private readonly object gate = new();
        private List<PlaySession>? sessions;

        public PlayJournal(string file) => this.file = file;

        /// <summary>A game's sessions, the newest first.</summary>
        public IReadOnlyList<PlaySession> Of(string game)
        {
            lock (gate)
                return Loaded().Where(s => s.Game == game).OrderByDescending(s => s.End).ToList();
        }

        /// <summary>A game that ended, played for so many minutes.</summary>
        public void Add(string game, DateTime end, int minutes)
        {
            if (minutes < 1)
                return;
            lock (gate)
            {
                Loaded().Add(new PlaySession(game, end.AddMinutes(-minutes), end, minutes));
                Save();
            }
        }

        /// <summary>A game seen running, once a minute: its session goes on, or starts.</summary>
        public void Minute(string game, DateTime now)
        {
            lock (gate)
            {
                List<PlaySession> list = Loaded();
                int last = list.FindLastIndex(s => s.Game == game);
                if (last >= 0 && now >= list[last].Start && now - list[last].End <= Gap)
                    list[last] = list[last] with { End = now, Minutes = list[last].Minutes + 1 };
                else
                    list.Add(new PlaySession(game, now.AddMinutes(-1), now, 1));
                Save();
            }
        }

        private List<PlaySession> Loaded()
        {
            if (sessions != null)
                return sessions;
            try { sessions = File.Exists(file) ? JsonSerializer.Deserialize<List<PlaySession>>(File.ReadAllText(file)) ?? new() : new(); }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { sessions = new(); }
            return sessions;
        }

        private void Save()
        {
            if (sessions!.Count > Most)
                sessions.RemoveRange(0, sessions.Count - Most);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // Written aside then moved: never half written
            File.WriteAllText(file + ".part", JsonSerializer.Serialize(sessions));
            File.Move(file + ".part", file, true);
        }
    }

    public enum JourneyKind { Session, Achievement, Capture, Save }

    /// <summary>Something that happened in a game, and its picture (a file or an address).</summary>
    public sealed record JourneyStep(JourneyKind Kind, DateTime At, string Title, string Detail = "", string? Picture = null);

    /// <summary>A game's story for its player: the sessions, the achievements, the captures and the saves on one line of time.</summary>
    public static class GameJourney
    {
        /// <summary>The newest first. A save goes to the cloud each time the game closes: only the last one of a day is told.</summary>
        public static List<JourneyStep> Of(IEnumerable<JourneyStep> steps, int most = 120)
        {
            var saved = new HashSet<DateTime>();
            return steps.OrderByDescending(s => s.At.ToUniversalTime())
                .Where(s => s.Kind != JourneyKind.Save || saved.Add(s.At.ToLocalTime().Date))
                .Take(most).ToList();
        }
    }
}
