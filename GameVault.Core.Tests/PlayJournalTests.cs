using GameVault.Core.Couch;
using GameVault.Core.Library;

namespace GameVault.Core.Tests
{
    public class PlayJournalTests : IDisposable
    {
        private static readonly DateTime Evening = new(2026, 12, 20, 20, 0, 0, DateTimeKind.Utc);
        private readonly string folder = Directory.CreateTempSubdirectory("gv-journal-").FullName;
        private string JournalFile => Path.Combine(folder, "play-journal.json");

        public void Dispose() => Directory.Delete(folder, true);

        [Fact]
        public void TheMinutesOfAGame_MakeItsSessions_KeptInTheFile()
        {
            var journal = new PlayJournal(JournalFile);
            for (int i = 1; i <= 30; i++)
                journal.Minute("pc:793", Evening.AddMinutes(i));
            // A slow server: three minutes without a word, still the same evening
            journal.Minute("pc:793", Evening.AddMinutes(33));
            journal.Minute("pc:12", Evening.AddMinutes(33));
            journal.Minute("pc:793", Evening.AddHours(3));

            var sessions = new PlayJournal(JournalFile).Of("pc:793");
            Assert.Equal(new[] { 1, 31 }, sessions.Select(s => s.Minutes));
            Assert.Equal((Evening, Evening.AddMinutes(33)), (sessions[1].Start, sessions[1].End));
        }

        [Fact]
        public void ARetroGame_IsAddedWhenItEnds_AndTheOldestGo()
        {
            var journal = new PlayJournal(JournalFile);
            journal.Add("retro:nes:40", Evening, 45);
            journal.Add("retro:nes:40", Evening, 0);
            PlaySession session = Assert.Single(journal.Of("retro:nes:40"));
            Assert.Equal((Evening.AddMinutes(-45), 45), (session.Start, session.Minutes));
            Assert.Empty(journal.Of("retro:nes:4"));
        }

        [Fact]
        public void ABrokenFile_IsAnEmptyJournal()
        {
            File.WriteAllText(JournalFile, "[{");
            var journal = new PlayJournal(JournalFile);
            Assert.Empty(journal.Of("pc:1"));
            journal.Minute("pc:1", Evening);
            Assert.Single(new PlayJournal(JournalFile).Of("pc:1"));
        }

        [Fact]
        public void AJourney_IsTheNewestFirst_WithOneSaveADay()
        {
            // At noon here: the same day whatever the time zone
            DateTime noon = DateTime.SpecifyKind(new DateTime(2026, 12, 20, 12, 0, 0), DateTimeKind.Local);
            var steps = GameJourney.Of(new[]
            {
                new JourneyStep(JourneyKind.Save, noon, "first save"),
                new JourneyStep(JourneyKind.Session, noon.AddMinutes(30).ToUniversalTime(), "played"),
                new JourneyStep(JourneyKind.Save, noon.AddHours(1), "last save"),
                new JourneyStep(JourneyKind.Capture, noon.AddDays(1), "capture"),
                new JourneyStep(JourneyKind.Save, noon.AddDays(-1), "the day before"),
            });
            Assert.Equal(new[] { "capture", "last save", "played", "the day before" }, steps.Select(s => s.Title));
            Assert.Equal(2, GameJourney.Of(steps, 2).Count);
        }

        [Fact]
        public void ACode_IsKeptHashed_AndOnlyItOpens()
        {
            string kept = CouchPin.Make("0412");
            Assert.Equal(32 + 1 + 64, kept.Length);
            Assert.NotEqual(kept, CouchPin.Make("0412"));
            Assert.True(CouchPin.Matches(kept, "0412"));
            Assert.False(CouchPin.Matches(kept, "0413"));
            Assert.False(CouchPin.Matches("", "0412"));
            Assert.False(CouchPin.Matches("zz:zz", "0412"));
        }
    }
}
