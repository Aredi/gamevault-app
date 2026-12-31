using GameVault.Core;
using gamevault.Models;
using gamevault.ViewModels;
using System;
using System.IO;
using System.Text.Json;

namespace gamevault.UserControls
{
    public partial class GameDownloadUserControl
    {
        /// <summary>The chosen version of a download (a player going back to an older one), beside its files.</summary>
        private const string VersionFile = "gamevault-version";

        private sealed record ChosenVersion(int Id, string? Version, string? Path, string? Size);

        /// <summary>The server's default version, or the one chosen (GameVault 17's route for one version).</summary>
        internal static string DownloadUrl(Game game) => game.DownloadVersionId is int version
            ? $"{SettingsViewModel.Instance.ServerUrl}/api/game/{game.ID}/versions/{version}"
            : $"{SettingsViewModel.Instance.ServerUrl}/api/games/{game.ID}/download";

        /// <summary>
        /// A download started for a chosen version remembers it; one shown again (a restart, the list reloaded from
        /// the server, which sends the default version) takes it back: a paused older archive is never continued with
        /// the newest one's bytes, and the installation records the version it really has.
        /// </summary>
        private static Game WithChosenVersion(string downloadPath, Game game, bool starting)
        {
            string file = Path.Combine(downloadPath, VersionFile);
            try
            {
                if (starting)
                {
                    if (game.DownloadVersionId is int id)
                    {
                        Directory.CreateDirectory(downloadPath);
                        File.WriteAllText(file, JsonSerializer.Serialize(new ChosenVersion(id, game.Version, game.Path, game.Size)));
                    }
                    else if (File.Exists(file))
                        File.Delete(file);
                    return game;
                }
                if (game.DownloadVersionId != null || !File.Exists(file) || JsonSerializer.Deserialize<ChosenVersion>(File.ReadAllText(file)) is not ChosenVersion chosen)
                    return game;
                return ForVersion(game, chosen.Id, chosen.Version, chosen.Path, chosen.Size);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Log.Ignored(ex);
                return game;
            }
        }

        /// <summary>A copy of the game as that version of it: its file, version and size; null <paramref name="versionId"/>: the default.</summary>
        internal static Game ForVersion(Game game, int? versionId, string? version, string? path, string? size)
        {
            Game copy = JsonSerializer.Deserialize<Game>(JsonSerializer.Serialize(game))!;
            copy.DownloadVersionId = versionId;
            copy.Version = version!;
            copy.Path = path!;
            if (!string.IsNullOrEmpty(size))
                copy.Size = size;
            return copy;
        }
    }
}
