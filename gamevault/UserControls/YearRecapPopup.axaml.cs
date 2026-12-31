using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using gamevault.Converter;
using gamevault.Helper;
using gamevault.Helper.Platform;
using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using GameVault.Core;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    internal sealed record RecapGameRow(int Index, RecapGame Game, int MostMinutes)
    {
        public string Place => (Index + 1).ToString(CultureInfo.CurrentCulture);
        public string Name => Game.Name;
        public string Time => YearRecapPopup.Hours(Game.Minutes);
        public double BarWidth => MostMinutes == 0 ? 0 : Math.Max(6, 420.0 * Game.Minutes / MostMinutes);
    }

    /// <summary>"Your 2026 on the Sanctuary": the player's year from the service, as a card saved as an image to share.</summary>
    public partial class YearRecapPopup : UserControl
    {
        private readonly int year;
        private YearRecap? recap;

        public YearRecapPopup() : this(DateTime.Now.Year) { }

        public YearRecapPopup(int year)
        {
            this.year = year;
            InitializeComponent();
            uiStatus.Text = Loc.T("Loading...");
            Loaded += async (_, _) => await LoadAsync();
        }

        /// <summary>The year the recap is about: the one ending in the first half of January, else this one.</summary>
        public static int YearShown(DateTime now) => now.Month == 1 && now.Day <= 15 ? now.Year - 1 : now.Year;

        /// <summary>From the 26th of December to mid-January, the player is told once that the year's recap is ready.</summary>
        internal static void TellOnce(DateTime now)
        {
            if (!(now.Month == 12 && now.Day >= 26 || now.Month == 1 && now.Day <= 15) || !LoginManager.Instance.IsLoggedIn())
                return;
            try
            {
                string configFile = LoginManager.Instance.GetUserProfile().UserConfigFile;
                string year = YearShown(now).ToString(CultureInfo.InvariantCulture);
                if (Preferences.Get(AppConfigKey.RecapToldYear, configFile) == year)
                    return;
                Preferences.Set(AppConfigKey.RecapToldYear, year, configFile);
                ToastMessageHelper.ShowAsIs(Loc.F("Your {0} on the Sanctuary", year), Loc.F("It is on your profile: \"Your year {0}\".", year));
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        internal static string Hours(int minutes) => (string)new GameTimeConverter().Convert(minutes, typeof(string), null, CultureInfo.CurrentCulture)!;

        internal async Task LoadAsync()
        {
            recap = await YearRecapService.RecapAsync(year);
            if (recap == null)
            {
                uiStatus.Text = Loc.T("The recap could not be made, try again later.");
                return;
            }
            uiStatus.Text = "";
            uiCard.IsVisible = uiActions.IsVisible = true;
            uiHeading.Text = Loc.F("Your {0} on the Sanctuary", recap.Year);
            uiPlayer.Text = LoginManager.Instance.GetCurrentUser()?.Username ?? "";
            if (recap.Minutes == 0)
            {
                uiTime.Text = "0 h";
                uiTimeSplit.Text = Loc.T("Nothing played this year yet.");
            }
            else
            {
                uiTime.Text = Hours(recap.Minutes);
                uiTimeSplit.Text = Loc.F(recap.Games == 1 ? "played, on {0} game" : "played, on {0} games", recap.Games)
                    + (recap.RetroMinutes > 0 && recap.PcMinutes > 0 ? "\n" + Loc.F("{0} on PC, {1} in retro", Hours(recap.PcMinutes), Hours(recap.RetroMinutes)) : "");
            }
            int most = recap.Top.Count == 0 ? 0 : recap.Top.Max(g => g.Minutes);
            uiTop.ItemsSource = recap.Top.Select((g, i) => new RecapGameRow(i, g, most)).ToList();
            uiTop.IsVisible = recap.Top.Count > 0;

            uiFacts.Children.Clear();
            uiFacts.Children.Add(Fact(recap.Challenges.ToString(CultureInfo.CurrentCulture), Loc.T(recap.Challenges == 1 ? "challenge of the week" : "challenges of the week")));
            uiFacts.Children.Add(Fact(recap.Achievements.ToString(CultureInfo.CurrentCulture), Loc.T(recap.Achievements == 1 ? "retro achievement" : "retro achievements")));
            uiFacts.Children.Add(recap.BiggestWeek is RecapWeek week
                ? Fact(Hours(week.Minutes), Loc.F("your biggest week, from {0}", week.StartsAt.ToString("d MMMM", CultureInfo.CurrentCulture)))
                : Fact("—", Loc.T("your biggest week")));

            uiRank.Text = recap.Rank > 0
                ? Loc.F("{0} of {1} players by time played", Ordinal(recap.Rank), recap.Players)
                : Loc.F(recap.Players == 1 ? "{0} player played this year" : "{0} players played this year", recap.Players);
            uiLeaders.Text = string.Join("   ", recap.Leaders.Select((l, i) => $"{Ordinal(i + 1)} {l.Username} · {Hours(l.Minutes)}"));
            uiRankBox.IsVisible = recap.Players > 0;
        }

        private static string Ordinal(int place) => place == 1 ? Loc.T("1st") : Loc.F("{0}th", place);

        private static Control Fact(string value, string label) => new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, 0, 12, 0),
            Children =
            {
                new TextBlock { Text = value, FontSize = 24, FontWeight = FontWeight.Bold, Foreground = Brushes.White },
                new TextBlock { Text = label, FontSize = 12.5, Foreground = new SolidColorBrush(Color.Parse("#B9C2D6")), TextWrapping = TextWrapping.Wrap },
            },
        };

        /// <summary>The card as a PNG in the pictures' SanctuaryVault folder, at twice its size for a sharp image on Discord.</summary>
        internal string? SaveImage()
        {
            if (recap == null || uiCard.Bounds.Width <= 0)
                return null;
            var size = new PixelSize((int)(uiCard.Bounds.Width * 2), (int)(uiCard.Bounds.Height * 2));
            using var bitmap = new RenderTargetBitmap(size, new Vector(192, 192));
            bitmap.Render(uiCard);
            Directory.CreateDirectory(GameCaptures.OwnFolder);
            string file = Path.Combine(GameCaptures.OwnFolder, $"SanctuaryVault-{recap.Year}.png");
            bitmap.Save(file);
            return file;
        }

        private void Save_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                string? file = SaveImage();
                if (file == null)
                    return;
                uiStatus.Text = Loc.F("Saved in {0}", file);
                PlatformInfo.OpenFolder(Path.GetDirectoryName(file)!);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Year recap image");
                uiStatus.Text = ex.Message;
            }
        }

        private void Close_Click(object? sender, RoutedEventArgs e) => MainWindowViewModel.Instance.ClosePopup();
    }
}
