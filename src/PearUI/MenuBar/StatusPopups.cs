using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PearUI.Core;
using PearUI.Native;
using PearUI.Settings;
using PearUI.Shell;

namespace PearUI.MenuBar;

/// <summary>Small building blocks the menu bar popups share.</summary>
internal static class PopupParts
{
    public static TextBlock Title(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 0, 0, 10) };

    public static TextBlock Small(string text) => new() { Text = text, FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap };

    /// <summary>A clickable row with a soft hover.</summary>
    public static Border Row(UIElement content, Action click, string tip = null)
    {
        var b = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 7, 8, 7), Margin = new Thickness(0, 1, 0, 1), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = content, ToolTip = tip };
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    /// <summary>The size of a <see cref="Row"/>, but nothing to click yet.</summary>
    public static Border Waiting(UIElement content) => new() { Padding = new Thickness(8, 7, 8, 7), Margin = new Thickness(0, 1, 0, 1), Child = content };

    public static TextBlock Glyph(string glyph, double size = 15)
    {
        var t = new TextBlock { Text = glyph, FontSize = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        return t;
    }

    /// <summary>An on/off switch drawn like the macOS ones.</summary>
    public static Border Switch(bool on)
    {
        var knob = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Brushes.White, HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(2) };
        var track = new Border { Width = 40, Height = 22, CornerRadius = new CornerRadius(11), Child = knob };
        if (on) track.SetResourceReference(Border.BackgroundProperty, "Brush.Accent"); else track.SetResourceReference(Border.BackgroundProperty, "Brush.Track");
        return track;
    }

    public static Grid Line(UIElement left, UIElement right)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(left);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return g;
    }
}

/// <summary>The battery: charge, power source, time left, health and charge cycles.</summary>
public sealed class BatteryPopup : BarPopup
{
    private readonly TextBlock _health = Value("…"), _cycles = Value("…");

    public BatteryPopup() : base(290)
    {
        FallbackCornerRadius = 20;
        var bat = SystemStatus.GetBattery();
        var root = new StackPanel { Margin = new Thickness(14, 14, 14, 10) };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 10) };
        head.Children.Add(HardwareIcons.Battery(46, bat.Percent, bat.Charging));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        text.Children.Add(new TextBlock { Text = bat.Percent + "%", FontSize = 22, FontWeight = FontWeights.SemiBold });
        text.Children.Add(PopupParts.Small(Loc.T(bat.Charging ? "Charging" : bat.PluggedIn ? "Plugged in, not charging" : "On battery")));
        head.Children.Add(text);
        root.Children.Add(head);

        root.Children.Add(Line("Power source", Value(Loc.T(bat.PluggedIn ? "Power adapter" : "Battery"))));
        if (!bat.PluggedIn) root.Children.Add(Line("Time remaining", Value(Left(bat))));
        root.Children.Add(Line("Health", _health));
        root.Children.Add(Line("Charge cycles", _cycles));

        var sep = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 4) };
        sep.SetResourceReference(Border.BackgroundProperty, "Brush.Separator");
        root.Children.Add(sep);
        root.Children.Add(SaverRow());
        root.Children.Add(PopupParts.Row(new TextBlock { Text = "Battery Settings…", FontSize = 12.5 }, () => { CloseMenu(); Launch.Settings("batterysaver"); }));
        Content = root;
        _ = Load();
    }

    private async Task Load()
    {
        var p = await Task.Run(PcInfo.GatherBattery);
        _health.Text = p.BatteryDesignMwh > 0 && p.BatteryFullMwh > 0 ? ((double)p.BatteryFullMwh / p.BatteryDesignMwh).ToString("P0") : "—";
        _cycles.Text = p.BatteryCycles > 0 ? p.BatteryCycles.ToString() : "—";
    }

    private static string Left(BatteryInfo b)
    {
        if (b.SecondsLeft < 0) return "—";
        int minutes = b.SecondsLeft / 60;
        return minutes >= 60 ? Loc.F("{0} h {1} min", minutes / 60, minutes % 60) : Loc.F("{0} min", Math.Max(1, minutes));
    }

    /// <summary>
    /// Battery saver (Windows 11's Energy Saver). While its state can be read, the row is a switch that flips it in place
    /// (Native/EnergySaver; Windows has no public API for this, see Core/EnergySaverState). When the state can't be
    /// read, or a switch doesn't take, it opens Windows' own battery saver page instead of showing a switch that could lie.
    /// https://learn.microsoft.com/windows/apps/develop/launch/launch-settings-app (ms-settings:batterysaver-settings)
    /// </summary>
    private UIElement SaverRow()
    {
        var state = EnergySaver.Read();
        if (state == SaverState.Unknown) return SaverSettingsRow();

        bool on = state == SaverState.On;
        var switchHost = new Border { Child = PopupParts.Switch(on), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = "Battery saver", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        return PopupParts.Row(PopupParts.Line(label, switchHost), () =>
        {
            if (EnergySaver.TrySet(!on))
            {
                on = !on;
                switchHost.Child = PopupParts.Switch(on);
            }
            else { CloseMenu(); Launch.Settings("batterysaver-settings"); }   // Windows ignored it: let its own page do it
        });
    }

    /// <summary>The fallback row: opens Windows' battery saver page.</summary>
    private UIElement SaverSettingsRow()
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = "Battery saver", FontSize = 12.5 });
        var hint = PopupParts.Small("Turn on or off in Windows Settings");
        hint.FontSize = 11;
        text.Children.Add(hint);
        var chevron = PopupParts.Glyph(((char)0xE76C).ToString(), 11);   // ChevronRight
        chevron.Opacity = 0.5;
        return PopupParts.Row(PopupParts.Line(text, chevron), () => { CloseMenu(); Launch.Settings("batterysaver-settings"); });
    }

    private static TextBlock Value(string text) => new() { Text = text, FontSize = 12.5, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Right };

    private static UIElement Line(string label, TextBlock value)
    {
        var row = PopupParts.Line(new TextBlock { Text = Loc.T(label), FontSize = 12.5 }, value);
        row.Margin = new Thickness(8, 4, 8, 4);
        return row;
    }
}

