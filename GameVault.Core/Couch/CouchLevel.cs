namespace GameVault.Core.Couch
{
    /// <summary>A player's level, as a console's profile: from the achievements earned, the games finished to 100 %, the time played and the challenges of the week done.</summary>
    public sealed record CouchLevel(int Level, string Tier, int Step, double Progress)
    {
        public const string Bronze = "bronze", Silver = "silver", Gold = "gold", Platinum = "platinum";

        /// <summary>The points: an achievement is one, a game at 100 % fifteen, two hours of play one, a challenge of the week ten.</summary>
        public static int Points(int achievements, int mastered, int minutes, int challenges = 0) =>
            Math.Max(0, achievements) + 15 * Math.Max(0, mastered) + Math.Max(0, minutes) / 120 + 10 * Math.Max(0, challenges);

        /// <summary>
        /// Each level asks a little more than the one before (5 points, then 10, 15...). Bronze up to level 9, silver to 24,
        /// gold to 49, platinum after; each in three steps (I, II, III).
        /// </summary>
        public static CouchLevel Of(int achievements, int mastered, int minutes, int challenges = 0)
        {
            int points = Points(achievements, mastered, minutes, challenges);
            int level = 1, needed = 5, spent = 0;
            while (points - spent >= needed)
            {
                spent += needed;
                level++;
                needed = 5 * level;
            }
            (string tier, int from, int to) = level switch
            {
                < 10 => (Bronze, 1, 9),
                < 25 => (Silver, 10, 24),
                < 50 => (Gold, 25, 49),
                _ => (Platinum, 50, 100),
            };
            int step = Math.Min(3, 1 + (level - from) * 3 / (to - from + 1));
            return new CouchLevel(level, tier, step, (double)(points - spent) / needed);
        }
    }
}
