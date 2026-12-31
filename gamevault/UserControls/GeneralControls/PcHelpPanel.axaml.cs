using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using gamevault.Converter;
using gamevault.Helper;
using gamevault.Helper.Platform;
using gamevault.Localization;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    internal sealed record IssueRow(PcGameIssue Issue)
    {
        public string Title => Issue.Title;
        public string KindText => Loc.T(Issue.Kind switch
        {
            "unresolved" => "Not fixed yet",
            "fixed" => "Fixed: the fix is on the page",
            _ => "An improvement worth making",
        });
        public IBrush Dot => PcHelpPanel.Brush(Issue.Kind switch { "unresolved" => "Brush.Warning", "fixed" => "Brush.Success", _ => "Brush.Accent" });
    }

    internal sealed record LinuxReportRow(LinuxReport Report)
    {
        public string Name => Report.Username;
        public string Verdict => (Report.Worked ? "✓ " + Loc.T("It works") : "✗ " + Loc.T("It does not work")) + (Report.Device != null ? " · " + Report.Device : "");
        public IBrush VerdictBrush => PcHelpPanel.Brush(Report.Worked ? "Brush.Success" : "Brush.Danger");
        public string When => RelativeDate.Format(Report.At);
        public string? Note => Report.Note;
    }

    /// <summary>A PC game's known problems and fixes from PCGamingWiki; on Linux, how it runs there. Not shown when the service has none.</summary>
    public partial class PcHelpPanel : UserControl
    {
        /// <summary>Shown at once; the others are on the wiki's page.</summary>
        internal const int ShownIssues = 8;

        private int gameId;
        private int load;
        private PcGameHelp? help;
        private bool? worked;

        public PcHelpPanel()
        {
            InitializeComponent();
        }

        public int GameId
        {
            get => gameId;
            set
            {
                gameId = value;
                _ = LoadAsync();
            }
        }

        internal static IBrush Brush(string key) => Application.Current?.FindResource(key) as IBrush ?? Brushes.Gray;

        internal async Task LoadAsync()
        {
            int mine = ++load;
            if (gameId <= 0)
                return;
            PcGameHelp? found = await PcHelpService.HelpAsync(gameId);
            if (mine != load)
                return;
            help = found;
            IsVisible = found != null;
            if (found == null)
                return;

            var issues = found.Issues.OrderBy(i => i.Kind switch { "unresolved" => 0, "fixed" => 1, _ => 2 }).ToList();
            uiIssues.ItemsSource = issues.Take(ShownIssues).Select(i => new IssueRow(i)).ToList();
            uiMoreIssues.IsVisible = issues.Count > ShownIssues;
            uiMoreIssues.Content = Loc.F("And {0} more on PCGamingWiki", issues.Count - ShownIssues);
            uiWiki.IsVisible = found.Wiki != null;
            uiNoIssues.IsVisible = issues.Count == 0;
            uiNoIssues.Text = Loc.T(found.Wiki != null ? "PCGamingWiki knows no problem with this game." : "PCGamingWiki has no page for this game.");

            uiLinuxBlock.IsVisible = PlatformInfo.IsLinux;
            if (!PlatformInfo.IsLinux)
                return;
            uiProton.IsVisible = found.ProtonDb != null;
            if (found.ProtonDb is ProtonDbRating proton)
            {
                uiProtonTierText.Text = Loc.T(TierName(proton.Tier));
                uiProtonTier.Background = new SolidColorBrush(Color.Parse(TierColor(proton.Tier)));
                uiProtonText.Text = Loc.F(proton.Total == 1 ? "on ProtonDB ({0} report)" : "on ProtonDB ({0} reports)", proton.Total);
            }
            LinuxReports linux = found.Linux;
            uiPlayersSummary.Text = linux.Worked + linux.Failed == 0 ? Loc.T("No player of the server said yet how it runs.")
                : Loc.F("On the server: works for {0}, not for {1}.", linux.Worked, linux.Failed);
            uiAsk.IsVisible = linux.Enabled;
            uiReports.ItemsSource = linux.Reports.Select(r => new LinuxReportRow(r)).ToList();
            SetWorked(linux.Mine?.Worked);
            uiNote.Text = linux.Mine?.Note ?? "";
            uiSend.Content = Loc.T(linux.Mine != null ? "Update" : "Tell the others");
        }

        internal static string TierName(string tier) => tier switch
        {
            "platinum" => "Platinum",
            "gold" => "Gold",
            "silver" => "Silver",
            "bronze" => "Bronze",
            "borked" => "Borked",
            _ => "Pending",
        };

        private static string TierColor(string tier) => tier switch
        {
            "platinum" => "#B4C7DC",
            "gold" => "#CFB53B",
            "silver" => "#A6A6A6",
            "bronze" => "#CD7F32",
            "borked" => "#E5484D",
            _ => "#8A8A8A",
        };

        private void SetWorked(bool? value)
        {
            worked = value;
            uiWorked.IsChecked = value == true;
            uiFailed.IsChecked = value == false;
            uiSend.IsEnabled = value != null;
        }

        private void Worked_Click(object? sender, RoutedEventArgs e) => SetWorked(true);
        private void Failed_Click(object? sender, RoutedEventArgs e) => SetWorked(false);

        private async void Send_Click(object? sender, RoutedEventArgs e) => await SendAsync();

        internal async Task SendAsync()
        {
            if (worked is not bool said || gameId <= 0)
                return;
            uiSend.IsEnabled = false;
            try
            {
                await PcHelpService.ReportAsync(gameId, said, uiNote.Text?.Trim() is { Length: > 0 } note ? note : null);
                await LoadAsync();
                uiStatus.Text = Loc.T("Thanks, the others see it.");
            }
            catch (Exception ex) { uiStatus.Text = WebExceptionHelper.TryGetServerMessage(ex); }
            finally { uiSend.IsEnabled = worked != null; }
        }

        private void Wiki_Click(object? sender, RoutedEventArgs e)
        {
            if (help?.Wiki is string url)
                PlatformInfo.OpenUrl(url);
        }

        private void Issue_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is IssueRow row)
                PlatformInfo.OpenUrl(row.Issue.Url);
        }

        private void Proton_Click(object? sender, RoutedEventArgs e)
        {
            if (help?.SteamAppId is int appId)
                PlatformInfo.OpenUrl($"https://www.protondb.com/app/{appId}");
        }
    }
}