/// <summary>Display brightness: a slider for each display.</summary>
public sealed class BrightnessPopup : BarPopup
{
    public BrightnessPopup() : base(300)
    {
        FallbackCornerRadius = 20;
        var root = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        var screens = System.Windows.Forms.Screen.AllScreens.OrderByDescending(s => s.Primary).ToList();
        foreach (var screen in screens)
        {
            if (screens.Count > 1)   // which is which; one slider needs no name
            {
                var name = new TextBlock { Text = screen.Primary ? Loc.T("Main display") : Loc.F("Display {0}", screens.IndexOf(screen) + 1), FontSize = 12, Margin = new Thickness(4, root.Children.Count > 0 ? 12 : 0, 0, 6) };
                name.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SecondaryText");
                root.Children.Add(name);
            }
            var slider = new PillSlider { Glyph = "" };
            int last = -1;
            slider.UserChanged += (_, v) =>
            {
                int b = (int)Math.Round(v);
                if (b == last) return;
                last = b;
                ScreenBrightness.Set(screen, b);
            };
            root.Children.Add(slider);
            _ = Load(screen, slider);
        }
        Content = root;
    }

    private static async Task Load(System.Windows.Forms.Screen screen, PillSlider slider)
    {
        int b = await Task.Run(() => ScreenBrightness.Get(screen));
        if (!slider.IsMouseCaptured) slider.Value = b;
    }
}

/// <summary>
/// Every drive with how full it is; click one to open it. The popup opens at once and each drive is asked on a thread of its own: a network
/// drive that is gone or a cloud drive that sleeps can take half a minute to answer, and then only its own row waits.
/// </summary>
public sealed class DisksPopup : BarPopup
{
    private sealed record Drive(string Root, DriveType Type, string Label, long Total, long Free);

    // Drives that have not answered yet. Opening the popup again waits for the same answer instead of asking once more. UI thread only.
    private static readonly Dictionary<string, Task<Drive>> Asking = new();

    private readonly StackPanel _root = new() { Margin = new Thickness(10, 12, 10, 12) };
    private int _waiting, _shown;
    private bool _closed;

    public DisksPopup() : base(320)
    {
        FallbackCornerRadius = 20;
        Closed += (_, _) => _closed = true;
        var title = PopupParts.Title("Disks");
        title.Margin = new Thickness(6, 0, 0, 6);
        _root.Children.Add(title);
        Content = _root;

        var drives = DriveInfo.GetDrives().Select(d => d.Name).ToList();   // the letters alone: no drive is touched
        _waiting = drives.Count;
        foreach (string drive in drives)
        {
            var sub = Sub(Loc.T("Checking…"));
            var slot = new Border { Child = PopupParts.Waiting(Line(drive.TrimEnd('\\'), sub, 0, null)) };
            _root.Children.Add(slot);
            _ = FillAsync(drive, slot, sub);
        }
        if (drives.Count == 0) _root.Children.Add(PopupParts.Small("No disks found."));
    }

