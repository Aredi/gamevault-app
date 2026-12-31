using Avalonia.Controls;
using gamevault.Converter;
using gamevault.Helper;
using gamevault.Localization;
using GameVault.Core.CloudSaves;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace gamevault.UserControls
{
    internal sealed record AchievementRow(CrackAchievement Achievement, double? Percent)
    {
        public string Name => Achievement.DisplayName;
        public string? Description => Achievement.Description;
        public string Detail
        {
            get
            {
                var parts = new List<string>();
                if (Achievement.EarnedAt is DateTime at && at != DateTime.MinValue)
                    parts.Add(RelativeDate.Format(at.ToLocalTime()));
                if (Percent is double p)
                    parts.Add(Loc.F("{0} % of Steam players", Math.Round(p, p < 10 ? 1 : 0)));
                return string.Join(" · ", parts);
            }
        }
    }

    internal sealed record AchievementPlayerRow(PcAchievementsOfPlayer Player)
    {
        public string Name => Player.Username;
        public string Count => Player.Total is int total ? $"{Player.Earned} / {total}" : Player.Earned.ToString();
    }

    /// <summary>A cracked PC game's achievements: the ones earned on this computer (latest first) and the other players' counts.</summary>
    public partial class AchievementsPanel : UserControl
    {
        internal const int ShownLatest = 5;

        private int load;

        public AchievementsPanel()
        {
            InitializeComponent();
        }

        /// <summary>Shows the game's achievements; <paramref name="installation"/> is null when the game is not installed here.</summary>
        internal async Task LoadAsync(int gameId, string? installation)
        {
            int mine = ++load;
            PcAchievementsView? view = installation != null ? await PcAchievementsService.ReadAsync(gameId, installation) : null;
            List<PcAchievementsOfPlayer> others = await PcAchievementsService.OfGameAsync(gameId);
            if (mine != load)
                return;
            int me = LoginManager.Instance.GetCurrentUser()?.ID ?? -1;
            others = others.Where(p => p.UserId != me && p.Earned > 0).OrderByDescending(p => p.Earned).ToList();
            IsVisible = view != null || others.Count > 0;
            if (!IsVisible)
                return;

            uiCount.IsVisible = uiBar.IsVisible = view != null;
            uiOthers.ItemsSource = others.Select(p => new AchievementPlayerRow(p)).ToList();
            if (view == null)
            {
                uiLatest.ItemsSource = null;
                uiNone.IsVisible = false;
                return;
            }
            uiCount.Text = $"{view.Earned} / {view.Total}";
            uiBar.Value = view.Total == 0 ? 0 : (double)view.Earned / view.Total;
            var latest = view.All.Where(a => a.EarnedAt != null).OrderByDescending(a => a.EarnedAt).Take(ShownLatest)
                .Select(a => new AchievementRow(a, view.Percents.TryGetValue(a.Name, out double p) ? p : null)).ToList();
            uiLatest.ItemsSource = latest;
            uiNone.IsVisible = latest.Count == 0;
            uiNone.Text = Loc.T("None earned yet. They appear here as you play.");
            await PcAchievementsService.SendAsync(view);
        }
    }
}
