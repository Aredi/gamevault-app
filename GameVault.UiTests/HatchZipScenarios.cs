using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using gamevault.Helper;
using gamevault.Helper.Platform;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.ViewModels;
using GameVault.Core;

namespace GameVault.UiTests
{
    /// <summary>
    /// Archives emptied as they are extracted (HatchZip), when two copies of the game do not fit on the disk or when
    /// the settings ask for it; stopped halfway, the extraction continues where it was.
    /// </summary>
    public class HatchZipScenarios
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

        /// <summary>
        /// A stand-in for HatchZip: check answers from control files in the test home, extract hands the archive to
        /// 7-Zip then deletes it, as HatchZip leaves things. Every call is written to ~/hatchzip-calls.
        /// </summary>
        private sealed class FakeHatchZip : IDisposable
        {
            private readonly Func<string?> previous = ToolLocator.HatchZip;
            public static string Home => IsolatedHome.Root;
            public static string Calls => Path.Combine(Home, "hatchzip-calls");
            public static string Flag(string name) => Path.Combine(Home, "hatchzip-" + name);

            public FakeHatchZip()
            {
                string folder = Path.Combine(Home, "fake-hatchzip");
                Directory.CreateDirectory(folder);
                string script = Path.Combine(folder, "hatchzip");
                File.WriteAllText(script, """
                    #!/bin/sh
                    # hatchzip check|extract ARCHIVE [-o OUT] [--password-stdin] ...
                    cmd="$1"; archive="$2"; shift 2
                    out=""; pw=0
                    while [ $# -gt 0 ]; do
                      case "$1" in
                        -o) out="$2"; shift ;;
                        --password-stdin) pw=1 ;;
                      esac
                      shift
                    done
                    password=""
                    [ $pw = 1 ] && IFS= read -r password
                    echo "$cmd $(basename "$archive") password=$password" >> "$HOME/hatchzip-calls"
                    name=$(basename "$archive")
                    state=fresh; [ -e "$archive.hatchzip" ] && state=resuming
                    if [ -f "$HOME/hatchzip-password" ] && [ "$password" != "$(cat "$HOME/hatchzip-password")" ]; then
                      if [ "$cmd" = check ]; then
                        printf '{"version":1,"archives":[{"archive_path":"%s","state":"%s","format":"zip","space_plan":null,"error":"this archive is password protected"}]}\n' "$name" "$state"
                      else
                        printf '{"schema":1,"event":"error","exit_code":5,"kind":"password","message":"incorrect password","progress_saved":false}\n{"schema":1,"event":"exit","exit_code":5,"kind":"password"}\n'
                      fi
                      exit 5
                    fi
                    size=$(wc -c < "$archive")
                    if [ "$cmd" = check ]; then
                      fits=true; refusal=null; code=0; both=true
                      if [ -e "$HOME/hatchzip-no-room" ]; then fits=false; code=3; both=false; fi
                      if [ -e "$HOME/hatchzip-tight" ]; then both=false; fi
                      if [ -e "$HOME/hatchzip-refuses" ]; then fits=false; refusal='"solid RAR archives cannot be extracted in place"'; fi
                      printf '{"version":1,"archives":[{"archive_path":"%s","state":"%s","format":"zip","space_plan":{"needed_bytes":%s,"in_place_needed_bytes":%s,"archive_kept_needed_bytes":%s,"available_bytes":500000,"reserved_bytes":1000000000,"fits_in_place":%s,"fits_with_archive_kept":%s,"in_place_refusal_reason":%s},"error":null}]}\n' "$name" "$state" "$size" "$size" "$size" "$fits" "$both" "$refusal"
                      exit $code
                    fi
                    printf '{"schema":1,"event":"planned","state":"%s","total_bytes":1000000,"needed_bytes":%s,"available_bytes":500000,"fits":true}\n' "$state" "$size"
                    printf '{"schema":1,"event":"extracting","bytes_done":0,"total_bytes":1000000}\n'
                    if [ "$state" = fresh ] && [ -e "$HOME/hatchzip-slow" ]; then
                      touch "$archive.hatchzip" "$archive.hatchzip-tail"
                      sleep 60
                    fi
                    printf '{"schema":1,"event":"extracting","bytes_done":500000,"total_bytes":1000000}\n'
                    mkdir -p "$out"
                    for z in 7zz 7z 7za; do command -v $z > /dev/null && break; done
                    if [ -n "$password" ]; then $z x -y -p"$password" -o"$out" "$archive" > /dev/null || exit 1
                    else $z x -y -o"$out" "$archive" > /dev/null || exit 1; fi
                    rm -f "$archive" "$archive.hatchzip" "$archive.hatchzip-tail"
                    printf '{"schema":1,"event":"done","output":"%s","archive_kept":false,"damaged_entries":0}\n{"schema":1,"event":"exit","exit_code":0,"kind":"success"}\n' "$out"
                    """.Replace("\r\n", "\n"));
                File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                foreach (string flag in new[] { Calls, Flag("password"), Flag("no-room"), Flag("refuses"), Flag("slow"), Flag("tight") })
                    File.Delete(flag);
                ToolLocator.HatchZip = () => script;
            }

