using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PearUI.Core;

namespace PearUI.Widgets;

/// <summary>
/// A server's processor, memory and fullest disk, looked up over ssh when the widget opens, once an hour after that, and on a click. The time
/// at the top right says when that was. The dot is green, orange (something stopped or is filling up) or red (out of reach or nearly full).
/// Medium adds the amounts and names what stopped. A click also opens the server's own page.
/// Reading order: name, processor, memory, disk, then the line that says what is going on.
/// </summary>
internal sealed class ServerWidget : WidgetContent
{
    private static readonly Brush Good = Frozen(0x30, 0xB1, 0x4B), Warning = Frozen(0xFF, 0x9F, 0x0A), Bad = Frozen(0xFF, 0x45, 0x3A), Unknown = Frozen(0x98, 0x98, 0x9D);

    private readonly Ellipse _dot = new() { Width = 9, Height = 9, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center, Fill = Unknown };
    private readonly TextBlock _name = Label(13, FontWeights.SemiBold), _status = Label(11, FontWeights.Normal, "Brush.SecondaryText"), _checked = Label(10.5, FontWeights.Normal, "Brush.SecondaryText");
    private readonly Meter _cpu, _memory, _disk;
    private bool _opened, _closed;

    public override string Kind => "Server";
    /// <summary>Only how often it asks itself whether a look is due (<see cref="ServerWatch.IsDue"/>); that does not touch the server.</summary>
    public override TimeSpan? Interval => TimeSpan.FromMinutes(1);

