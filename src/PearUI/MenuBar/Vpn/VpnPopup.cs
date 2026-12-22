using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Shell;

namespace PearUI.MenuBar.Vpn;

/// <summary>The VPN: whether it is connected, where to, the address others see, and connect, disconnect or pause it.</summary>
public sealed class VpnPopup : BarPopup
{
    private readonly VpnMark _mark = new(20);
    private readonly TextBlock _state = Soft(), _region = Value(), _address = Value(), _note = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _main = new() { FontSize = 13 }, _pause = new() { FontSize = 13, Margin = new Thickness(0, 8, 0, 0) };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };   // counts a pause down, only while the card is open
    private VpnState _readFor = VpnState.Unknown;

    public VpnPopup() : base(300)
    {
        var vpn = VpnService.Instance;
        var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };

        var badge = new Grid { Width = 34, Height = 34, Margin = new Thickness(0, 0, 10, 0) };
        var circle = new System.Windows.Shapes.Ellipse();
        circle.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Brush.TileIcon");
        badge.Children.Add(circle);
        badge.Children.Add(_mark);
        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        who.Children.Add(new TextBlock { Text = "Private Internet Access", FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        who.Children.Add(_state);
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(badge);
        head.Children.Add(who);
        root.Children.Add(head);

        root.Children.Add(Line("Region", _region));
        root.Children.Add(Line("Public address", _address));
        root.Children.Add(_note);

        _main.Margin = new Thickness(0, 14, 0, 0);
        _pause.SetResourceReference(StyleProperty, "FlatButton");
        _main.Click += (_, _) => _ = Off(vpn) ? vpn.ConnectAsync() : vpn.DisconnectAsync();
        _pause.Click += (_, _) => _ = vpn.PauseAsync();
        root.Children.Add(_main);
        root.Children.Add(_pause);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 2) };
        tools.Children.Add(Tool("\uE8A7", "Open Private Internet Access", () => { CloseMenu(); PiaCli.OpenClient(); }));
        tools.Children.Add(Tool("\uE713", "Settings", () => { CloseMenu(); App.Instance.ShowSettings("MenuBar"); }));
        root.Children.Add(tools);
        Content = root;

        Fill();
        _clock.Tick += (_, _) => { if (vpn.PausedUntil != null) Fill(); };
        vpn.Changed += Update;
        Closed += (_, _) => { _clock.Stop(); vpn.Changed -= Update; };
    }

    protected override void OnShown()
    {
        _clock.Start();
        Read();
    }

    /// <summary>The state in words, also for the bar.</summary>
    internal static string Say(VpnService vpn) => vpn.PausedUntil is { } until && vpn.State != VpnState.Connected
        ? until > DateTimeOffset.UtcNow && !VpnText.Coming(vpn.State) ? Loc.F("Paused, reconnects in {0}", VpnText.Left(until - DateTimeOffset.UtcNow)) : Loc.T("Reconnecting…")
        : Loc.T(vpn.State switch
        {
            VpnState.Connected => "Connected",
            VpnState.Connecting => "Connecting…",
            VpnState.Reconnecting or VpnState.DisconnectingToReconnect or VpnState.Interrupted => "Reconnecting…",
            VpnState.Disconnecting => "Disconnecting…",
            VpnState.Disconnected => "Not connected",
            _ => "Private Internet Access is not answering",
        });

    private static bool Off(VpnService vpn) => vpn.PausedUntil != null || vpn.State is VpnState.Disconnected or VpnState.Disconnecting or VpnState.Unknown;

    private void Update()
    {
        Fill();
        Fit();
        if (IsVisible && VpnService.Instance.State != _readFor) Read();
    }

    /// <summary>The region and address belong to a state: asked for again when it changes.</summary>
    private void Read()
    {
        _readFor = VpnService.Instance.State;
        _ = VpnService.Instance.ReadDetailsAsync();
    }

    private void Fill()
    {
        var vpn = VpnService.Instance;
        bool paused = vpn.PausedUntil != null, off = Off(vpn);
        _mark.Show(vpn.State, paused);
        _state.Text = Say(vpn);
        _region.Text = vpn.Region.Length > 0 ? vpn.Region : "…";
        _address.Text = vpn.Address.Length > 0 ? vpn.Address : "…";
        _note.Text = vpn.Problem == null ? "" : Loc.T(vpn.Problem);
        _note.Visibility = _note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _main.Content = Loc.T(paused ? "Reconnect now" : off ? "Connect" : "Disconnect");
        _main.SetResourceReference(StyleProperty, off ? "AccentButton" : "FlatButton");
        _pause.Content = Loc.T("Pause for 5 minutes");
        _pause.Visibility = vpn.State == VpnState.Connected && !paused ? Visibility.Visible : Visibility.Collapsed;
    }

    private static TextBlock Soft()
    {
        var text = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SecondaryText");
        return text;
    }

    private static TextBlock Value()
    {
        var text = Soft();
        text.FontSize = 12.5;
        return text;
    }

    private static UIElement Line(string label, TextBlock value)
    {
        var row = PopupParts.Line(new TextBlock { Text = Loc.T(label), FontSize = 12.5 }, value);
        row.Margin = new Thickness(0, 6, 0, 0);
        return row;
    }

    private static Button Tool(string glyph, string name, Action click)
    {
        var button = new Button { Content = new GlassIcon { Text = glyph, Size = 16 }, Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = Loc.T(name) };
        button.SetResourceReference(StyleProperty, "RoundButton");
        button.Click += (_, _) => click();
        AutomationProperties.SetName(button, Loc.T(name));
        return button;
    }
}
