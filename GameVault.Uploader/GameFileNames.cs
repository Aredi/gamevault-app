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
        /// <param name="archive">The archive extension its content tells (".7z"), null when it is not one.</param>
        /// <param name="others">The other files of the folder.</param>
        public static string Fix(string name, string? archive, IEnumerable<string> others)
        {
            string extension = Path.GetExtension(name);
            if (!IsExtension(extension))
            {
                if (archive == null)
                    return name;
                extension = archive;
                name += archive;
            }
            else if (!UploadStore.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                return name;

            string stem = VersionWithoutV().Replace(name[..^extension.Length], "(v$1)");
            // "Title 1.08": a new version only when the folder has "Title", else the number may be the title's
            if (TrailingVersion().Match(stem) is { Success: true } match
                && others.Any(other => string.Equals(Title(other), match.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
                stem = $"{match.Groups[1].Value} (v{match.Groups[2].Value})";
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

        /// <summary>".7z", ".partial", ".001"; not the ".08)" of "Title (1.08)".</summary>
        private static bool IsExtension(string extension) => RealExtension().IsMatch(extension);

        /// <summary>The title the GameVault server reads: without the extension and what is in parentheses.</summary>
        private static string Title(string name) => Spaces().Replace(Parentheses().Replace(Path.GetFileNameWithoutExtension(name), ""), " ").Trim();

        [GeneratedRegex(@"^\.([a-z][a-z0-9]*|7z|\d{3})$", RegexOptions.IgnoreCase)]
        private static partial Regex RealExtension();
        [GeneratedRegex(@"\((\d+(?:[._]\d+)+)\)")]
        private static partial Regex VersionWithoutV();
        [GeneratedRegex(@"^(.*\S)[ _-]+v?(\d+(?:[._]\d+)+)$", RegexOptions.IgnoreCase)]
        private static partial Regex TrailingVersion();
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

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(Every);
            do
            {
                try { Pass(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "The games folder could not be read"); }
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
            foreach (FileInfo file in files)
            {
                if (!before.TryGetValue(file.Name, out var last) || last != seen[file.Name])
                    continue;
                try
                {
                    var others = names.Where(name => name != file.Name).ToList();
                    // Read only when the name needs it
                    string name = GameFileNames.Fix(file.Name, null, others);
                    if (name == file.Name && GameFileNames.Fix(file.Name, ".zip", others) != name)
                    {
                        using FileStream content = file.OpenRead();
                        name = GameFileNames.Fix(file.Name, GameFileNames.ArchiveExtension(content), others);
                    }
                    if (name == file.Name)
                        continue;
                    string target = Path.Combine(options.FilesDirectory, name);
                    if (File.Exists(target))
                        continue;
                    string old = file.Name;
                    File.Move(file.FullName, target);
                    logger.LogInformation("Renamed {Old} to {New}, for the GameVault server to see it", old, name);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "{File} could not be renamed", file.Name); }
            }
        }
    }
}
