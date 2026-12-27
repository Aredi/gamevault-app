using GameVault.Core.Library;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace GameVault.Core.CloudSaves
{
    /// <summary>A folder of a save named by a Steam account ("…/My Games/Game/76561198…").</summary>
    public record SteamIdFolder(string Parent, string Id, string Path, DateTime LastChange);

    /// <summary>A save of another Steam account copied to the player's (<see cref="To"/>), the original left.</summary>
    public record SteamIdCopy(string From, string To);

    /// <summary>
    /// The Steam account a crack plays as. Many games keep their saves in a folder named by it ("Documents/My
    /// Games/Game/76561198…"), and each crack makes up its own: a version with another crack, or another computer, does
    /// not find the save. SanctuaryVault gives every crack it can set up the same account for a player (derived from
    /// the server and the player), and copies the saves of other accounts to it.
    /// </summary>
    public static class SteamIds
    {
        /// <summary>The first Steam id of a personal account (account 0).</summary>
        public const ulong Base = 76561197960265728UL;

        /// <summary>The player's Steam id, the same on all their computers: from the server and their user id.</summary>
        public static ulong ForPlayer(string server, int userId)
        {
            string host = Uri.TryCreate(server.Trim(), UriKind.Absolute, out Uri? uri)
                ? uri.Host.ToLowerInvariant() + (uri.IsDefaultPort ? "" : ":" + uri.Port)
                : server.Trim().TrimEnd('/').ToLowerInvariant();
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"sanctuaryvault-steam:{host}:{userId}"));
            uint account = BitConverter.ToUInt32(hash, 0) & 0x7FFFFFFF;
            return Base + Math.Max(account, 1u);
        }

        public static bool IsSteamId(string name) => name.Length == 17 && name.StartsWith("7656119", StringComparison.Ordinal) && name.All(char.IsAsciiDigit);

        #region The crack's settings
        /// <summary>
        /// The crack of the installed version plays as <paramref name="steamId"/>: steam_emu.ini's AccountId (CODEX,
        /// RUNE...; only where the file has that setting), gbe_fork's account_steamid, the original Goldberg's
        /// force_steamid.txt. Returns the files changed ("/" separators); a crack folder's kept copy follows its changed files.
        /// </summary>
        public static List<string> Force(string installation, ulong steamId)
        {
            var changed = new List<string>();
            List<string> entries = SteamEmulatorSaves.Entries(installation);
            uint account = (uint)(steamId - Base);
            foreach (string ini in entries.Where(e => Path.GetFileName(e).Equals("steam_emu.ini", StringComparison.OrdinalIgnoreCase)))
            {
                // "#AccountId=0" or "AccountId=123": the setting the file itself offers
                if (Edit(Path.Combine(installation, ini), text =>
                {
                    Match line = Regex.Match(text, @"^[ \t]*#?[ \t]*AccountId[ \t]*=[^\r\n]*", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                    return line.Success ? text[..line.Index] + $"AccountId={account}" + text[(line.Index + line.Length)..] : text;
                }))
                    changed.Add(ini);
            }
            foreach (string settings in entries.Where(e => e.EndsWith('/') && Path.GetFileName(e.TrimEnd('/')).Equals("steam_settings", StringComparison.OrdinalIgnoreCase)))
            {
                string folder = Path.Combine(installation, settings.TrimEnd('/'));
                // gbe_fork: its settings files, or its library beside the folder names its saves "GSE Saves"
                string parent = Path.GetDirectoryName(folder)!;
                bool gse = Directory.EnumerateFiles(folder, "configs.*.ini").Any()
                    || new[] { "steam_api64.dll", "steam_api.dll" }.Any(dll => SteamEmulatorSaves.BytesHold(Path.Combine(parent, dll), "GSE Saves"));
                if (gse)
                {
                    string user = Path.Combine(folder, "configs.user.ini");
                    if (!File.Exists(user))
                        File.WriteAllText(user, "");
                    if (Edit(user, text => WithSetting(text, "user::general", "account_steamid", steamId.ToString())))
                        changed.Add(settings + "configs.user.ini");
                }
                else if (Edit(Path.Combine(folder, "force_steamid.txt"), _ => steamId.ToString(), create: true))
                    changed.Add(settings + "force_steamid.txt");
            }
            foreach (string file in changed)
                CrackFolder.Follow(installation, file);
            return changed;
        }

        /// <summary>The crack of the installed version can be told the Steam account to play as.</summary>
        public static bool CanForce(string installation)
        {
            List<string> entries = SteamEmulatorSaves.Entries(installation);
            return entries.Any(e => e.EndsWith('/') && Path.GetFileName(e.TrimEnd('/')).Equals("steam_settings", StringComparison.OrdinalIgnoreCase))
                || entries.Where(e => Path.GetFileName(e).Equals("steam_emu.ini", StringComparison.OrdinalIgnoreCase)).Any(ini =>
                {
                    try { return Regex.IsMatch(File.ReadAllText(Path.Combine(installation, ini)), @"^[ \t]*#?[ \t]*AccountId[ \t]*=", RegexOptions.IgnoreCase | RegexOptions.Multiline); }
                    catch (IOException) { return false; }
                    catch (UnauthorizedAccessException) { return false; }
                });
        }

        /// <summary>An ini setting set in its section (added with the section when missing), commented or not before.</summary>
        internal static string WithSetting(string text, string section, string key, string value)
        {
            string newline = text.Contains("\r\n") ? "\r\n" : "\n";
            Match existing = Regex.Match(text, $@"^[ \t]*#?[ \t]*{Regex.Escape(key)}[ \t]*=[^\r\n]*", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (existing.Success)
                return text[..existing.Index] + $"{key}={value}" + text[(existing.Index + existing.Length)..];
            Match header = Regex.Match(text, $@"^[ \t]*\[{Regex.Escape(section)}\][ \t]*(\r?\n|$)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (header.Success)
                return text[..(header.Index + header.Length)] + (header.Groups[1].Value == "" ? newline : "") + $"{key}={value}{newline}" + text[(header.Index + header.Length)..];
            string before = text.Length == 0 || text.EndsWith('\n') ? text : text + newline;
            return before + $"[{section}]{newline}{key}={value}{newline}";
        }

        /// <summary>Rewrites a small text file in its own encoding (no byte order mark added); false when nothing changed.</summary>
        private static bool Edit(string file, Func<string, string> change, bool create = false)
        {
            try
            {
                if (!File.Exists(file) && !create)
                    return false;
                byte[] bytes = File.Exists(file) ? File.ReadAllBytes(file) : Array.Empty<byte>();
                if (bytes.Length > 1_000_000)
                    return false;
                Encoding encoding = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE ? Encoding.Unicode
                    : bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? new UTF8Encoding(true)
                    : new UTF8Encoding(false);
                string text = encoding.GetString(bytes);
                if (text.Length > 0 && text[0] == '\uFEFF')
                    text = text[1..];
                string updated = change(text);
                if (updated == text && File.Exists(file))
                    return false;
                File.WriteAllText(file, updated, encoding);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
        #endregion

        #region The saves of other accounts
        /// <summary>The folders named by a Steam account among a game's save files (as Ludusavi found them).</summary>
        public static List<SteamIdFolder> FoldersOf(IEnumerable<string> files)
        {
            var folders = new Dictionary<string, (string Parent, string Id)>(StringComparer.Ordinal);
            foreach (string file in files)
            {
                for (string? folder = Path.GetDirectoryName(file); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
                {
                    string name = Path.GetFileName(folder);
                    if (IsSteamId(name) && Path.GetDirectoryName(folder) is string parent && parent != "")
                    {
                        folders.TryAdd(Path.GetFullPath(folder), (Path.GetFullPath(parent), name));
                        break;
                    }
                }
            }
            return folders.Select(f => SteamEmulatorSaves.LastChangeOf(f.Key) is DateTime changed ? new SteamIdFolder(f.Value.Parent, f.Value.Id, f.Key, changed) : null)
                .OfType<SteamIdFolder>().ToList();
        }

        /// <summary>
        /// Before the game starts: where the player's account has no save beside another account's, the newest of those
        /// is to be copied to the player's folder.
        /// </summary>
        public static List<SteamIdCopy> CarryOver(IEnumerable<string> files, ulong steamId)
        {
            string id = steamId.ToString();
            var copies = new List<SteamIdCopy>();
            foreach (var place in FoldersOf(files).GroupBy(f => f.Parent))
            {
                if (place.Any(f => f.Id == id))
                    continue;
                SteamIdFolder newest = place.OrderByDescending(f => f.LastChange).First();
                copies.Add(new SteamIdCopy(newest.Path, Path.Combine(place.Key, id)));
            }
            return copies;
        }

        /// <summary>
        /// When the game closes: a folder of a Steam account it made while playing (a crack whose account is not known),
        /// beside an older save of another account that was there before. Null otherwise.
        /// </summary>
        public static (SteamIdFolder Fresh, SteamIdFolder Older)? StartedOver(IReadOnlySet<string> before, IEnumerable<string> files)
        {
            List<SteamIdFolder> now = FoldersOf(files);
            foreach (SteamIdFolder fresh in now.Where(f => !before.Contains(f.Path)).OrderByDescending(f => f.LastChange))
            {
                SteamIdFolder? older = now.Where(f => f.Parent == fresh.Parent && before.Contains(f.Path) && f.LastChange < fresh.LastChange)
                    .OrderByDescending(f => f.LastChange).FirstOrDefault();
                if (older != null)
                    return (fresh, older);
            }
            return null;
        }
        #endregion
    }
}
