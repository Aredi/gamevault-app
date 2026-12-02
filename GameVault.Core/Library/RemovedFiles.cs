using System.Text;

namespace GameVault.Core.Library
{
    /// <summary>
    /// Files of a game that an antivirus took away (Microsoft Defender puts them in quarantine): the archive or the
    /// installation's file list says they belong there, the disk no longer has them.
    /// </summary>
    public static class RemovedFiles
    {
        /// <summary>The paths of <paramref name="expected"/> (relative, "/" separators) that are not in <paramref name="directory"/>.</summary>
        /// <remarks>Names Windows cannot have (: * ? " &lt; &gt; |, a part ending in "." or " ") are not looked for: 7-Zip renames them there.</remarks>
        public static List<string> Missing(string directory, IEnumerable<string> expected) =>
            expected.Where(path => WindowsCanName(path) && !File.Exists(Path.Combine(directory, path))).ToList();

        private static bool WindowsCanName(string path) =>
            path.IndexOfAny(new[] { ':', '*', '?', '"', '<', '>', '|' }) < 0 && !path.Split('/', '\\').Any(part => part.EndsWith('.') || part.EndsWith(' '));

        /// <summary>The files of the installed version that are gone; empty for installations without a file list.</summary>
        public static List<string> OfInstallation(string installationDirectory) =>
            InstallManifest.Read(installationDirectory) is { } files ? Missing(Path.Combine(installationDirectory, "Files"), files) : new();

        /// <summary>
        /// The files of a 7-Zip technical listing ("7z l -slt"), relative with "/" separators; folders are left out.
        /// The archive itself comes first, before the "----------" line: it is not one of its files.
        /// </summary>
        public static List<string> InListing(string listing)
        {
            var files = new List<string>();
            int start = listing.IndexOf("\n----------", StringComparison.Ordinal);
            if (start < 0)
                return files;
            string? path = null;
            bool folder = false;
            foreach (string raw in listing[start..].Split('\n').Append(""))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0)
                {
                    if (path != null && !folder)
                        files.Add(path.Replace('\\', '/'));
                    path = null;
                    folder = false;
                }
                else if (line.StartsWith("Path = ", StringComparison.Ordinal))
                    path = line["Path = ".Length..];
                else if (line == "Folder = +" || (line.StartsWith("Attributes = ", StringComparison.Ordinal) && line["Attributes = ".Length..].StartsWith('D')))
                    folder = true;
            }
            return files;
        }

        /// <summary>The most files asked back from Defender's quarantine at once; the others are fetched again.</summary>
        public const int MostAskedBack = 50;

        /// <summary>
        /// The PowerShell script, run once with the administrator's rights, that lets Microsoft Defender leave these
        /// folders alone, then takes these files out of its quarantine, back where they were.
        /// </summary>

        public static string DefenderScript(IEnumerable<string> allowedFolders, IEnumerable<string> restoredFiles)
        {
            // PowerShell also ends a single-quoted string at the typographic quotes U+2018-U+201B ("Baldur’s Gate 3")
            static string Quoted(string text) => "'" + System.Text.RegularExpressions.Regex.Replace(text, "['\u2018-\u201B]", "$0$0") + "'";
            // A folder Defender does not allow ends the script with an error (exit code 1)
            var script = new StringBuilder("$ErrorActionPreference = 'Stop'\n");
            foreach (string folder in allowedFolders)
                script.Append("Add-MpPreference -ExclusionPath ").Append(Quoted(folder)).Append('\n');
            // One run of Defender's tool per file: a whole folder removed would take many minutes, its files are fetched instead
            List<string> files = restoredFiles.Take(MostAskedBack).ToList();
            if (files.Count > 0)
            {
                // A file Defender cannot give back does not stop the others
                script.Append("$ErrorActionPreference = 'Continue'\n");
                // The newest platform's tool, else the one installed with Windows
                script.Append("$tool = Get-ChildItem \"$env:ProgramData\\Microsoft\\Windows Defender\\Platform\\*\\MpCmdRun.exe\" -ErrorAction SilentlyContinue | Sort-Object { $_.Directory.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName\n");
                script.Append("if (-not $tool) { $tool = \"$env:ProgramFiles\\Windows Defender\\MpCmdRun.exe\" }\n");
                foreach (string file in files)
                    script.Append("& $tool -Restore -FilePath ").Append(Quoted(file)).Append(" | Out-Null\n");
            }
            // Else a file not in the quarantine (its last restore) would be the script's exit code: a failure
            script.Append("exit 0\n");
            return script.ToString();
        }
    }
}
