using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PearUI.Core;
using PearUI.MenuBar.Vpn;

namespace PearUI.MenuBar;

/// <summary>The VPN's shield in the menu bar. Not there without Private Internet Access on this PC, or while it is switched off.</summary>
public partial class MenuBarWindow
{
    private Button _vpnButton;

    private Button MakeVpnButton()
    {
        var mark = new VpnMark(16);
        _vpnButton = new Button { Style = (Style)FindResource("BarButton"), Content = mark };
        _vpnButton.Click += Vpn_Click;

        void Show()
        {
            var vpn = VpnService.Instance;
            _vpnButton.Visibility = vpn.On ? Visibility.Visible : Visibility.Collapsed;
            mark.Show(vpn.State, vpn.PausedUntil != null);
            string text = Loc.F("VPN: {0}", VpnPopup.Say(vpn));
            _vpnButton.ToolTip = text;
            AutomationProperties.SetName(_vpnButton, text);
        }
        void Update()
        {
            var before = _vpnButton.Visibility;
            Show();
            if (before == _vpnButton.Visibility) return;
            UpdateOverflowButton();
            FitMedia();
        }
        Show();
        VpnService.Instance.Changed += Update;
        Closed += (_, _) => VpnService.Instance.Changed -= Update;
        return _vpnButton;
    }

    private void Vpn_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(_vpnButton, () => new VpnPopup());
}
