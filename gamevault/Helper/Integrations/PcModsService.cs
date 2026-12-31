using GameVault.Core;
using GameVault.Core.Library;
using gamevault.Localization;
using gamevault.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace gamevault.Helper.Integrations
{
    /// <summary>The mods of a PC game installed here: found on GameBanana, put in its folder, taken away again.</summary>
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

        /// <summary>Downloads the file, opens it in the installation's own folder and puts its files where the game reads them.</summary>
        public static async Task InstallAsync(Game game, string installation, GameBananaModPage mod, GameBananaFile file, IProgress<double>? progress, CancellationToken ct)
        {
            if (GameTimeTracker.IsRunning(game.ID, installation))
                throw new InvalidOperationException(Loc.T("The mods change once the game is closed."));
            // On the same drive as the game: the files are copied there without crossing disks
            string work = Path.Combine(installation, PcMods.FolderName, "tmp", Guid.NewGuid().ToString("N"));
            try
            {
                string archive = await GameBanana.DownloadAsync(file, Path.Combine(work, "file"), new Progress<double>(p => progress?.Report(p * 0.8)), ct);
                string opened = Path.Combine(work, "opened");
                await SwitchModsService.OpenAsync(archive, opened);
                progress?.Report(0.9);
                string? program = ProgramFolder(installation);
                var place = await Task.Run(() => PcMods.Place(installation, opened, program), ct)
                    ?? throw new InvalidDataException(Loc.T("SanctuaryVault can not tell where this mod goes in the game's folder: its page says how to install it."));
                await Task.Run(() => PcMods.Install(installation, opened, place, mod.Id, file.Id, mod.Name), ct);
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

        public static void Remove(Game game, string installation, int modId)
        {
            if (GameTimeTracker.IsRunning(game.ID, installation))
                throw new InvalidOperationException(Loc.T("The mods change once the game is closed."));
            PcMods.Remove(installation, modId);
            Changed?.Invoke(installation);
        }
    }
}
