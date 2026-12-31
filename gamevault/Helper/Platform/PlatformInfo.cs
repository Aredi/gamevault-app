using gamevault.Localization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace gamevault.Helper.Platform
{
    internal static class PlatformInfo
    {
        public static bool IsWindows => OperatingSystem.IsWindows();
        public static bool IsLinux => OperatingSystem.IsLinux();
        /// <summary>The Mac's version: the retro games only (its PC games are Windows', the LAN rooms are theirs).</summary>
        public static bool IsMac => OperatingSystem.IsMacOS();
        /// <summary>The shortcuts' key: ⌘ on a Mac, Ctrl elsewhere.</summary>
        public static Avalonia.Input.KeyModifiers CommandKey => IsMac ? Avalonia.Input.KeyModifiers.Meta : Avalonia.Input.KeyModifiers.Control;
        /// <summary>The quick search's shortcut, as the sidebar and the search show it.</summary>
        public static string QuickSearchKeys => IsMac ? "⌘K" : "Ctrl K";

        /// <summary>
        /// Started from Steam's Gaming Mode (the Steam Deck, and the distributions with the same session): a gamepad, one
        /// window on the whole screen, no taskbar nor tray. Its session's name, as umu reads it, or what Steam tells its games.
        /// </summary>
        public static bool IsGamingMode => IsLinux
            && (string.Equals(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"), "gamescope", StringComparison.OrdinalIgnoreCase)
                || Environment.GetEnvironmentVariable("SteamGamepadUI") == "1");

        private static readonly Lazy<bool> hasWebView = new(() => !IsLinux
            || (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) && Loads("libgtk-3.so.0")
                && (Loads("libwebkit2gtk-4.1.so.0") || Loads("libwebkit2gtk-4.0.so.37"))));

        /// <summary>A web page can be shown. Without WebKitGTK (a Linux where it is not installed, SteamOS's system being read-only),
        /// a web view put in a window throws where nothing can catch it, and the client would stop.</summary>
        public static bool HasWebView => hasWebView.Value;

        private static bool Loads(string library) => System.Runtime.InteropServices.NativeLibrary.TryLoad(library, out _);

        public static string AppDirectory => AppContext.BaseDirectory;

        /// <summary>
        /// The path other programs should start to reach this app. Inside an AppImage this is the
        /// AppImage file itself, not the binary in the temporary mount.
        /// </summary>
        public static string ExecutablePath
        {
            get
            {
                string? appImage = Environment.GetEnvironmentVariable("APPIMAGE");
                if (!string.IsNullOrEmpty(appImage) && File.Exists(appImage))
                    return appImage;
                string appHost = Path.Combine(AppDirectory, IsWindows ? "gamevault.exe" : "gamevault");
                string? process = Environment.ProcessPath;
                // Started as "dotnet gamevault.dll": other programs must start the app host, not bare dotnet
                if (process == null || Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                    return appHost;
                return process;
            }
        }

        /// <summary>
        /// ~/.local/share/GameVault on Linux, %LOCALAPPDATA%\GameVault on Windows.
        /// </summary>
        public static string LocalDataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameVault");

        /// <summary>
        /// Finds an executable in PATH (and a few user directories that are often missing from PATH).
        /// </summary>
        public static string? FindInPath(params string[] names)
        {
            var directories = (Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .ToList();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            directories.Add(Path.Combine(home, ".local", "bin"));
            directories.Add(Path.Combine(home, "bin"));

            foreach (string name in names)
            {
                foreach (string dir in directories)
                {
                    string candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate))
                        return candidate;
                    if (IsWindows && File.Exists(candidate + ".exe"))
                        return candidate + ".exe";
                }
            }
            return null;
        }

        /// <summary>
        /// The drive / mount point that contains <paramref name="path"/> (the most specific mount on Linux,
        /// where every path starts with "/").
        /// </summary>
        public static DriveInfo? GetDriveForPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;
            string fullPath = Path.GetFullPath(path);
            var comparison = IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return DriveInfo.GetDrives()
                .Where(d =>
                {
                    try
                    {
                        // "/mnt/pool" must not match "/mnt/pool2/games" ("/" and "C:\" keep their separator)
                        string root = d.RootDirectory.FullName;
                        if (!root.EndsWith(Path.DirectorySeparatorChar))
                            root += Path.DirectorySeparatorChar;
                        return d.IsReady && (fullPath + Path.DirectorySeparatorChar).StartsWith(root, comparison);
                    }
                    catch { return false; }
                })
                .OrderByDescending(d => d.RootDirectory.FullName.Length)
                .FirstOrDefault();
        }

        /// <summary>An address of a web page: links from the server (a game's website, a description) can be anything.</summary>
        public static bool IsWebAddress(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        /// <summary>
        /// Opens a web page in the browser. Only http(s): the shell would also start a program or a file
        /// ("C:\...\x.exe", "file://", a network share) given as a link.
        /// </summary>
        public static void OpenUrl(string url)
        {
            if (!IsWebAddress(url))
            {
                GameVault.Core.Log.Info($"Not opened, not a web address: {url}");
                return;
            }
            Open(url);
        }

        /// <summary>Opens a downloaded document (a game's manual) with the PC's viewer.</summary>
        public static void OpenFile(string path)
        {
            if (File.Exists(path))
                Open(path);
        }

        /// <summary>
        /// Opens a folder in the file manager.
        /// </summary>
        public static void OpenFolder(string path)
        {
            if (!Directory.Exists(path))
                return;
            if (IsWindows)
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = false }); }
                catch (Exception ex) { GameVault.Core.Log.Error(ex, $"Could not open {path}"); }
                return;
            }
            Open(path);
        }

        /// <summary>A launcher's own link: Steam's or Epic's, nothing else (the shell would start anything given).</summary>
        public static bool IsLauncherLink(string? link) =>
            Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) && (uri.Scheme == "steam" || uri.Scheme == "com.epicgames.launcher");

        /// <summary>Starts a game of another launcher by its link ("steam://rungameid/…").</summary>
        public static void OpenLauncherLink(string link)
        {
            if (!IsLauncherLink(link))
            {
                GameVault.Core.Log.Info($"Not opened, not a launcher's link: {link}");
                return;
            }
            Open(link);
        }

        private static void Open(string target)
        {
            try
            {
                if (IsLinux)
                {
                    Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { target }, UseShellExecute = false });
                }
                else
                {
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                }
            }
            catch (Exception ex) { GameVault.Core.Log.Error(ex, $"Could not open {target}"); }
        }

        public static void MakeExecutable(string file)
        {
            if (IsWindows)
                return;
            try
            {
                var mode = File.GetUnixFileMode(file);
                File.SetUnixFileMode(file, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            }
            catch (Exception ex) { GameVault.Core.Log.Ignored(ex); }
        }
    }

    internal static class ToolLocator
    {
        /// <summary>
        /// 7-Zip: bundled 7z.exe on Windows, the system 7-Zip (7zz from the "7zip" package or 7z from p7zip) on Linux.
        /// </summary>
        public static string? SevenZip()
        {
            string bundled = Path.Combine(PlatformInfo.AppDirectory, "Lib", "7z", PlatformInfo.IsWindows ? "7z.exe" : "7zz");
            if (File.Exists(bundled))
            {
                PlatformInfo.MakeExecutable(bundled);
                return bundled;
            }
            return PlatformInfo.IsWindows ? null : PlatformInfo.FindInPath("7zz", "7z", "7za");
        }

        /// <summary>HatchZip (extraction that empties the archive as it goes): bundled, else installed on the system. Tests put their own.</summary>
        internal static Func<string?> HatchZip = () =>
        {
            string bundled = Path.Combine(PlatformInfo.AppDirectory, "Lib", "hatchzip", PlatformInfo.IsWindows ? "hatchzip.exe" : "hatchzip");
            if (File.Exists(bundled))
            {
                PlatformInfo.MakeExecutable(bundled);
                return bundled;
            }
            return PlatformInfo.FindInPath("hatchzip");
        };

        /// <summary>
        /// Ludusavi (cloud saves): bundled binary, then PATH, then the Flatpak.
        /// Returns the program and the arguments that must precede Ludusavi's own arguments.
        /// </summary>
        public static (string FileName, string[] PrefixArguments)? Ludusavi()
        {
            string bundled = Path.Combine(PlatformInfo.AppDirectory, "Lib", "savegame", PlatformInfo.IsWindows ? "ludusavi.exe" : "ludusavi");
            if (File.Exists(bundled))
            {
                PlatformInfo.MakeExecutable(bundled);
                return (bundled, Array.Empty<string>());
            }
            if (PlatformInfo.IsWindows)
                return null;

            string? inPath = PlatformInfo.FindInPath("ludusavi");
            if (inPath != null)
                return (inPath, Array.Empty<string>());

            string? flatpak = PlatformInfo.FindInPath("flatpak");
            // Asked once it is there (each save sync calls this several times); not kept while missing, so installing it works at once
            if (flatpak != null && (ludusaviFlatpak || (ludusaviFlatpak = FlatpakInstalled(flatpak, "com.github.mtkennerly.ludusavi"))))
                return (flatpak, new[] { "run", "com.github.mtkennerly.ludusavi" });
            return null;
        }
        private static bool ludusaviFlatpak;

        private static bool FlatpakInstalled(string flatpak, string appId)
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(flatpak, $"info {appId}") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
                if (!process!.WaitForExit(5000))
                    return false;
                return process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        public static string MissingToolMessage(string tool) => PlatformInfo.IsLinux
            ? tool switch
            {
                "7z" => Loc.T("7-Zip was not found. Install it with your package manager (e.g. 'sudo apt install 7zip')."),
                "ludusavi" => Loc.T("Ludusavi was not found. Install it (e.g. 'flatpak install flathub com.github.mtkennerly.ludusavi') to use cloud saves."),
                _ => Loc.F("{0} was not found.", tool),
            }
            : Loc.F("{0} is missing from the SanctuaryVault installation directory.", tool);
    }
}