    private async Task FillAsync(string drive, Border slot, TextBlock sub)
    {
        Drive d = null;
        try
        {
            if (!Asking.TryGetValue(drive, out var ask) || ask.IsCompleted)
                Asking[drive] = ask = Task.Factory.StartNew(() => Read(drive), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            // Windows cannot be told to stop asking, so the row says so and is still filled in if the answer comes after all.
            if (await Task.WhenAny(ask, Task.Delay(5000)) != ask) sub.Text = Loc.T("No answer");
            d = await ask;
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        if (_closed) return;

        _waiting--;
        if (d != null) { _shown++; slot.Child = MakeRow(d); }
        else slot.Visibility = Visibility.Collapsed;   // an empty card reader, a DVD drive, a network drive that is not there
        if (_waiting == 0 && _shown == 0) _root.Children.Add(PopupParts.Small("No disks found."));
        Fit();
    }

    /// <summary>On a thread of its own: each of these can wait for the drive. Null for a drive that is not shown.</summary>
    private static Drive Read(string drive)
    {
        var d = new DriveInfo(drive);
        if (d.DriveType is DriveType.CDRom or DriveType.NoRootDirectory || !d.IsReady) return null;
        return new Drive(d.RootDirectory.FullName, d.DriveType, d.VolumeLabel, d.TotalSize, d.AvailableFreeSpace);
    }

    private UIElement MakeRow(Drive d)
    {
        double used = d.Total > 0 ? 1 - (double)d.Free / d.Total : 0;
        string name = string.IsNullOrWhiteSpace(d.Label) ? (d.Type == DriveType.Removable ? Loc.T("Removable Disk") : Loc.T("Local Disk")) : d.Label;
        var row = Line($"{name} ({d.Root.TrimEnd('\\')})", Sub(Loc.F("{0} free of {1}", Size(d.Free), Size(d.Total))), used, d.Type);
        return PopupParts.Row(row, () => { Launch.Open(d.Root); CloseMenu(); }, "Open " + d.Root);
    }

    private static TextBlock Sub(string text) => new() { Text = text, FontSize = 11, Opacity = 0.6, Margin = new Thickness(0, 2, 0, 0) };

    /// <summary>What a row shows. <paramref name="used"/> is not drawn while the drive has not answered (no type yet).</summary>
    private static Grid Line(string text, TextBlock sub, double used, DriveType? type)
    {
        var label = new TextBlock { Text = text, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };

        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 6, 0, 0) };
        track.SetResourceReference(Border.BackgroundProperty, "Brush.Track");
        var fill = new Border { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
        if (used > 0.9) fill.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)); else fill.SetResourceReference(Border.BackgroundProperty, "Brush.Accent");
        var bar = new Grid();
        bar.Children.Add(track);
        if (type != null) bar.Children.Add(fill);
        bar.SizeChanged += (_, e) => fill.Width = Math.Max(4, e.NewSize.Width * used);

        var icon = PopupParts.Glyph(type == DriveType.Removable ? "" : "", 20);
        icon.Margin = new Thickness(0, 0, 10, 0);
        var col = new StackPanel();
        col.Children.Add(label); col.Children.Add(sub); col.Children.Add(bar);
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(icon);
        Grid.SetColumn(col, 1);
        row.Children.Add(col);
        return row;
    }

    private static string Size(long bytes)
    {
        double gb = bytes / 1073741824.0;
        return gb >= 1000 ? (gb / 1024).ToString("0.#") + " TB" : gb >= 10 ? gb.ToString("0") + " GB" : gb.ToString("0.#") + " GB";
    }
}

/// <summary>Microphone or camera: which apps use it now, and a way to switch it off.</summary>
public sealed class PrivacyPopup : BarPopup
{
    private readonly string _kind;   // "microphone" or "webcam"
    private readonly StackPanel _root = new() { Margin = new Thickness(10, 12, 10, 12) };

    public PrivacyPopup(string kind) : base(300)
    {
        _kind = kind;
        FallbackCornerRadius = 20;
        Content = _root;
        Build();
    }