            public static string[] Called() => File.Exists(Calls) ? File.ReadAllLines(Calls) : Array.Empty<string>();

            public void Dispose()
            {
                ToolLocator.HatchZip = previous;
                foreach (string flag in new[] { Flag("password"), Flag("no-room"), Flag("refuses"), Flag("slow"), Flag("tight") })
                    File.Delete(flag);
            }
        }

        private static byte[] ZipOfAMegabyte()
        {
            using var stream = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, true))
            using (Stream entry = zip.CreateEntry("Game/data.bin").Open())
                entry.Write(new byte[1_000_000]);
            return stream.ToArray();
        }

        /// <summary>A .7z locked by a password that also hides its list of files: 7-Zip can not tell its size.</summary>
        private static byte[] LockedSevenZip(string password)
        {
            string folder = Directory.CreateTempSubdirectory("gv-locked-").FullName;
            try
            {
                Directory.CreateDirectory(Path.Combine(folder, "Game"));
                File.WriteAllBytes(Path.Combine(folder, "Game", "data.bin"), new byte[1_000_000]);
                var start = new System.Diagnostics.ProcessStartInfo(ToolLocator.SevenZip()!) { WorkingDirectory = folder, RedirectStandardOutput = true };
                foreach (string argument in new[] { "a", "-bd", $"-p{password}", "-mhe=on", "locked.7z", "Game" })
                    start.ArgumentList.Add(argument);
                using (var sevenZip = System.Diagnostics.Process.Start(start)!)
                {
                    sevenZip.StandardOutput.ReadToEnd();
                    sevenZip.WaitForExit();
                }
                return File.ReadAllBytes(Path.Combine(folder, "locked.7z"));
            }
            finally { Directory.Delete(folder, true); }
        }

        private static GameDownloadUserControl Download(int gameId) =>
            DownloadsViewModel.Instance.DownloadedGames.First(d => d.GetGameId() == gameId);

        private static void Invoke(GameDownloadUserControl control, string handler) =>
            typeof(GameDownloadUserControl).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, new object?[] { null, null });

        [AvaloniaFact]
        public async Task AGameTooBigForTwoCopies_IsExtractedByEmptyingItsArchive()
        {
            if (!OperatingSystem.IsLinux())
                return;// the stand-in is a shell script
            var session = await TestSession.GetAsync();
            using var hatchZip = new FakeHatchZip();
            Game game = session.Server.AddGame(9301, "Roomy Game", GameType.WINDOWS_SETUP, ZipOfAMegabyte(), "Roomy Game (W_S).zip");
            string archive = Path.Combine(session.DownloadFolder(game), "Roomy Game (W_S).zip");
            var freeSpace = GameDownloadUserControl.FreeSpace;
            try
            {
                // Room for the small archive twice, not for the megabyte in it
                GameDownloadUserControl.FreeSpace = _ => 100_000;
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
                var model = (GameDownloadViewModel)Download(game.ID).DataContext!;
                await TestSession.WaitUntil(() => model.State == "Extracted", Timeout, "the extraction in place");
                Assert.False(File.Exists(archive));
                Assert.Equal(1_000_000, new FileInfo(Path.Combine(session.DownloadFolder(game), "Extract", "Game", "data.bin")).Length);
                Assert.Equal(new[] { "check Roomy Game (W_S).zip password=", "extract Roomy Game (W_S).zip password=" }, FakeHatchZip.Called());
                // Nothing left to extract again
                Assert.False(Download(game.ID).FindControl<Control>("uiBtnExtract")!.IsEnabled);
            }
            finally { GameDownloadUserControl.FreeSpace = freeSpace; }
        }

        [AvaloniaFact]
        public async Task AGameThatFitsNeitherWay_IsNotExtracted_AndTheRoomItNeedsIsTold()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var session = await TestSession.GetAsync();
            using var hatchZip = new FakeHatchZip();
            File.WriteAllText(FakeHatchZip.Flag("no-room"), "");
            byte[] zip = ZipOfAMegabyte();
            Game game = session.Server.AddGame(9302, "Cramped Game", GameType.WINDOWS_SETUP, zip, "Cramped Game (W_S).zip");
            string archive = Path.Combine(session.DownloadFolder(game), "Cramped Game (W_S).zip");
            var freeSpace = GameDownloadUserControl.FreeSpace;
            try
            {
                GameDownloadUserControl.FreeSpace = _ => 100_000;
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
                var model = (GameDownloadViewModel)Download(game.ID).DataContext!;
                // What HatchZip needs (its largest file and its reserve), and what it found free
                string expected = gamevault.Localization.Loc.F("Not enough space to extract: {0} needed, {1} free. Free some space, then extract again.",
                    gamevault.Converter.GameSizeConverter.Text(zip.Length + 1_000_000_000L), gamevault.Converter.GameSizeConverter.Text(500_000));
                await TestSession.WaitUntil(() => model.State == expected, Timeout, "the missing space to be told");
                Assert.True(File.Exists(archive));
                Assert.DoesNotContain(FakeHatchZip.Called(), call => call.StartsWith("extract"));
            }
            finally { GameDownloadUserControl.FreeSpace = freeSpace; }
        }

        [AvaloniaFact]
        public async Task AnArchiveItCanNotEmpty_IsExtractedBy7Zip_WhenThereIsRoom()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var session = await TestSession.GetAsync();
            using var hatchZip = new FakeHatchZip();
            File.WriteAllText(FakeHatchZip.Flag("refuses"), "");// a solid RAR
            Game game = session.Server.AddGame(9303, "Solid Game", GameType.WINDOWS_SETUP, ZipOfAMegabyte(), "Solid Game (W_S).zip");
            string archive = Path.Combine(session.DownloadFolder(game), "Solid Game (W_S).zip");
            try
            {
                SettingsViewModel.Instance.ExtractInPlace = true;
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
                var model = (GameDownloadViewModel)Download(game.ID).DataContext!;
                await TestSession.WaitUntil(() => model.State == "Extracted", Timeout, "the extraction by 7-Zip");
                Assert.True(File.Exists(archive));
                Assert.True(File.Exists(Path.Combine(session.DownloadFolder(game), "Extract", "Game", "data.bin")));
                Assert.Equal(new[] { "check Solid Game (W_S).zip password=" }, FakeHatchZip.Called());
            }
            finally { SettingsViewModel.Instance.ExtractInPlace = false; }
        }

        [AvaloniaFact]
        public async Task AnExtractionStoppedHalfway_ContinuesWhereItWas_AlsoAfterARestart()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var session = await TestSession.GetAsync();
            using var hatchZip = new FakeHatchZip();
            File.WriteAllText(FakeHatchZip.Flag("slow"), "");
            Game game = session.Server.AddGame(9304, "Paused Game", GameType.WINDOWS_SETUP, ZipOfAMegabyte(), "Paused Game (W_S).zip");
            string archive = Path.Combine(session.DownloadFolder(game), "Paused Game (W_S).zip");
            try
            {
                SettingsViewModel.Instance.ExtractInPlace = true;
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
                GameDownloadUserControl control = Download(game.ID);
                var model = (GameDownloadViewModel)control.DataContext!;
                await TestSession.WaitUntil(() => File.Exists(archive + ".hatchzip") && model.ExtractionUIVisibility, Timeout, "the extraction in place to begin");

                Invoke(control, "CancelExtraction_Click");
                await TestSession.WaitUntil(() => model.State == "Extraction paused", Timeout, "the extraction to pause");
                Assert.True(File.Exists(archive));
                Assert.True(File.Exists(archive + ".hatchzip"));
                Assert.False(model.ExtractionUIVisibility);
                Assert.Equal(gamevault.Localization.Loc.T("Continue extraction"), control.FindControl<IconButton>("uiBtnExtract")!.Text);

                // The client started again: the download list shows it paused
                var again = new GameDownloadUserControl(game, session.LibraryRoot, false);
                var againModel = (GameDownloadViewModel)again.DataContext!;
                Assert.Equal("Extraction paused", againModel.State);
                Assert.True(again.FindControl<IconButton>("uiBtnExtract")!.IsEnabled);

                File.Delete(FakeHatchZip.Flag("slow"));
                SettingsViewModel.Instance.ExtractInPlace = false;// a started one is continued by HatchZip anyway
                Invoke(again, "Extract_Click");
                await TestSession.WaitUntil(() => againModel.State == "Extracted", Timeout, "the extraction to continue");
                Assert.False(File.Exists(archive));
                Assert.False(File.Exists(archive + ".hatchzip"));
                Assert.True(File.Exists(Path.Combine(session.DownloadFolder(game), "Extract", "Game", "data.bin")));
                Assert.Equal(2, FakeHatchZip.Called().Count(call => call.StartsWith("extract")));
            }
            finally { SettingsViewModel.Instance.ExtractInPlace = false; }
        }

        [AvaloniaFact]
        public async Task ALockedArchive_IsOpenedWithTheKnownPassword_InPlace()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var session = await TestSession.GetAsync();
            using var hatchZip = new FakeHatchZip();
            File.WriteAllText(FakeHatchZip.Flag("password"), "S3cret");
            string config = LoginManager.Instance.GetUserProfile().UserConfigFile;
            string before = Preferences.Get(AppConfigKey.ExtractionPassword, config, true);
            Game game = session.Server.AddGame(9305, "Locked Game", GameType.WINDOWS_SETUP, ZipOfAMegabyte(), "Locked Game (W_S).zip");
            try
            {
                Preferences.Set(AppConfigKey.ExtractionPassword, "S3cret", config, true);
                SettingsViewModel.Instance.ExtractInPlace = true;
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
                var model = (GameDownloadViewModel)Download(game.ID).DataContext!;
                await TestSession.WaitUntil(() => model.State == "Extracted", Timeout, "the extraction in place");
                Assert.Equal(new[]
                {
                    "check Locked Game (W_S).zip password=",
                    "check Locked Game (W_S).zip password=S3cret",
                    "extract Locked Game (W_S).zip password=S3cret",
                }, FakeHatchZip.Called());
            }
            finally
            {
                SettingsViewModel.Instance.ExtractInPlace = false;
                Preferences.Set(AppConfigKey.ExtractionPassword, before, config, true);
            }
        }
    
        [AvaloniaFact]
        public async Task ALockedArchiveHidingItsFiles_IsEmptied_WhenHatchZipSaysTwoCopiesWouldNotFit()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var session = await TestSession.GetAsync();
            using var hatchZip = new FakeHatchZip();
            File.WriteAllText(FakeHatchZip.Flag("password"), "S3cret");
            File.WriteAllText(FakeHatchZip.Flag("tight"), "");
            string config = LoginManager.Instance.GetUserProfile().UserConfigFile;
            string before = Preferences.Get(AppConfigKey.ExtractionPassword, config, true);
            Game game = session.Server.AddGame(9306, "Hidden Game", GameType.WINDOWS_SETUP, LockedSevenZip("S3cret"), "Hidden Game (W_S).7z");
            string archive = Path.Combine(session.DownloadFolder(game), "Hidden Game (W_S).7z");
            try
            {
                Preferences.Set(AppConfigKey.ExtractionPassword, "S3cret", config, true);
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
                var model = (GameDownloadViewModel)Download(game.ID).DataContext!;
                await TestSession.WaitUntil(() => model.State == "Extracted", Timeout, "the extraction in place");
                Assert.False(File.Exists(archive));
                Assert.Equal(1_000_000, new FileInfo(Path.Combine(session.DownloadFolder(game), "Extract", "Game", "data.bin")).Length);
                Assert.Equal(new[]
                {
                    "check Hidden Game (W_S).7z password=",
                    "check Hidden Game (W_S).7z password=S3cret",
                    "extract Hidden Game (W_S).7z password=S3cret",
                }, FakeHatchZip.Called());
            }
            finally { Preferences.Set(AppConfigKey.ExtractionPassword, before, config, true); }
        }

        [AvaloniaFact]
        public async Task ALockedArchiveHidingItsFiles_GoesTo7Zip_WithThePasswordFound_WhenBothCopiesFit()
        {
            if (!OperatingSystem.IsLinux())
                return;
            var session = await TestSession.GetAsync();
            using var hatchZip = new FakeHatchZip();
            File.WriteAllText(FakeHatchZip.Flag("password"), "S3cret");
            string config = LoginManager.Instance.GetUserProfile().UserConfigFile;
            string before = Preferences.Get(AppConfigKey.ExtractionPassword, config, true);
            Game game = session.Server.AddGame(9307, "Hidden Roomy Game", GameType.WINDOWS_SETUP, LockedSevenZip("S3cret"), "Hidden Roomy Game (W_S).7z");
            string archive = Path.Combine(session.DownloadFolder(game), "Hidden Roomy Game (W_S).7z");
            try
            {
                Preferences.Set(AppConfigKey.ExtractionPassword, "S3cret", config, true);
                await MainWindowViewModel.Instance.Downloads.TryStartDownload(game);
                var model = (GameDownloadViewModel)Download(game.ID).DataContext!;
                await TestSession.WaitUntil(() => model.State == "Extracted", Timeout, "the extraction by 7-Zip");
                Assert.True(File.Exists(archive));
                Assert.Equal(1_000_000, new FileInfo(Path.Combine(session.DownloadFolder(game), "Extract", "Game", "data.bin")).Length);
                Assert.DoesNotContain(FakeHatchZip.Called(), call => call.StartsWith("extract"));
            }
            finally { Preferences.Set(AppConfigKey.ExtractionPassword, before, config, true); }
        }
    }
}
