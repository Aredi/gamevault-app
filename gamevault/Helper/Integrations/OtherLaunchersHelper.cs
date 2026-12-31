using Avalonia.Media.Imaging;
using GameVault.Core;
using GameVault.Core.Couch;
using gamevault.Helper.Platform;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    /// <summary>The games of Steam, Epic and GOG installed on this PC, for the living-room mode: found in their launchers' files, started by them.</summary>
    internal static class OtherLaunchersHelper
    {
        /// <summary>Finds them (the tests give theirs).</summary>
        internal static Func<List<OtherGame>> Find { get; set; } = FindOnThisPc;

        /// <summary>Starts one (the tests look at what would be started instead).</summary>
        internal static Action<OtherGame> Start { get; set; } = game =>
        {
            if (game.Store == OtherLaunchers.Gog)
                CouchSystem.Open(new CouchApp(game.Name, game.Launch, game.Arguments));
            else
                PlatformInfo.OpenLauncherLink(game.Launch);
        };

        private static readonly ConcurrentDictionary<string, Bitmap?> covers = new();

        private static List<OtherGame> FindOnThisPc()
        {
            var games = new List<OtherGame>();
            void Add(string what, Func<IEnumerable<OtherGame>> found)
            {
                try { games.AddRange(found()); }
                catch (Exception ex) { Log.Error(ex, $"The games of {what} could not be read"); }
            }
            foreach (string steam in SteamRoots())
                Add("Steam", () => OtherLaunchers.SteamGames(steam));
            if (OperatingSystem.IsWindows())
            {
                Add("Epic", () => OtherLaunchers.EpicGames(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests")));
                Add("GOG", GogGames);
            }
            return OtherLaunchers.Sorted(games);
        }

        /// <summary>Steam's folder: Windows' registry says where; on Linux its usual places (and the Flatpak's), each once.</summary>
        private static IEnumerable<string> SteamRoots()
        {
            var roots = new List<string>();
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", false);
                if (key?.GetValue("SteamPath") is string path)
                    roots.Add(path.Replace('/', '\\'));
                roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
            }
            else
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                roots.Add(Path.Combine(home, ".steam", "steam"));
                roots.Add(Path.Combine(home, ".local", "share", "Steam"));
                roots.Add(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"));
            }
            var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (string root in roots.Where(Directory.Exists))
            {
                string real = root;
                try { real = new DirectoryInfo(root).ResolveLinkTarget(true)?.FullName ?? root; }
                catch (IOException) { }
                if (seen.Add(Path.TrimEndingDirectorySeparator(real)))
                    yield return real;
            }
        }

        [SupportedOSPlatform("windows")]
        private static IEnumerable<OtherGame> GogGames()
        {
            var games = new List<OtherGame>();
            using var list = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games", false);
            if (list == null)
                return games;
            foreach (string id in list.GetSubKeyNames())
            {
                using var game = list.OpenSubKey(id, false);
                if (game == null)
                    continue;
                var values = game.GetValueNames().Where(n => game.GetValue(n) is string).ToDictionary(n => n, n => (string)game.GetValue(n)!, StringComparer.OrdinalIgnoreCase);
                if (OtherLaunchers.GogGame(id, values) is OtherGame found)
                    games.Add(found);
            }
            return games;
        }

        /// <summary>A game's cover: the one its launcher keeps, else Steam's (downloaded once); none for the others.</summary>
        internal static async Task<Bitmap?> CoverAsync(OtherGame game)
        {
            if (covers.TryGetValue(game.Key, out Bitmap? known))
                return known;
            Bitmap? cover = null;
            try
            {
                if (game.CoverFile is string file && File.Exists(file))
                    cover = await Task.Run(() =>
                    {
                        using FileStream stream = File.OpenRead(file);
                        return Bitmap.DecodeToWidth(stream, 400);
                    });
                else if (game.CoverUrl is string url && PlatformInfo.IsWebAddress(url))
                {
                    using var response = await HttpClients.Shared.GetAsync(url);
                    if (response.IsSuccessStatusCode)
                    {
                        byte[] data = await response.Content.ReadAsByteArrayAsync();
                        cover = await Task.Run(() => Bitmap.DecodeToWidth(new MemoryStream(data), 400));
                    }
                }
            }
            catch (Exception ex) { Log.Ignored(ex); }
            covers[game.Key] = cover;
            return cover;
        }

        internal static string StoreName(string store) => store switch
        {
            OtherLaunchers.Steam => "Steam",
            OtherLaunchers.Epic => "Epic Games",
            _ => "GOG",
        };
    }
}
