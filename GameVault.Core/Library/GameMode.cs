using System;
using System.Collections.Generic;
using System.Linq;

namespace GameVault.Core.Library
{
    /// <summary>
    /// Game mode: the apps the player listed are closed while a game runs and opened again after,
    /// and the client's own notifications wait for the end of the game.
    /// </summary>
    public static class GameMode
    {
        /// <summary>The apps' process names from the setting ("chrome.exe, Spotify; OneDrive"): no ".exe", each once.</summary>
        public static List<string> Apps(string? setting)
        {
            if (string.IsNullOrWhiteSpace(setting))
                return new();
            return setting.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(name => name.Trim('"', ' '))
                .Select(name => name[(name.LastIndexOfAny(new[] { '/', '\\' }) + 1)..])
                .Select(name => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name)
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>One process of a listed app; its path is null when the system hides it (an app run as administrator).</summary>
        public record Running(string Name, int Id, string? Path, bool HasWindow);

        /// <summary>
        /// What to close: every app whose program is known, so it can be opened again after the game.
        /// An app whose program is hidden is left alone, since it could not be brought back.
        /// </summary>
        public static List<(string Name, string Path, List<Running> Processes)> ToClose(IEnumerable<Running> running, IEnumerable<string> apps)
        {
            var listed = new HashSet<string>(apps, StringComparer.OrdinalIgnoreCase);
            return running.Where(p => listed.Contains(p.Name))
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Name: g.Key, Path: g.Select(p => p.Path).FirstOrDefault(p => !string.IsNullOrEmpty(p)), Processes: g.ToList()))
                .Where(g => g.Path != null)
                .Select(g => (g.Name, g.Path!, g.Processes))
                .ToList();
        }

        /// <summary>
        /// After asking an app's windows to close: its leftover processes without a window may be ended (its tray part).
        /// One with a window still open is asking something (a file to save): the app is left as it is.
        /// </summary>
        public static bool MayEnd(IEnumerable<Running> left) => left.All(p => !p.HasWindow);

        /// <summary>The closed apps to open again: those the player did not open again during the game.</summary>
        public static List<string> ToReopen(IEnumerable<(string Name, string Path)> closed, IEnumerable<string> runningNow)
        {
            var running = new HashSet<string>(runningNow, StringComparer.OrdinalIgnoreCase);
            return closed.Where(c => !running.Contains(c.Name)).Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The notifications that waited for the end of the game, as one: the newest first, the others counted.</summary>
        public static (string Title, string Message)? Summary(IReadOnlyList<(string Title, string Message)> held, string title, Func<int, string> others)
        {
            if (held.Count == 0)
                return null;
            if (held.Count == 1)
                return held[0];
            var newest = held.Reverse().Take(3).Select(h => string.IsNullOrEmpty(h.Message) ? h.Title : $"{h.Title}: {h.Message}");
            string text = string.Join("\n", newest);
            if (held.Count > 3)
                text += "\n" + others(held.Count - 3);
            return (title, text);
        }
    }
}
