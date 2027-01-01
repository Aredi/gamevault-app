using GameVault.Core;
using GameVault.Core.Library;
using gamevault.Localization;
using gamevault.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace gamevault.Helper.Integrations
{
    /// <summary>The mods of a PC game installed here: found on GameBanana, Thunderstore or Nexus Mods, put in its folder, taken away again.</summary>
    internal static class PcModsService
    {
        /// <summary>An installation's mods changed (one put or taken away).</summary>
        public static event Action<string>? Changed;

        public static List<PcMod> Installed(string installation) => PcMods.Installed(installation);

        /// <summary>The folder of the game's program, as the player chose it; null when none was.</summary>
        public static string? ProgramFolder(string installation)
        {
            string settings = Path.Combine(installation, "gamevault-exec");
            string executable = File.Exists(settings) ? Preferences.Get(AppConfigKey.Executable, settings) : "";
            return string.IsNullOrEmpty(executable) ? null : Path.GetDirectoryName(executable);
        }

        /// <summary>
        /// Downloads the file (and the mods it needs, from Thunderstore), opens each in the installation's own folder and
        /// puts its files where the game reads them.
        /// </summary>
        public static async Task InstallAsync(Game game, string installation, ModSource source, ModDetail mod, ModFileItem file, IProgress<double>? progress, CancellationToken ct)
        {
            if (GameTimeTracker.IsRunning(game.ID, installation))
                throw new InvalidOperationException(Loc.T("The mods change once the game is closed."));
            // On the same drive as the game: the files are copied there without crossing disks
            string work = Path.Combine(installation, PcMods.FolderName, "tmp", Guid.NewGuid().ToString("N"));
            try
            {
                var installed = Installed(installation).Where(m => m.Source == source.Id).Select(source.KeyOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var pieces = await source.DownloadAsync(mod, file, Path.Combine(work, "file"), installed, new Progress<double>(p => progress?.Report(p * 0.8)), ct);
                string? program = ProgramFolder(installation);
                // BepInEx goes beside the game's program
                string root = program == null ? "" : Path.GetRelativePath(installation, program).Replace('\\', '/');
                if (root == "." || root.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(root))
                    root = "";
                // BepInEx's mods need its loader: in the game already, or among the pieces
                if (pieces.Any(p => p.BepInEx) && !pieces.Any(p => p.Mod.Key.Contains("BepInExPack", StringComparison.OrdinalIgnoreCase))
                    && !Directory.Exists(Path.Combine(installation, root, "BepInEx")))
                    throw new InvalidDataException(Loc.T("This mod needs BepInEx, which is not in the game's folder: its page says how to install it."));
                var opened = new List<(ModPiece Piece, string Folder, IReadOnlyList<(string From, string To)> Places)>();
                for (int i = 0; i < pieces.Count; i++)
                {
                    ModPiece piece = pieces[i];
                    string folder = Path.Combine(work, "opened", i.ToString());
                    await SwitchModsService.OpenAsync(piece.Archive, folder);
                    IReadOnlyList<(string From, string To)>? places = piece.BepInEx
                        ? PcMods.PlaceBepInEx(folder, piece.Mod.Key, root)
                        : await Task.Run(() => PcMods.Place(installation, folder, program), ct) is { } place ? new[] { place } : null;
                    opened.Add((piece, folder, places ?? throw new InvalidDataException(Loc.T("SanctuaryVault can not tell where this mod goes in the game's folder: its page says how to install it."))));
                }
                progress?.Report(0.9);
                // All opened and placed first: nothing is put when one of them can not be
                foreach (var (piece, folder, places) in opened)
                    await Task.Run(() => PcMods.Install(installation, folder, places, piece.Mod), ct);
                progress?.Report(1);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(work))
                        Directory.Delete(work, true);
                }
                catch (Exception ex) { Log.Ignored(ex); }
            }
            Changed?.Invoke(installation);
        }

        public static void Remove(Game game, string installation, string id)
        {
            if (GameTimeTracker.IsRunning(game.ID, installation))
                throw new InvalidOperationException(Loc.T("The mods change once the game is closed."));
            PcMods.Remove(installation, id);
            Changed?.Invoke(installation);
        }
    }
}
