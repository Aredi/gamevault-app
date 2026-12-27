using System.Text;
using System.Text.RegularExpressions;

namespace GameVault.Uploader
{
    /// <summary>
    /// The names the GameVault server understands, for the files put in the games folder by hand: it does not see an
    /// archive without its extension, reads a version only as "(v1.08)", and takes "Title 1.08" for another game than "Title".
    /// </summary>
    public static partial class GameFileNames
    {
        /// <summary>The name <paramref name="name"/> should have; itself when it is fine.</summary>
        /// <param name="archive">Reads the archive extension the content tells (".7z"), null when it is not one; asked only when the name does not say.</param>
        /// <param name="others">The other files of the folder.</param>
        public static string Fix(string name, Func<string?> archive, IEnumerable<string> others)
        {
            string extension = Path.GetExtension(name);
            if (!IsArchive(extension))
            {
                // Still arriving, in pieces, or put aside ("Game.zip.old"): not a game to show
                if (LeftAlone().IsMatch(extension) || IsArchive(Path.GetExtension(Path.GetFileNameWithoutExtension(name))) || archive() is not string found)
                    return name;
                extension = found;
                name += found;
            }

            string stem = VersionInParentheses().Replace(name[..^extension.Length], "(v$1)");
            // "Title 1.08 (W_P)": a new version only when the folder has "Title", else the number may be the title's
            if (!stem.Contains("(v") && BareVersion().Match(stem) is { Success: true } match
                && others.Any(other => string.Equals(Title(other), match.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
                stem = $"{match.Groups[1].Value} (v{match.Groups[2].Value}){match.Groups[3].Value}";
            return stem + extension;
        }

        /// <summary>The archive extension the first bytes of a file tell, null when it is not one.</summary>
        public static string? ArchiveExtension(Stream file)
        {
            // The mark of a disc image is in its 17th sector
            byte[] head = new byte[32774];
            int read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            ReadOnlySpan<byte> bytes = head.AsSpan(0, read);
            if (bytes.StartsWith(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }))
                return ".7z";
            if (bytes.StartsWith("PK\u0003\u0004"u8))
                return ".zip";
            if (bytes.StartsWith("Rar!\u001A\u0007"u8))
                return ".rar";
            return read == head.Length && Encoding.ASCII.GetString(head, 32769, 5) is "CD001" or "BEA01" ? ".iso" : null;
        }

        private static bool IsArchive(string extension) => UploadStore.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

        /// <summary>The title the GameVault server reads: without the extension and what is in parentheses.</summary>
        private static string Title(string name) => Spaces().Replace(Parentheses().Replace(Path.GetFileNameWithoutExtension(name), ""), " ").Trim();

        [GeneratedRegex(@"^\.(partial|part|crdownload|download|filepart|tmp|temp|!qb|jar|apk|001|[rz]\d\d)$", RegexOptions.IgnoreCase)]
        private static partial Regex LeftAlone();
        [GeneratedRegex(@"\(V?(\d+(?:[._]\d+)+)\)")]
        private static partial Regex VersionInParentheses();
        [GeneratedRegex(@"^(.*[^\s_-])[\s_-]+v?(\d+(?:[._]\d+)+)((?:\s*\([^)]*\))*)$", RegexOptions.IgnoreCase)]
        private static partial Regex BareVersion();
        [GeneratedRegex(@"\([^)]*\)")]
        private static partial Regex Parentheses();
        [GeneratedRegex(@"\s+")]
        private static partial Regex Spaces();
    }

    /// <summary>Gives the files put in the games folder the name the GameVault server understands, once their copy is over.</summary>
    public sealed class GameFileWatcher(UploaderOptions options, ILogger<GameFileWatcher> logger) : BackgroundService
    {
        private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
        private Dictionary<string, (long Size, DateTime Written)> seen = new();
        /// <summary>The files whose problem was told: once each, not at every look.</summary>
        private readonly HashSet<string> told = new();

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(Every);
            do
            {
                try { Pass(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { WarnOnce(options.FilesDirectory, "the folder could not be read", ex); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }

        /// <summary>One look at the folder: a file is renamed when it did not change since the look before.</summary>
        public void Pass()
        {
            var files = new DirectoryInfo(options.FilesDirectory).GetFiles().Where(file => !file.Name.StartsWith('.')).ToList();
            var names = files.Select(file => file.Name).ToList();
            var before = seen;
            seen = files.ToDictionary(file => file.Name, file => (file.Length, file.LastWriteTimeUtc));
            told.IntersectWith(names);
            foreach (FileInfo file in files)
            {
                if (!before.TryGetValue(file.Name, out var last) || last != seen[file.Name])
                    continue;
                string name = file.Name;
                try
                {
                    string better = GameFileNames.Fix(name, () => ArchiveExtension(file), names.Where(other => other != name));
                    if (better == name)
                        continue;
                    string target = Path.Combine(options.FilesDirectory, better);
                    if (File.Exists(target))
                    {
                        WarnOnce(name, $"\"{better}\" already exists");
                        continue;
                    }
                    File.Move(file.FullName, target);
                    logger.LogInformation("Renamed {Old} to {New}, for the GameVault server to see it", name, better);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { WarnOnce(name, "it could not be read or renamed", ex); }
            }
        }

        private static string? ArchiveExtension(FileInfo file)
        {
            using FileStream content = file.OpenRead();
            return GameFileNames.ArchiveExtension(content);
        }

        private void WarnOnce(string file, string problem, Exception? ex = null)
        {
            if (told.Add(file))
                logger.LogWarning(ex, "{File} keeps its name: {Problem}", file, problem);
        }
    }
}
