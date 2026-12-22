using System.Windows;
using System.Windows.Controls;
using PearUI.ControlCenter;
using PearUI.Core;

namespace PearUI.MenuBar.Vpn;

/// <summary>The VPN part of Settings → Menu Bar. Not there without Private Internet Access on this PC.</summary>
internal static class VpnPanel
{
    public static FrameworkElement Create()
    {
        var all = new StackPanel();
        if (!PiaCli.Installed) return all;

        var box = new CheckBox { Content = "VPN (Private Internet Access)", IsChecked = SettingsStore.Current.MenuBarShowVpn };
        box.Click += (_, _) => { SettingsStore.Current.MenuBarShowVpn = box.IsChecked == true; SettingsStore.Save(); };
        var hint = new TextBlock { Text = "A shield: solid while connected, hollow while not. A pause always reconnects by itself, also when PearUI is closed meanwhile." };
        hint.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        var rows = new StackPanel();
        rows.Children.Add(box);
        rows.Children.Add(hint);
        var card = new Border { Child = rows };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        var label = new TextBlock { Text = "VPN" };
        label.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
        all.Children.Add(label);
        all.Children.Add(card);
        return all;
    }
}

/// <summary>The tile in Control Center's quick row, for whoever adds it. Turning it off is the pause of 5 minutes, so one click never leaves the VPN off.</summary>
internal static class VpnTile
{
    public static IEnumerable<QuickTile> IfInstalled => !PiaCli.Installed ? Array.Empty<QuickTile>() : new[]
    {
        new QuickTile { Id = "vpn", Label = "VPN", FullName = "VPN: turning it off pauses it for 5 minutes", Glyph = "\uEA18", ReadAsync = ReadAsync,
            SetAsync = on => on ? VpnService.Instance.ConnectAsync() : VpnService.Instance.PauseAsync() },
    };

    private static async Task<TileState> ReadAsync()
    {
        var vpn = VpnService.Instance;
        var state = vpn.State != VpnState.Unknown ? vpn.State : VpnText.State(await PiaCli.RunAsync("get", "connectionstate"));
        return new(state == VpnState.Connected || VpnText.Coming(state),
            Loc.T(vpn.PausedUntil != null ? "Paused" : state == VpnState.Connected ? "On" : VpnText.Coming(state) ? "Connecting…" : "Off"), state != VpnState.Unknown);
    }
}
