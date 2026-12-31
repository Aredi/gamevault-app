using System.Diagnostics;
using System.Text.Json;

namespace GameVault.Core.Downloads
{
    /// <summary>
    /// HatchZip (github.com/xevrion/hatchzip): extracts an archive while it empties it, so a game needs about the
    /// size of its archive on the disk instead of twice. Stopped (cancelled, killed, the PC turned off), it
    /// continues where it was from the progress files it keeps beside the archive; the archive is then partly
    /// emptied and only HatchZip can finish it.
    /// </summary>
    public static class HatchZip
    {
        /// <summary>Left free on the disk while it extracts (--keep-free), also counted before a download.</summary>
        public const long Reserve = 1_000_000_000;

        public const int Success = 0, Failed = 1, NoSpace = 3, Damaged = 4, WrongPassword = 5;

        private static readonly string[] ProgressSuffixes = { ".hatchzip", ".hatchzip-tail", ".hatchzip-folders" };

        // What it extracts in place; an ISO is opened as a disc instead, and HatchZip refuses a few layouts itself
        private static readonly string[] Extensions =
        {
            ".zip", ".7z", ".rar", ".tar", ".tar.gz", ".tgz", ".tar.bz2", ".tbz2", ".tbz", ".tar.xz", ".txz", ".tar.zst", ".tzst",
        };

        /// <summary>An extraction in place began on this archive and is not finished.</summary>
        public static bool IsStarted(string archive) => File.Exists(archive + ".hatchzip");

