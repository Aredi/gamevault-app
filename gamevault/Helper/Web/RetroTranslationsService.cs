using GameVault.Core;
using GameVault.Core.Retro;
using gamevault.Helper.Integrations;
using gamevault.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    /// <summary>
    /// A retro game's fan translations (the patches of its "translation" folder in RomM): listed on its page, the one
    /// chosen downloaded into its folder here and given to RetroArch as it starts.
    /// </summary>
    internal static class RetroTranslationsService
    {
        private sealed record GameFile(
            [property: JsonPropertyName("id")] int Id, [property: JsonPropertyName("path")] string? Path,
            [property: JsonPropertyName("size")] long Size, [property: JsonPropertyName("category")] string? Category);

        /// <summary>Whether its patches can be played: a game in a folder, played by a RetroArch core that patches in memory.</summary>
        public static bool Patchable(RetroGame game) =>
            game.Multi && RetroTranslations.CanPatch(game.Platform.System) && StandaloneEmulator.Of(game) == null;

        /// <summary>The game's patches, the server's and the ones in its folder here; none without network and installed.</summary>
        public static async Task<IReadOnlyList<RetroTranslations.Patch>> ListAsync(RetroGame game)
        {
            if (!Patchable(game))
                return Array.Empty<RetroTranslations.Patch>();
            string? folder = RetroService.InstalledFolder(game);
            var here = folder == null ? Enumerable.Empty<string>()
                : Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f));
            IEnumerable<RetroUpdates.RemoteFile> remote = Array.Empty<RetroUpdates.RemoteFile>();
            try
            {
                if (await RetroService.TryGetAsync<List<GameFile>>($"/retro/games/{game.Id}/files") is { } files)
                    remote = files.Select(f => new RetroUpdates.RemoteFile(f.Id, f.Path ?? "", f.Size, f.Category));
            }
            catch (Exception ex) { Log.Ignored(ex); }
            return RetroTranslations.Of(remote, here.ToList());
        }

        /// <summary>The patch chosen for the game, its path in the game's folder; null for the original game.</summary>
        public static string? Chosen(RetroGame game) => RetroArchManager.GameTranslations.GetValueOrDefault(game.Id);

        public static void Choose(RetroGame game, string? patch)
        {
            var chosen = RetroArchManager.GameTranslations;
            if (patch == null)
                chosen.Remove(game.Id);
            else
                chosen[game.Id] = patch;
            RetroArchManager.GameTranslations = chosen;
        }

        /// <summary>
        /// The chosen patch's file in the installed game's folder, downloaded when it is not there yet (added in RomM
        /// after the game was installed). Null for the original game; throws when it can not be had.
        /// </summary>
        public static async Task<string?> ReadyAsync(RetroGame game)
        {
            if (Chosen(game) is not string chosen || !Patchable(game) || RetroService.InstalledFolder(game) is not string folder)
                return null;
            if (RetroUpdates.IsUnsafe(chosen) || !RetroTranslations.IsPatch(chosen))
                return null;
            string file = Path.Combine(folder, chosen);
            if (File.Exists(file))
                return file;
            var patch = (await ListAsync(game)).FirstOrDefault(p => p.Path.Equals(chosen, StringComparison.OrdinalIgnoreCase) && p.Id != null)
                ?? throw new FileNotFoundException(Localization.Loc.T("The translation is no longer on the server."), chosen);
            byte[] bytes = await RetroService.GetBytesAsync($"/retro/games/{game.Id}/files/{patch.Id}/content");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file + ".part", bytes);
            File.Move(file + ".part", file, true);
            return file;
        }
    }
}
