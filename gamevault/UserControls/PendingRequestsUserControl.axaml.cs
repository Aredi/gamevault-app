using Avalonia.Controls;
using Avalonia.Interactivity;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.ViewModels;
using System.Collections.Generic;

namespace gamevault.UserControls
{
    /// <summary>The players' game requests still waiting, shown to an administrator when they sign in.</summary>
    public partial class PendingRequestsUserControl : UserControl
    {
        public PendingRequestsUserControl() : this(new List<PendingGameRequest>()) { }

        public PendingRequestsUserControl(List<PendingGameRequest> pending)
        {
            InitializeComponent();
            uiTitle.Text = pending.Count == 1 ? Loc.T("1 game request waiting") : Loc.F("{0} game requests waiting", pending.Count);
            uiRequests.ItemsSource = pending;
        }

        private void Close_Click(object? sender, RoutedEventArgs e) => MainWindowViewModel.Instance.ClosePopup();
    }
}