        /// <summary>Its progress files, once the archive is deleted (a damaged one downloaded again).</summary>
        public static void ForgetProgress(string archive)
        {
            foreach (string path in ProgressSuffixes.Select(suffix => archive + suffix))
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, true);
                else if (File.Exists(path))
                    File.Delete(path);
            }
        }

        public static bool CanExtract(string? fileName) =>
            !string.IsNullOrEmpty(fileName) && Extensions.Any(extension => fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Before a download: the archive, plus the reserve for what an extraction in place adds (its largest file,
        /// known only once the archive is there).
        /// </summary>
        public static bool FitsBeforeDownload(long free, long archiveSize) => free - 1000 > archiveSize + Reserve;

        public sealed record SpacePlan(long NeededBytes, long? InPlaceNeededBytes, long AvailableBytes, long ReservedBytes,
            bool FitsInPlace, bool FitsWithArchiveKept, string? InPlaceRefusal);

        /// <summary>What `check` says of an archive. Plan is null when it could not read it (a password, damage).</summary>
        public sealed record Check(int ExitCode, string? State, SpacePlan? Plan, string? Error)
        {
            public bool Resuming => State == "resuming";
        }

        public sealed record Event(string Name, long? BytesDone, long? TotalBytes, int? ExitCode, string? Kind, string? Message,
            bool? ProgressSaved, long? NeededBytes, long? AvailableBytes);

        public sealed record Result(int ExitCode, string? Kind, string? Message, bool ProgressSaved, bool Cancelled,
            long? NeededBytes, long? AvailableBytes, string Errors)
        {
            public bool Succeeded => ExitCode == Success && !Cancelled;
        }

        public static Check ReadCheck(int exitCode, string json)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement archive = document.RootElement.GetProperty("archives")[0];
                SpacePlan? plan = null;
                if (archive.TryGetProperty("space_plan", out JsonElement space) && space.ValueKind == JsonValueKind.Object)
                    plan = new SpacePlan(Long(space, "needed_bytes") ?? 0, Long(space, "in_place_needed_bytes"),
                        Long(space, "available_bytes") ?? 0, Long(space, "reserved_bytes") ?? 0,
                        Bool(space, "fits_in_place") ?? false, Bool(space, "fits_with_archive_kept") ?? false,
                        Text(space, "in_place_refusal_reason"));
                return new Check(exitCode, Text(archive, "state"), plan, Text(archive, "error"));
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                return new Check(exitCode == Success ? Failed : exitCode, null, null, json.Trim());
            }
        }

        /// <summary>One line of --progress-json, null for anything else.</summary>
        public static Event? ReadEvent(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith('{'))
                return null;
            try
            {
                using JsonDocument document = JsonDocument.Parse(line);
                JsonElement root = document.RootElement;
                if (Text(root, "event") is not string name)
                    return null;
                return new Event(name, Long(root, "bytes_done"), Long(root, "total_bytes"), (int?)Long(root, "exit_code"), Text(root, "kind"),
                    Text(root, "message"), Bool(root, "progress_saved"), Long(root, "needed_bytes"), Long(root, "available_bytes"));
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public static async Task<Check> CheckAsync(string executable, string archive, string output, string? password, CancellationToken cancel = default)
        {
            var arguments = new List<string> { "check", archive, "--json", "-o", output, "--keep-free", Reserve.ToString() };
            if (password != null)
                arguments.Add("--password-stdin");
            using Process process = Start(executable, arguments, password);
            Task<string> errors = process.StandardError.ReadToEndAsync(cancel);
            string json = await process.StandardOutput.ReadToEndAsync(cancel);
            await process.WaitForExitAsync(cancel);
            await errors;
            return ReadCheck(process.ExitCode, json);
        }

        /// <summary>
        /// Extracts in place, or continues an extraction that was stopped (same archive, folder and options).
        /// Cancelled: the process is stopped, which is safe, and what is done stays done.
        /// </summary>
        public static async Task<Result> ExtractAsync(string executable, string archive, string output, string? password,
            Action<long, long>? progress = null, Action<Process>? started = null, Action<Process>? ended = null, CancellationToken cancel = default)
        {
            Result result = await RunExtractAsync(executable, archive, output, password, progress, started, ended, cancel);
            // A process stopped a moment ago may still hold the archive (Windows closes its files after it exits)
            for (int retry = 0; retry < 2 && !result.Cancelled && result.ExitCode == Failed && result.ProgressSaved
                && (result.Message ?? "").Contains("in use", StringComparison.OrdinalIgnoreCase); retry++)
            {
                await Task.Delay(3000, CancellationToken.None);
                result = await RunExtractAsync(executable, archive, output, password, progress, started, ended, cancel);
            }
            return result;
        }

        private static async Task<Result> RunExtractAsync(string executable, string archive, string output, string? password,
            Action<long, long>? progress, Action<Process>? started, Action<Process>? ended, CancellationToken cancel)
        {
            var arguments = new List<string> { "extract", archive, "-o", output, "--yes", "--progress-json", "--replace", "--keep-free", Reserve.ToString() };
            if (password != null)
                arguments.Add("--password-stdin");
            using Process process = Start(executable, arguments, password);
            started?.Invoke(process);
            bool cancelled = false;
            using CancellationTokenRegistration stop = cancel.Register(() =>
            {
                cancelled = true;
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }// already gone
            });
            Task<string> errors = process.StandardError.ReadToEndAsync();
            Event? last = null, error = null, planned = null;
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync()) != null)
            {
                if (ReadEvent(line) is not Event read)
                    continue;
                last = read;
                if (read.Name == "error")
                    error = read;
                else if (read.Name == "planned")
                    planned = read;
                else if (read.Name == "extracting" && read.TotalBytes is long total && total > 0)
                    progress?.Invoke(read.BytesDone ?? 0, total);
            }
            await process.WaitForExitAsync(CancellationToken.None);
            ended?.Invoke(process);
            string stderr = await errors;
            int exitCode = last?.Name == "exit" && last.ExitCode is int code ? code : process.ExitCode;
            // Killed before it could say: its progress files tell
            bool saved = error?.ProgressSaved ?? (exitCode != Success && IsStarted(archive));
            // Finished before it was stopped: done
            return new Result(exitCode, error?.Kind ?? last?.Kind, error?.Message, saved, cancelled && exitCode != Success,
                error?.NeededBytes ?? planned?.NeededBytes, error?.AvailableBytes ?? planned?.AvailableBytes, stderr);
        }

        private static Process Start(string executable, List<string> arguments, string? password)
        {
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
            };
            foreach (string argument in arguments)
                info.ArgumentList.Add(argument);
            var process = Process.Start(info) ?? throw new InvalidOperationException($"{executable} did not start");
            // It reads the password from the first line; a closed input, also without one, never leaves it waiting
            try
            {
                if (password != null)
                    process.StandardInput.WriteLine(password);
                process.StandardInput.Close();
            }
            catch (IOException) { }// it stopped already: its exit code says why
            return process;
        }

        private static long? Long(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;

        private static bool? Bool(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

        private static string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
