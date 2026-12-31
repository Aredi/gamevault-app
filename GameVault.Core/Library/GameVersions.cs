namespace GameVault.Core.Library
{
    /// <summary>One file (version) of a game on the server, as GameVault 17 keeps them.</summary>
    public sealed record ServerVersion(int Id, string? Version, string? FilePath, long Size, DateTime? AddedAt);

    /// <summary>The versions of a game a player can go back to: GameVault keeps every file of a game as one of its versions.</summary>
    public static class GameVersions
    {
        /// <summary>The server's default (newest) first, then the others, the last added first.</summary>
        public static List<ServerVersion> Ordered(IReadOnlyList<ServerVersion> all, string? defaultPath) => all
            .OrderBy(v => IsDefault(v, defaultPath) ? 0 : 1).ThenByDescending(v => v.AddedAt ?? DateTime.MinValue).ThenByDescending(v => v.Id).ToList();

        public static bool IsDefault(ServerVersion version, string? defaultPath) =>
            !string.IsNullOrEmpty(defaultPath) && SamePath(version.FilePath, defaultPath);

        /// <summary>The version this installation came from: by its file, else by its version text.</summary>
        public static bool IsInstalled(ServerVersion version, InstalledVersion installed)
        {
            if (!string.IsNullOrEmpty(installed.FilePath) && !string.IsNullOrEmpty(version.FilePath))
                return SamePath(version.FilePath, installed.FilePath);
            return !string.IsNullOrWhiteSpace(installed.Version) && string.Equals(installed.Version.Trim(), version.Version?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>"v1.08", else the file's name: "Hades (W_P)".</summary>
        public static string Label(ServerVersion version) =>
            !string.IsNullOrWhiteSpace(version.Version) ? version.Version.Trim()
            : Path.GetFileNameWithoutExtension(version.FilePath?.Replace('\\', '/').Split('/')[^1] ?? "") is { Length: > 0 } name ? name : $"#{version.Id}";

        private static bool SamePath(string? a, string? b) => a != null && b != null && a.Replace('\\', '/') == b.Replace('\\', '/');
    }
}
