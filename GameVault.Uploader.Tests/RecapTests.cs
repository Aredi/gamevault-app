using GameVault.Uploader;

namespace GameVault.Uploader.Tests
{
    public class RecapTests
    {
        private static ChallengeStore.Week Week(string id, int userId, Dictionary<string, int> minutes, bool done = false) => new()
        {
            Id = id,
            Players = new() { [userId] = new ChallengeStore.Entry { Username = "p" + userId, Minutes = minutes, DoneAt = done ? new DateTime(2026, 11, 20) : null } },
        };

        private static readonly Dictionary<int, IEnumerable<DateTime>> NoUnlocks = new();

        [Fact]
        public void AYearCounts_TheProgressesBegunInIt_AndWhatTheWeeklyLogSawOfOlderOnes()
        {
            var pc = new[]
            {
                new YearRecap.PcProgress(2, "Aredi", 10, "Hades", 600, new DateTime(2026, 2, 1), new DateTime(2026, 3, 1)),
                // Begun in 2025: only the 90 minutes the log saw in 2026
                new YearRecap.PcProgress(2, "Aredi", 11, "Celeste", 5000, new DateTime(2025, 6, 1), new DateTime(2026, 11, 20)),
                // Not played in 2026
                new YearRecap.PcProgress(2, "Aredi", 12, "Prey", 300, new DateTime(2025, 1, 1), new DateTime(2025, 2, 1)),
                new YearRecap.PcProgress(3, "Peach", 10, "Hades", 1200, new DateTime(2026, 5, 1), new DateTime(2026, 5, 2)),
                new YearRecap.PcProgress(4, "Toad", 10, "Hades", 30, new DateTime(2026, 5, 1), new DateTime(2026, 5, 2)),
            };
            var retro = new[] { new YearRecap.RetroPlay(2, "Aredi", "snes:5", "Zelda", 120, new DateTime(2026, 8, 1)) };
            var weeks = new[]
            {
                Week("2026-W47", 2, new() { ["gv:11"] = 60, ["snes:5"] = 10 }, done: true),
                Week("2026-W48", 2, new() { ["gv:11"] = 30 }),
            };
            var unlocks = new Dictionary<int, IEnumerable<DateTime>> { [2] = new[] { new DateTime(2026, 1, 3), new DateTime(2025, 12, 31) } };

            var recap = YearRecap.Compute(2026, 2, pc, retro, weeks, unlocks);

            Assert.Equal(600 + 90 + 120, recap.Me.Minutes);
            Assert.Equal(690, recap.Me.PcMinutes);
            Assert.Equal(120, recap.Me.RetroMinutes);
            Assert.Equal(3, recap.Me.Games);
            Assert.Equal(new[] { "Hades", "Zelda", "Celeste" }, recap.Me.Top.Select(g => g.Name));
            Assert.Equal("2026-W47", recap.Me.BiggestWeek!.Week);
            Assert.Equal(70, recap.Me.BiggestWeek.Minutes);
            Assert.Equal(new DateTime(2026, 11, 16), recap.Me.BiggestWeek.StartsAt);
            Assert.Equal(1, recap.Me.Challenges);
            Assert.Equal(1, recap.Me.Achievements);
            // Peach played more
            Assert.Equal(2, recap.Rank);
            Assert.Equal(3, recap.Players);
            Assert.Equal(new[] { "Peach", "Aredi", "Toad" }, recap.Leaders.Select(l => l.Username));
        }

        [Fact]
        public void ARetroGameAlreadyPlayedBeforeTheYear_CountsOnlyWhatTheLogSaw()
        {
            var retro = new[] { new YearRecap.RetroPlay(2, "Aredi", "psx:9", "Crash", 500, new DateTime(2027, 1, 20)) };
            var weeks = new[]
            {
                Week("2026-W50", 2, new() { ["psx:9"] = 400 }),
                Week("2027-W03", 2, new() { ["psx:9"] = 100 }),
            };
            var recap = YearRecap.Compute(2027, 2, Array.Empty<YearRecap.PcProgress>(), retro, weeks, NoUnlocks);
            Assert.Equal(100, recap.Me.Minutes);
        }

        [Fact]
        public void APlayerWhoDidNotPlay_HasNoRank_ButSeesTheOthers()
        {
            var pc = new[] { new YearRecap.PcProgress(3, "Peach", 10, "Hades", 60, new DateTime(2026, 5, 1), new DateTime(2026, 5, 2)) };
            var recap = YearRecap.Compute(2026, 2, pc, Array.Empty<YearRecap.RetroPlay>(), Array.Empty<ChallengeStore.Week>(), NoUnlocks);
            Assert.Equal(0, recap.Me.Minutes);
            Assert.Empty(recap.Me.Top);
            Assert.Null(recap.Me.BiggestWeek);
            Assert.Equal(0, recap.Rank);
            Assert.Equal(1, recap.Players);
            Assert.Equal("Peach", Assert.Single(recap.Leaders).Username);
        }
    }
}
