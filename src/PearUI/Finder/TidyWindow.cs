using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>What could go from the Downloads folder, with the reason, to tick and move to a folder of one's own choice. Nothing is ticked beforehand, and the last move can be undone, also after a restart.</summary>
internal sealed class TidyWindow : FinderPanelWindow
{
    private static TidyWindow _open;
    private static readonly TidyMoves Moves = new(Path.Combine(SettingsStore.Folder, "downloads-tidy"));

    /// <summary>One line: something that could go.</summary>
    public sealed class Row : INotifyPropertyChanged
    {
        private bool _ticked;
        internal DownloadsTidy.Entry Entry;
        public string Name { get; init; }
        public string Glyph { get; init; }
        public string Why { get; init; }
        public string SizeText { get; init; }
        public string DateText { get; init; }
        public bool Ticked { get => _ticked; set { if (_ticked != value) { _ticked = value; PropertyChanged?.Invoke(this, new(nameof(Ticked))); } } }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    private readonly ListBox _list;
    private readonly TextBlock _to = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) };
    private readonly Button _all, _undo, _move;
    private readonly string _downloads = DownloadsFolder.Path;
    private readonly CancellationTokenSource _closed = new();
    private List<Row> _rows = new();
    private bool _busy;
    private int _reading;

    internal static void Open()
    {
        _open ??= new TidyWindow();
        _open.Present();
        if (!_open._busy) _open.Read(null);
    }

    private TidyWindow() : base("Tidy Downloads", 680, 580)
    {
        var hint = new TextBlock { Text = Loc.T("Tick what you no longer need in Downloads. It is moved to a folder you choose, never deleted."), FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        Top.Children.Add(hint);
        var choose = new Button { Content = Loc.T("Choose…"), Style = (Style)Application.Current.FindResource("FlatButton") };
        choose.Click += (_, _) => Choose();
        var line = new DockPanel();
        DockPanel.SetDock(choose, System.Windows.Controls.Dock.Right);
        line.Children.Add(choose);
        line.Children.Add(_to);
        Top.Children.Add(line);

        _list = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4), ItemTemplate = RowTemplate, ItemContainerStyle = RowStyle };
        _list.SetResourceReference(ForegroundProperty, "Brush.Text");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.MouseLeftButtonUp += (_, e) => { if ((e.OriginalSource as FrameworkElement)?.DataContext is Row row) Tick(row); };
        Plate.Child = _list;

        _all = AddButton("Tick All", () => { bool on = _rows.Any(r => !r.Ticked); foreach (var r in _rows) r.Ticked = on; Update(); });
        _undo = AddButton("Undo", Undo);
        _move = AddButton("Move", Move, accent: true);
        _undo.IsEnabled = false;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Space && _list.IsKeyboardFocusWithin && _list.SelectedItem is Row row) Tick(row);
            else if (e.Key == Key.F5 && !_busy) Read(null);
            else return;
            e.Handled = true;
        };
        Closed += (_, _) => { _closed.Cancel(); if (_open == this) _open = null; };
        Update();
    }

    private void Tick(Row row) { if (_busy) return; row.Ticked = !row.Ticked; Update(); }

    // ---------------------------------------------------------------- the list
    /// <param name="said">What just happened; it stays in the line at the bottom until something is ticked.</param>
    private async void Read(string said)
    {
        int id = ++_reading;
        string to = SettingsStore.Current.FinderTidyFolder;
        var ticked = _rows.Where(r => r.Ticked).Select(r => r.Entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (said == null) Say(Loc.T("Loading…"));
        List<DownloadsTidy.Item> items = null;
        int back = 0;
        try
        {
            (items, back) = await Disk.Ask(_downloads, () => CloudFiles.LocalDrive(_downloads) == null ? (null, 0)
                : (DownloadsTidy.Plan(DownloadsTidy.Read(_downloads, _closed.Token), DateTime.UtcNow, to), Moves.CanUndo()));
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { said = ex.Message; }
        if (id != _reading || _open != this) return;
        _rows = (items ?? new()).Select(i => new Row
        {
            Entry = i.Entry, Name = i.Entry.Name, Glyph = i.Entry.IsDir ? "\uE8B7" : "\uE7C3", Ticked = ticked.Contains(i.Entry.Path),
            SizeText = FinderWindow.Bytes(i.Entry.Size), DateText = i.Entry.Date.ToLocalTime().ToString("d"),
            Why = i.Reason switch
            {
                TidyReason.Unpacked => Loc.T("Already unpacked: its folder is beside it"),
                TidyReason.Installer => Loc.F("Installer, older than {0} days", DownloadsTidy.InstallerDays),
                _ => Loc.F("Older than {0} days", DownloadsTidy.OldDays),
            },
        }).ToList();
        _list.ItemsSource = _rows;
        _undo.IsEnabled = back > 0 && !_busy;
        Update();
        if (said != null) Say(said);
        else if (items == null) Say(Loc.T("Downloads is on a cloud or network drive, so it can't be tidied here."));
        else if (_rows.Count == 0) Say(Loc.T("Nothing to tidy."));
    }

    private void Update()
    {
        var ticked = _rows.Where(r => r.Ticked).ToList();
        string to = SettingsStore.Current.FinderTidyFolder;
        _to.Text = string.IsNullOrEmpty(to) ? Loc.T("Move to: choose a folder first") : Loc.F("Move to: {0}", to);
        _to.ToolTip = string.IsNullOrEmpty(to) ? null : to;
        _all.Content = Loc.T(_rows.Count > 0 && ticked.Count == _rows.Count ? "Tick None" : "Tick All");
        _all.IsEnabled = _rows.Count > 0 && !_busy;
        _move.IsEnabled = ticked.Count > 0 && !string.IsNullOrEmpty(to) && !_busy;
        Say(ticked.Count == 0 ? _rows.Count == 0 ? "" : Loc.F("{0} items", _rows.Count) : Loc.F("{0} ticked, {1}", ticked.Count, FinderWindow.Bytes(ticked.Sum(r => r.Entry.Size))));
    }

    // ---------------------------------------------------------------- moving
    private static string Trouble(TidyTrouble t) => t switch
    {
        TidyTrouble.NoFolder => Loc.T("That folder isn't there. Choose another one."),
        TidyTrouble.SameFolder => Loc.T("That is the Downloads folder itself. Choose another one."),
        TidyTrouble.OtherDrive => Loc.T("Choose a folder on the same drive as Downloads."),
        _ => null,
    };

    private async void Choose()
    {
        if (_busy) return;
        string folder = await Settings.Pick.Folder(Loc.T("Where to move old downloads"));
        if (folder == null || _open != this || _busy) return;
        var trouble = await Task.Run(() => TidyMoves.Check(_downloads, folder));
        if (_open != this || _busy) return;
        if (trouble != TidyTrouble.None) { Say(Trouble(trouble)); return; }
        SettingsStore.Current.FinderTidyFolder = folder;
        SettingsStore.Save();
        Update();
        Read(null);   // the folder chosen is not one to suggest
    }

    private void Move()
    {
        var files = _rows.Where(r => r.Ticked).Select(r => r.Entry).ToList();
        string to = SettingsStore.Current.FinderTidyFolder;
        if (files.Count == 0 || string.IsNullOrEmpty(to)) return;
        Work(() => TidyMoves.Check(_downloads, to) is var t and not TidyTrouble.None ? (null, Trouble(t)) : (Moves.Move(files, to), null), "Moved {0} items.");
    }

    private void Undo() => Work(() => (Moves.Undo(), null), "Brought back {0} items.");

    private async void Work(Func<(TidyMoves.Result Result, string Trouble)> work, string said)
    {
        if (_busy) return;
        _busy = true;
        _undo.IsEnabled = false;
        Update();
        string say;
        try
        {
            var (result, trouble) = await Task.Run(work);
            say = trouble;
            if (result != null)
            {
                if (result.Moved.Count > 0) FinderWindow.Followed(result.Moved);
                say = result.Moved.Count > 0 || result.Failed.Count == 0 ? Loc.F(said, result.Moved.Count) : "";
                if (result.Failed.Count > 0) say = (say + " " + Loc.F("{0} stayed where they were: {1}", result.Failed.Count, Loc.T(result.Failed[0].Why))).Trim();
            }
        }
        catch (Exception ex) { ErrorLog.Note(ex); say = ex.Message; }
        _busy = false;
        if (_open == this) Read(say);
    }

    // ---------------------------------------------------------------- the pieces
    private const string Xmlns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    private static readonly DataTemplate RowTemplate = (DataTemplate)XamlReader.Parse(
        $"<DataTemplate {Xmlns}><Grid Height='44' Background='Transparent' Cursor='Hand'>" +
        "<Grid.ColumnDefinitions><ColumnDefinition Width='30'/><ColumnDefinition Width='28'/><ColumnDefinition Width='*'/><ColumnDefinition Width='90'/><ColumnDefinition Width='90'/></Grid.ColumnDefinitions>" +
        "<Border x:Name='Box' Width='17' Height='17' CornerRadius='5' BorderThickness='1.2' BorderBrush='#80808080' HorizontalAlignment='Left' VerticalAlignment='Center'>" +
        "<TextBlock x:Name='Tick' Text='&#xE73E;' FontFamily='{DynamicResource Font.Icons}' FontSize='11' Foreground='White' HorizontalAlignment='Center' VerticalAlignment='Center' Visibility='Collapsed'/></Border>" +
        "<TextBlock Grid.Column='1' Text='{Binding Glyph}' FontFamily='{DynamicResource Font.Icons}' FontSize='16' Opacity='0.8' VerticalAlignment='Center'/>" +
        "<StackPanel Grid.Column='2' VerticalAlignment='Center' Margin='0,0,10,0'><TextBlock Text='{Binding Name}' ToolTip='{Binding Name}' FontSize='12.5' TextTrimming='CharacterEllipsis'/>" +
        "<TextBlock Text='{Binding Why}' FontSize='11.5' Opacity='0.65' Margin='0,1,0,0' TextTrimming='CharacterEllipsis'/></StackPanel>" +
        "<TextBlock Grid.Column='3' Text='{Binding DateText}' FontSize='12' Opacity='0.7' HorizontalAlignment='Right' VerticalAlignment='Center'/>" +
        "<TextBlock Grid.Column='4' Text='{Binding SizeText}' FontSize='12' Opacity='0.7' HorizontalAlignment='Right' VerticalAlignment='Center'/></Grid>" +
        "<DataTemplate.Triggers><DataTrigger Binding='{Binding Ticked}' Value='True'><Setter TargetName='Tick' Property='Visibility' Value='Visible'/>" +
        "<Setter TargetName='Box' Property='Background' Value='{DynamicResource Brush.Accent}'/><Setter TargetName='Box' Property='BorderBrush' Value='{DynamicResource Brush.Accent}'/></DataTrigger></DataTemplate.Triggers></DataTemplate>");

    private static readonly Style RowStyle = DriveUse.RowStyle;
}