    public ServerWidget(string size) : base(size)
    {
        (_cpu, _memory, _disk) = (new Meter("CPU", IsMedium), new Meter("Memory", IsMedium), new Meter("Disk", IsMedium));
        var head = new DockPanel { VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(_dot, System.Windows.Controls.Dock.Left);
        head.Children.Add(_dot);
        DockPanel.SetDock(_checked, System.Windows.Controls.Dock.Right);
        _checked.Margin = new Thickness(6, 0, 0, 0);
        _checked.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(_checked);
        head.Children.Add(_name);
        _status.VerticalAlignment = VerticalAlignment.Bottom;

        FrameworkElement meters;
        if (IsMedium)
        {
            var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
            foreach (var m in new[] { _cpu, _memory, _disk })
            {
                if (g.ColumnDefinitions.Count > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                Grid.SetColumn(m.Element, g.ColumnDefinitions.Count);
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(m.Element);
            }
            meters = g;
        }
        else
        {
            var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            foreach (var m in new[] { _cpu, _memory, _disk }) s.Children.Add(m.Element);
            meters = s;
        }
        var root = new Grid { Margin = new Thickness(Pad, 13, Pad, 12), Background = Brushes.Transparent };
        root.Children.Add(head);
        root.Children.Add(meters);
        root.Children.Add(_status);
        Root = root;
    }

    public override void Update(DateTime now)
    {
        Refresh(byHand: !_opened);
        _opened = true;
    }

    private async void Refresh(bool byHand)
    {
        string host = ServerWatch.Host;
        if (host.Length == 0)
        {
            Show("Server", Unknown, Loc.T("Choose a server in Settings"), null);
            return;
        }
        if (ServerWatch.Last is { } last && last.Host == host) Show(last);
        else Show(host, Unknown, Loc.T("Checking…"), null);
        if (!byHand && !ServerWatch.IsDue(host)) return;
        if (byHand) _status.Text = Loc.T("Checking…");
        try
        {
            var look = await ServerWatch.LookAsync(host);
            if (!_closed && host == ServerWatch.Host) Show(look);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    private void Show(ServerWatch.Look look)
    {
        if (look.Report is not { } r)
        {
            Show(look.Host, look.PcOffline ? Unknown : Bad, Loc.T(look.Problem), null, look.At);
            return;
        }
        string up = Loc.F("Up {0}", r.Uptime.TotalDays >= 1 ? Loc.F("{0}d {1}h", (int)r.Uptime.TotalDays, r.Uptime.Hours) : Loc.F("{0}h {1}m", (int)r.Uptime.TotalHours, r.Uptime.Minutes));
        // What made the dot change colour comes first; with nothing to say, how long it has been running.
        string status = r.Health == ServerHealth.Bad ? Loc.T(r.Memory >= r.Disk ? "Memory nearly full" : "Disk nearly full") : r.Stopped.Count switch
        {
            0 when r.Health == ServerHealth.Good => up,
            0 => Loc.T(Math.Max(r.Memory, r.Disk) < ServerReport.Warn ? "Very busy" : r.Memory >= r.Disk ? "Memory filling up" : "Disk filling up"),
            1 when IsMedium => Loc.F("Stopped: {0}", r.Stopped[0]),
            1 => Loc.T("1 service stopped"),
            _ when IsMedium => Loc.F("{0} stopped: {1}", r.Stopped.Count, string.Join(", ", r.Stopped)),
            _ => Loc.F("{0} services stopped", r.Stopped.Count),
        };
        Show(look.Host, r.Health switch { ServerHealth.Bad => Bad, ServerHealth.Warning => Warning, _ => Good }, status, r, look.At);
        Root.ToolTip = string.Join("\n", new[] { up, CheckedAt(look.At) }
            .Concat(r.Stopped.Take(12).Select(s => Loc.F("Stopped: {0}", s))));
    }

    private void Show(string name, Brush dot, string status, ServerReport r, DateTime? at = null)
    {
        _name.Text = name;
        _dot.Fill = dot;
        _status.Text = status;
        _status.SetResourceReference(TextBlock.ForegroundProperty, r == null || r.Health != ServerHealth.Good ? "Brush.Text" : "Brush.SecondaryText");
        _cpu.Set(r?.Cpu, r == null ? "" : r.Cores == 1 ? Loc.T("1 core") : Loc.F("{0} cores", r.Cores));
        _memory.Set(r?.Memory, r == null ? "" : Amount(r.MemoryUsedKb, r.MemoryTotalKb));
        _disk.Set(r?.Disk, r == null ? "" : Amount(r.DiskUsedKb, r.DiskTotalKb));
        // The small one has room for the time alone; its tooltip says what it is.
        _checked.Text = at is not { } t ? "" : IsMedium ? CheckedAt(t) : t.ToString("t", CultureInfo.CurrentCulture);
        Root.ToolTip = at is { } seen ? CheckedAt(seen) : null;
        AccessibleName = r == null ? Loc.F("Server widget, {0}, {1}", name, status)
            : Loc.F("Server widget, {0}, CPU {1} percent, memory {2} percent, disk {3} percent, {4}", name, r.Cpu, r.Memory, r.Disk, status);
        if (at is { } said) AccessibleName += ", " + CheckedAt(said);
    }

    private static string CheckedAt(DateTime at) => Loc.F("Checked at {0}", at.ToString("t", CultureInfo.CurrentCulture));

    private static string Amount(long usedKb, long totalKb) => Loc.F("{0:0} of {1:0} GB", usedKb / 1048576.0, totalKb / 1048576.0);

    public override void OnClick()
    {
        Refresh(byHand: true);
        string page = (SettingsStore.Current.ServerPage ?? "").Trim();
        if (Uri.TryCreate(page, UriKind.Absolute, out var u) && u.Scheme is "https" or "http") Launch.Open(u.AbsoluteUri);
    }

    /// <summary>The user's own commands. Choosing one only opens its card, which asks first.</summary>
    public override List<PearUI.Shell.GlassMenu.Entry> MenuEntries() =>
        ServerRunner.Ready.Select(c => new PearUI.Shell.GlassMenu.Entry(c.Name.Trim() + "…", Action: () => ServerCommandCard.Ask(c))).ToList();

    public override void Dispose() => _closed = true;

    private static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    /// <summary>One figure: a name, a percentage and a bar; the roomy version adds the amounts.</summary>
    private sealed class Meter
    {
        private readonly TextBlock _value, _detail;
        private readonly LevelBar _bar = new(4);
        public FrameworkElement Element { get; }

        public Meter(string name, bool roomy)
        {
            var title = Label(roomy ? 12 : 11, FontWeights.SemiBold, "Brush.SecondaryText");
            title.Text = Loc.T(name);
            title.VerticalAlignment = VerticalAlignment.Center;
            _value = Label(roomy ? 28 : 14, FontWeights.SemiBold, display: true);
            _value.TextTrimming = TextTrimming.None;
            var s = new StackPanel();
            if (roomy)
            {
                s.Children.Add(title);
                s.Children.Add(_value);
                _bar.Element.Margin = new Thickness(0, 2, 0, 4);
                s.Children.Add(_bar.Element);
                _detail = Label(10.5, FontWeights.Normal, "Brush.SecondaryText");
                s.Children.Add(_detail);
            }
            else
            {
                var g = new Grid();
                _value.HorizontalAlignment = HorizontalAlignment.Right;
                g.Children.Add(title);
                g.Children.Add(_value);
                s.Children.Add(g);
                _bar.Element.Margin = new Thickness(0, 1, 0, 4);
                s.Children.Add(_bar.Element);
            }
            Element = s;
        }

        public void Set(int? percent, string detail)
        {
            _value.Text = percent is int p ? p.ToString(CultureInfo.CurrentCulture) + "%" : "--";
            _bar.Set((percent ?? 0) / 100.0);
            if (_detail != null) _detail.Text = detail;
        }
    }
}
