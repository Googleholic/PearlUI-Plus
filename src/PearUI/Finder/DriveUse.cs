using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>What fills a drive or a folder: what is in it, the largest first, as bars, with folders to click into. It counts only while it is open, and on cloud and network drives only when told to.</summary>
internal sealed class DriveUse : FinderPanelWindow
{
    private const int MostRows = 200;
    private const double BarWidth = 440;
    private static DriveUse _open;

    /// <summary>One line: a file or a folder, and its share of the whole.</summary>
    public sealed class Row : INotifyPropertyChanged
    {
        internal string Path;
        internal bool IsDir, Link, Counting;
        internal FolderSizes.Total Total;
        public string Name { get; init; }
        public string Glyph { get; init; }
        public string SizeText { get; private set; } = "";
        public double Bar { get; private set; }
        public double Strength => Link ? 0.5 : 1;
        public Cursor Pointer => IsDir && !Link ? Cursors.Hand : null;
        public event PropertyChangedEventHandler PropertyChanged;

        internal void Show(long all)
        {
            string size = Link ? Loc.T("Link") : Counting && Total.Size == 0 ? "…" : (Total.Partial ? "≥ " : "") + FinderWindow.DriveBytes(Total.Size) + (Counting ? " …" : "");
            double bar = all > 0 ? Math.Max(Total.Size > 0 ? 2 : 0, BarWidth * Total.Size / all) : 0;
            if (size != SizeText) { SizeText = size; PropertyChanged?.Invoke(this, new(nameof(SizeText))); }
            if (Math.Abs(bar - Bar) >= 0.5) { Bar = bar; PropertyChanged?.Invoke(this, new(nameof(Bar))); }
        }
    }

