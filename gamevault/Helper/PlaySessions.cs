using GameVault.Core;
using GameVault.Core.Library;
using System;
using System.Collections.Generic;
using System.IO;

namespace gamevault.Helper
{
    /// <summary>When the profile's games were played on this device (see <see cref="PlayJournal"/>), by the captures' keys ("pc:793").</summary>
    internal static class PlaySessions
    {
        private static readonly object gate = new();
        private static PlayJournal? journal;
        private static string? journalFile;

        private static PlayJournal Journal
        {
            get
            {
                // One per profile, as the captures
                string file = Path.Combine(Path.GetDirectoryName(LoginManager.Instance.GetUserProfile().CollectionsFile)!, "play-journal.json");
                lock (gate)
                {
                    if (journal == null || journalFile != file)
                    {
                        journal = new PlayJournal(file);
                        journalFile = file;
                    }
                    return journal;
                }
            }
        }

        public static IReadOnlyList<PlaySession> Of(string game)
        {
            try { return Journal.Of(game); }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return Array.Empty<PlaySession>();
            }
        }

        /// <summary>The tracker saw this PC game running (each minute).</summary>
        public static void PcMinute(int gameId)
        {
            try { Journal.Minute(GameCaptures.PcKey(gameId), DateTime.UtcNow); }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <summary>A retro game closed after so many minutes.</summary>
        public static void RetroPlayed(RetroGame game, int minutes)
        {
            try { Journal.Add(GameCaptures.RetroKey(game), DateTime.UtcNow, minutes); }
            catch (Exception ex) { Log.Ignored(ex); }
        }
    }
}
