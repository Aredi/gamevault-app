using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace GameVault.Core.Retro
{
    /// <summary>
    /// The fan translations of a game in a folder in RomM: the patches of its "translation" folder (.ips, .bps, .ups),
    /// given to RetroArch as it starts the game, which patches it in memory (soft-patching): the game's file stays as it is.
    /// </summary>
    public static partial class RetroTranslations
    {
        /// <summary>A patch: its path in the game's folder ("translation/Mother 3 (FR).ips"), its RomM file when the server has it.</summary>
        public sealed record Patch(string Path, int? Id, long Size)
        {
            /// <summary>"Mother 3 (FR) v1.2": its file's name.</summary>
            public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
            public bool French => IsFrench(Name);
        }

        /// <summary>RetroArch's cores that load the game in memory, where RetroArch patches it (not the cores that read a disc from its file).</summary>
        public static bool CanPatch(RetroSystem system) => system.Core is "mesen" or "snes9x" or "mgba";

        private static string Normal(string path) => path.Replace('\\', '/').TrimStart('/');

        /// <summary>A patch RetroArch applies, in the game's "translation" folder (RomM's category for it).</summary>
        public static bool IsPatch(string path, string? category = null)
        {
            string normal = Normal(path);
            return Flag(normal) != null && !RetroUpdates.IsUnsafe(normal)
                && (string.Equals(category, "translation", StringComparison.OrdinalIgnoreCase) || normal.StartsWith("translation/", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>RetroArch's argument for the patch's kind: "--bps", "--ips", "--ups"; null for another file.</summary>
        public static string? Flag(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".bps" => "--bps",
            ".ips" => "--ips",
            ".ups" => "--ups",
            _ => null,
        };

        [GeneratedRegex(@"(?i)\b(fr|fra|fre|french|fran[cç]ais|francais|traduction|vf)\b|\[T[+-]Fr")]
        private static partial Regex FrenchName();

        public static bool IsFrench(string name) => FrenchName().IsMatch(name);

        /// <summary>
        /// The game's patches: the server's (RomM's files) and the ones in its folder here, once each, the French first.
        /// </summary>
        /// <param name="installed">The files of the game's folder here, relative; none when it is not installed.</param>
        public static IReadOnlyList<Patch> Of(IEnumerable<RetroUpdates.RemoteFile> remote, IEnumerable<string> installed)
        {
            var patches = new Dictionary<string, Patch>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in remote.Where(f => !string.IsNullOrEmpty(f.Path) && IsPatch(f.Path, f.Category)))
                patches[Normal(file.Path)] = new Patch(Normal(file.Path), file.Id, file.Size);
            foreach (string file in installed.Select(Normal).Where(f => IsPatch(f)))
                patches.TryAdd(file, new Patch(file, null, 0));
            return patches.Values.OrderByDescending(p => p.French).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
