using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GameVault.Core;
using GameVault.Core.Couch;
using gamevault.Localization;
using System.Linq;

namespace gamevault.UserControls
{
    /// <summary>The wireless gamepads' batteries beside the clock, and a word when one runs low.</summary>
    public partial class CouchUserControl
    {
        private readonly CouchBattery.Warnings batteryWarnings = new();
        private static readonly IBrush LowBattery = new SolidColorBrush(Color.Parse("#E5484D"));

        private void ShowBatteries()
        {
            if (gamepad is not { CanRead: true })
                return;
            var pads = gamepad.Batteries();
            uiBatteries.Children.Clear();
            foreach (var (_, name, power) in pads.Where(p => CouchBattery.Shown(p.Power)))
                uiBatteries.Children.Add(Battery(name, power));
            uiBatteries.IsVisible = uiBatteries.Children.Count > 0;
            foreach (var (pad, power) in batteryWarnings.Check(pads.Select(p => (p.Pad, p.Power))))
            {
                string name = pads.First(p => p.Pad == pad).Name;
                Log.Info($"Gamepad battery {power}: {name}");
                ShowNotice(Loc.F(power == PadPower.Empty ? "{0}: battery almost empty, plug it in" : "{0}: battery low", string.IsNullOrEmpty(name) ? Loc.T("Gamepad") : name));
            }
        }

        /// <summary>A battery drawn as on a console: three bars, red when one is left.</summary>
        private static Control Battery(string name, PadPower power)
        {
            IBrush color = CouchBattery.IsLow(power) ? LowBattery : (IBrush)(Application.Current?.FindResource("Brush.Foreground") as IBrush ?? Brushes.White);
            var bars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(2) };
            for (int i = 0; i < 3; i++)
                bars.Children.Add(new Border { Width = 7, Height = 12, CornerRadius = new CornerRadius(1), Background = i < CouchBattery.Bars(power) ? color : Brushes.Transparent });
            var body = new Border { BorderBrush = color, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), Child = bars };
            var nub = new Border { Width = 3, Height = 8, Background = color, CornerRadius = new CornerRadius(0, 2, 2, 0), VerticalAlignment = VerticalAlignment.Center };
            var battery = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { body, nub } };
            ToolTip.SetTip(battery, string.IsNullOrEmpty(name) ? Loc.T("Gamepad") : name);
            return battery;
        }
    }
}