    private void Build()
    {
        _root.Children.Clear();
        bool mic = _kind == "microphone";
        var title = PopupParts.Title(mic ? "Microphone" : "Camera");
        title.Margin = new Thickness(6, 0, 0, 6);
        _root.Children.Add(title);

        var users = PrivacyUsage.InUse(_kind);
        var info = PopupParts.Small(users.Count == 0 ? Loc.T("Not in use right now.") : Loc.F("In use by {0}.", string.Join(", ", users)));
        info.Margin = new Thickness(6, 0, 6, 8);
        _root.Children.Add(info);

        if (mic)
        {
            bool micOff = DeviceAccess.IsOff(_kind);
            _root.Children.Add(PopupParts.Row(PopupParts.Line(new TextBlock { Text = "Turn off microphone for all apps", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center }, PopupParts.Switch(micOff)),
                async () =>
                {
                    var back = WindowTracker.Instance.ForegroundWindow;   // the window you were in: you are taken back to it
                    CloseMenu();
                    await DeviceAccess.SetOffAsync(_kind, !micOff, back);
                }, "Blocks every app from using the microphone until you turn this off."));
            _root.Children.Add(PopupParts.Small("Apps that are already recording may need to be reopened."));
            ((TextBlock)_root.Children[^1]).Margin = new Thickness(8, 2, 8, 6);
        }
        else
        {
            bool off = DeviceAccess.IsOff(_kind);
            _root.Children.Add(PopupParts.Row(PopupParts.Line(new TextBlock { Text = "Turn off camera for all apps", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center }, PopupParts.Switch(off)),
                async () =>
                {
                    // Windows only accepts the change through its own Settings page, which is driven out of sight.
                    var back = WindowTracker.Instance.ForegroundWindow;   // the window you were in: you are taken back to it
                    CloseMenu();
                    await DeviceAccess.SetOffAsync(_kind, !off, back);
                }, "Blocks every app from using the camera until you turn this off."));
            _root.Children.Add(PopupParts.Small("Apps that are already using the camera may need to be reopened."));
            ((TextBlock)_root.Children[^1]).Margin = new Thickness(8, 2, 8, 6);
        }

    }
}

/// <summary>The notifications Windows received, in PearUI's look, with Do Not Disturb.</summary>
public sealed class NotificationsPopup : BarPopup
{
    private readonly StackPanel _root = new() { Margin = new Thickness(10, 12, 10, 10) };
    private readonly StackPanel _list = new();
    private readonly Action _changed;

    public NotificationsPopup() : base(370)
    {
        FallbackCornerRadius = 20;
        Content = _root;
        Build();
        _changed = () => Dispatcher.BeginInvoke(Fill);
        NotificationService.Instance.Changed += _changed;
        NotificationDigest.RulesChanged += _changed;
        Closed += (_, _) => { NotificationService.Instance.Changed -= _changed; NotificationDigest.RulesChanged -= _changed; };
    }

    private void Build()
    {
        _root.Children.Clear();
        var title = PopupParts.Title("Notifications");
        title.Margin = new Thickness(6, 0, 0, 0);
        var clear = new TextBlock { Text = "Clear All", FontSize = 12, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        clear.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Accent");
        clear.MouseLeftButtonUp += (_, _) => NotificationService.Instance.Clear();
        var head = PopupParts.Line(title, clear);
        head.Margin = new Thickness(0, 0, 0, 4);
        _root.Children.Add(head);

        bool dnd = SystemStatus.GetDoNotDisturb();
        _root.Children.Add(PopupParts.Row(PopupParts.Line(new TextBlock { Text = "Do Not Disturb", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center }, PopupParts.Switch(dnd)),
            () => { SystemStatus.SetDoNotDisturb(!dnd); Build(); }, "Silence banners from apps"));

        _root.Children.Add(new Border { Height = 1, Margin = new Thickness(6, 6, 6, 6), Opacity = 0.5, Background = null, BorderThickness = new Thickness(0, 1, 0, 0) });
        ((Border)_root.Children[^1]).SetResourceReference(Border.BorderBrushProperty, "Brush.Separator");

        var scroll = new ScrollViewer { MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
        _root.Children.Add(scroll);
        Fill();
    }

    private void Fill()
    {
        List();
        Fit();
    }

    private void List()
    {
        _list.Children.Clear();
        var items = NotificationService.Instance.Items;
        if (items.Count == 0)
        {
            var none = PopupParts.Small(SettingsStore.Current.CustomNotifications ? "No notifications." : "Turn on \"Show notifications in PearUI\" in Settings → Menu Bar to see them here.");
            none.Margin = new Thickness(6, 8, 6, 12);
            _list.Children.Add(none);
            return;
        }
        foreach (var n in items.Take(40))
        {
            var item = n;
            _list.Children.Add(NotificationCards.Build(item,
                () => { NotificationCards.Open(item); NotificationService.Instance.Dismiss(item.Id, clicked: true); CloseMenu(); },
                () => NotificationService.Instance.Dismiss(item.Id)));
        }
    }
}