    private readonly ObservableCollection<Row> _rows = new();   // what is on screen
    private readonly ListBox _list;
    private readonly TextBlock _where = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _sum = new() { FontSize = 13, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly Button _up, _work;
    private readonly HashSet<string> _allowed = new(StringComparer.OrdinalIgnoreCase);   // cloud and network drives that may be looked through
    private Dictionary<string, Row> _all = new(StringComparer.OrdinalIgnoreCase);
    private long _rest;                // the files too small for a row, together
    private int _restCount;
    private string _path, _space;
    private CancellationTokenSource _stop = new();

    /// <summary>Opens the window for a drive or folder, or takes the open one there. UI thread.</summary>
    internal static void Show(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        _open ??= new DriveUse();
        _open.Present();
        _open.Go(path);
    }

    private DriveUse() : base("What Takes Up Space", 640, 580)
    {
        _up = new Button { Style = (Style)Application.Current.FindResource("FlatButton"), Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 10, 0), ToolTip = Loc.T("Enclosing Folder"), Focusable = false };
        var arrow = new TextBlock { Text = "\uE74A", FontSize = 12 };
        arrow.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        _up.Content = arrow;
        _up.Click += (_, _) => Up();
        var line = new DockPanel();
        DockPanel.SetDock(_up, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(_sum, System.Windows.Controls.Dock.Right);
        line.Children.Add(_up);
        line.Children.Add(_sum);
        line.Children.Add(_where);
        Top.Children.Add(line);

        _list = new ListBox { ItemsSource = _rows, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4), ItemTemplate = RowTemplate, ItemContainerStyle = RowStyle };
        _list.SetResourceReference(ForegroundProperty, "Brush.Text");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        _list.MouseLeftButtonUp += (_, e) => { if ((e.OriginalSource as FrameworkElement)?.DataContext is Row row) Into(row); };
        Plate.Child = _list;

        _work = AddButton("Work It Out", () => { _allowed.Add(Disk.PlaceOf(_path)); Go(_path); }, accent: true);
        AddButton("Show in Finder", () => FinderWindow.ShowFolder(_path));

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Back || e.Key == Key.System && e.SystemKey == Key.Up) Up();
            else if (e.Key == Key.Enter && _list.IsKeyboardFocusWithin && _list.SelectedItem is Row row) Into(row);
            else if (e.Key == Key.F5) { FolderSizes.Shared.Forget(_path); Go(_path); }
            else return;
            e.Handled = true;
        };
        Closed += (_, _) => { _stop.Cancel(); if (_open == this) _open = null; };
    }

    private void Into(Row row) { if (row.IsDir && !row.Link) Go(row.Path); }
    private void Up() { if (Path.GetDirectoryName(_path.TrimEnd('\\')) is { Length: > 0 } parent) Go(parent); }

    // ---------------------------------------------------------------- one folder
    private sealed record Look(string Drive, bool Away, List<FolderSizes.Child> Inside, string Space);

    private async void Go(string path)
    {
        _stop.Cancel();
        var stop = _stop = new CancellationTokenSource();
        _path = path;
        _all = new(StringComparer.OrdinalIgnoreCase);
        _rows.Clear();
        (_rest, _restCount, _space) = (0, 0, null);
        _where.Text = path;
        _where.ToolTip = path;
        _sum.Text = "";
        _up.IsEnabled = !string.IsNullOrEmpty(Path.GetDirectoryName(path.TrimEnd('\\')));
        _work.Visibility = Visibility.Collapsed;
        Say(Loc.T("Working it out…"));

        bool allowed = _allowed.Contains(Disk.PlaceOf(path));
        var asked = Disk.Ask(path, () =>
        {
            string drive = CloudFiles.LocalDrive(path);
            if (drive == null && !allowed) return new Look(null, true, null, null);
            string space = null;
            if (Path.GetPathRoot(path)?.TrimEnd('\\') == path.TrimEnd('\\'))
                try { var d = new DriveInfo(path); space = Loc.F("{0} free of {1}", FinderWindow.DriveBytes(d.AvailableFreeSpace), FinderWindow.DriveBytes(d.TotalSize)); } catch { }   // a network folder has no drive to ask
            return new Look(drive ?? Disk.PlaceOf(path), drive == null, FolderSizes.List(path), space);
        }, () => !stop.IsCancellationRequested);
        Look look;
        try
        {
            if (!await Disk.Within(asked) && !stop.IsCancellationRequested) Say(Disk.Waiting(Disk.PlaceOf(path), late: true));
            look = await asked;
        }
        catch { if (!stop.IsCancellationRequested) Say(Loc.T("This folder can't be read.")); return; }
        if (stop.IsCancellationRequested || look == null) return;
        if (look.Inside == null)
        {
            Say(Loc.T("This is a cloud or network drive. Looking through all of it can take a while; no file is downloaded."));
            _work.Visibility = Visibility.Visible;
            return;
        }

        _space = look.Space;
        var ask = new List<string>();
        var files = look.Inside.Where(c => !c.IsDir).OrderByDescending(c => c.Size).ToList();
        foreach (var c in look.Inside.Where(c => c.IsDir).Concat(files.Take(MostRows)))
        {
            var row = new Row { Name = c.Name, Glyph = c.IsLink ? "\uE71B" : c.IsDir ? "\uE8B7" : c.Online ? "\uE753" : "\uE7C3", Path = c.Path, IsDir = c.IsDir, Link = c.IsLink, Total = new(c.Size, c.Online ? c.Size : 0, false) };
            if (c.IsDir && !c.IsLink)
            {
                if (FolderSizes.Shared.Known(c.Path) is { } known) row.Total = known;
                else { row.Counting = true; ask.Add(c.Path); }
            }
            _all[c.Path] = row;
        }
        _rest = files.Skip(MostRows).Sum(c => c.Size);
        _restCount = Math.Max(0, files.Count - MostRows);
        Arrange();
        Say(Loc.T("Working it out…"));
        if (_rows.Count > 0) { _list.SelectedIndex = 0; _list.Focus(); }
        if (ask.Count > 0)
            try { await FolderSizes.Shared.Run(look.Drive, ask, found => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (!stop.IsCancellationRequested) Take(found); }), aside: false, stop.Token); }
            catch (Exception ex) { ErrorLog.Note(ex); }
        // After the last batch, which may still be on its way.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (!stop.IsCancellationRequested) Finish(); });
    }

    private void Take(List<FolderSizes.Found> found)
    {
        foreach (var f in found)
            if (_all.TryGetValue(f.Path, out var row)) (row.Total, row.Counting) = (f.Total, !f.Done);
        Arrange();
    }

    private void Finish()
    {
        foreach (var row in _all.Values) row.Counting = false;
        Arrange();
        var notes = new List<string>();
        if (_all.Count == 0) notes.Add(Loc.T("This folder is empty."));
        long online = _all.Values.Sum(r => r.Total.Online);
        if (online > 0) notes.Add(Loc.F("{0} of it is only in the cloud.", FinderWindow.DriveBytes(online)));
        if (_all.Values.Any(r => r.Total.Partial)) notes.Add(Loc.T("Some folders could not be looked into, so there is more than this."));
        if (_all.Count + _restCount - _rows.Count is > 0 and var more) notes.Add(Loc.F("and {0} more", more));
        Say(string.Join(" ", notes));
    }

    /// <summary>The largest on top. Rows that stay keep their place in the list, so nothing blinks and a click lands on what was pointed at.</summary>
    private void Arrange()
    {
        long all = _rest + _all.Values.Sum(r => r.Total.Size);
        var wanted = _all.Values.OrderByDescending(r => r.Total.Size).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).Take(MostRows).ToList();
        for (int i = 0; i < wanted.Count; i++)
        {
            wanted[i].Show(all);
            if (i < _rows.Count && _rows[i] == wanted[i]) continue;
            int at = _rows.IndexOf(wanted[i]);
            if (at >= 0) _rows.Move(at, i); else _rows.Insert(i, wanted[i]);
        }
        while (_rows.Count > wanted.Count) _rows.RemoveAt(_rows.Count - 1);
        _sum.Text = FinderWindow.DriveBytes(all) + (_space == null ? "" : "  ·  " + _space);
    }

    // ---------------------------------------------------------------- the pieces
    private const string Xmlns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    private static readonly DataTemplate RowTemplate = (DataTemplate)XamlReader.Parse(
        $"<DataTemplate {Xmlns}><Grid Height='42' Background='Transparent' Cursor='{{Binding Pointer}}' Opacity='{{Binding Strength}}'>" +
        "<Grid.ColumnDefinitions><ColumnDefinition Width='30'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
        "<TextBlock Text='{Binding Glyph}' FontFamily='{DynamicResource Font.Icons}' FontSize='16' Opacity='0.8' VerticalAlignment='Center'/>" +
        "<StackPanel Grid.Column='1' Grid.ColumnSpan='2' VerticalAlignment='Center'>" +
        "<TextBlock Text='{Binding Name}' FontSize='12.5' Margin='0,0,110,0' TextTrimming='CharacterEllipsis'/>" +
        $"<Grid Height='6' Margin='0,5,0,0' Width='{BarWidth}' HorizontalAlignment='Left'><Border CornerRadius='3' Background='{{DynamicResource Brush.Track}}'/>" +
        "<Border CornerRadius='3' HorizontalAlignment='Left' Width='{Binding Bar}' Background='{DynamicResource Brush.Accent}'/></Grid></StackPanel>" +
        "<TextBlock Grid.Column='2' Text='{Binding SizeText}' FontSize='12.5' Opacity='0.8' VerticalAlignment='Center'/>" +
        "</Grid></DataTemplate>");

    internal static readonly Style RowStyle = (Style)XamlReader.Parse(
        $"<Style {Xmlns} TargetType='ListBoxItem'><Setter Property='Foreground' Value='{{DynamicResource Brush.Text}}'/><Setter Property='FocusVisualStyle' Value='{{x:Null}}'/>" +
        "<Setter Property='HorizontalContentAlignment' Value='Stretch'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>" +
        "<Border x:Name='Bd' CornerRadius='7' Background='Transparent' Padding='8,0'><ContentPresenter/></Border>" +
        "<ControlTemplate.Triggers><Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='#28808080'/></Trigger>" +
        "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#1C808080'/></Trigger></ControlTemplate.Triggers>" +
        "</ControlTemplate></Setter.Value></Setter></Style>");
}
