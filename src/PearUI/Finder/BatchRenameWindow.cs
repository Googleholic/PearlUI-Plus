using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.Finder;

/// <summary>New names for the selected files: replace text, add text, or one name with a number, with every new name shown before anything happens.</summary>
internal sealed class BatchRenameWindow : OverlayWindow
{
    private static BatchRenameWindow _open;

    /// <summary>One line of the preview.</summary>
    public sealed class Line
    {
        public string Old { get; init; }
        public string New { get; init; }
        public Brush Ink { get; init; }
        public double Strength { get; init; }
        public string Note { get; init; }
    }

    private static readonly Brush Wrong = Frozen(Color.FromRgb(0xFF, 0x45, 0x3A));
    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private readonly IReadOnlyList<(string Path, bool IsDir)> _files;
    private readonly Action<List<(string From, string To)>> _done;
    private readonly ComboBox _mode, _place, _numberPlace;
    private readonly TextBox _find, _with, _text, _name, _start;
    private readonly Grid _fields = new() { Margin = new Thickness(0, 10, 0, 12) };
    private readonly ListBox _list;
    private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _rename;
    private IReadOnlySet<string> _taken = new HashSet<string>();
    private List<RenamePlan.Step> _steps = new();
    private bool _read, _busy;

    public static void Open(Window finder, IReadOnlyList<(string Path, bool IsDir)> files, Action<List<(string From, string To)>> done)
    {
        _open?.Close();
        var w = _open = new BatchRenameWindow(files, done);
        EventHandler gone = (_, _) => w.Close();
        finder.Closed += gone;
        w.Closed += (_, _) => finder.Closed -= gone;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = finder.Left + (finder.ActualWidth - w.Width) / 2;
        w.Top = finder.Top + 60;
        w.Show();
        w.Activate();
        Win32.ActivateWindow(w.Handle);
        w._find.Focus();
    }

    private BatchRenameWindow(IReadOnlyList<(string Path, bool IsDir)> files, Action<List<(string From, string To)>> done) : base(SurfaceKind.Popup, noActivate: false, liquid: true)
    {
        _files = files;
        _done = done;
        Title = "PearUI Rename";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        FallbackCornerRadius = 22;

        _mode = Combo("Replace Text", "Add Text", "Name and Number");
        _place = Combo("after the name", "before the name");
        _numberPlace = Combo("number after", "number before");
        _find = Field("Find", out var find);
        _with = Field("Replace with", out var with);
        _text = Field("Text", out var text);
        _name = Field("Name", out var name);
        _start = Field("Start at", out var start);
        _start.Text = "1";
        _start.MaxLength = 9;

        var top = new DockPanel();
        _mode.Width = 180;
        DockPanel.SetDock(_mode, System.Windows.Controls.Dock.Right);
        top.Children.Add(_mode);
        top.Children.Add(new TextBlock { Text = Loc.F("Rename {0} items", files.Count), FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });

        void Fields(params (FrameworkElement Field, double Width)[] fields)
        {
            _fields.Children.Clear();
            _fields.ColumnDefinitions.Clear();
            for (int i = 0; i < fields.Length; i++)
            {
                _fields.ColumnDefinitions.Add(new ColumnDefinition { Width = fields[i].Width > 0 ? new GridLength(fields[i].Width) : new GridLength(1, GridUnitType.Star) });
                fields[i].Field.Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0);
                Grid.SetColumn(fields[i].Field, i);
                _fields.Children.Add(fields[i].Field);
            }
        }
        void ShowMode()
        {
            switch (_mode.SelectedIndex)
            {
                case 0: Fields((find, 0), (with, 0)); break;
                case 1: Fields((text, 0), (_place, 160)); break;
                default: Fields((name, 0), (start, 92), (_numberPlace, 150)); break;
            }
            Plan();
            Dispatcher.BeginInvoke(() => (_mode.SelectedIndex switch { 0 => _find, 1 => _text, _ => _name }).Focus());
        }
        _mode.SelectionChanged += (_, _) => ShowMode();
        _place.SelectionChanged += (_, _) => Plan();
        _numberPlace.SelectionChanged += (_, _) => Plan();
        foreach (var box in new[] { _find, _with, _text, _name, _start }) box.TextChanged += (_, _) => Plan();

        _list = new ListBox { Height = 300, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false, ItemTemplate = LineTemplate, ItemContainerStyle = LineStyle, Padding = new Thickness(4) };
        _list.SetResourceReference(ForegroundProperty, "Brush.Text");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        var plate = new Border { Child = _list, CornerRadius = new CornerRadius(12) };
        // As solid as Finder itself: names are hard to read over glass with bright photos behind it.
        plate.Background = new SolidColorBrush(Themes.ThemeManager.IsDark ? Color.FromArgb(0xF0, 0x1C, 0x1C, 0x20) : Color.FromArgb(0xF0, 0xFC, 0xFC, 0xFD));

        var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        _rename = new Button { Content = Loc.T("Rename"), Style = (Style)Application.Current.FindResource("AccentButton"), Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = Loc.T("Cancel"), Style = (Style)Application.Current.FindResource("FlatButton"), Margin = new Thickness(8, 0, 0, 0) };
        _rename.Click += (_, _) => Rename();
        cancel.Click += (_, _) => Close();
        DockPanel.SetDock(_rename, System.Windows.Controls.Dock.Right);
        DockPanel.SetDock(cancel, System.Windows.Controls.Dock.Right);
        buttons.Children.Add(_rename);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_status);

        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
        foreach (var e in new UIElement[] { top, _fields, plate, buttons }) panel.Children.Add(e);
        panel.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
        panel.Background = Brushes.Transparent;
        Content = panel;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter) { e.Handled = true; Rename(); }
        };
        Closed += (_, _) => { if (_open == this) _open = null; };
        ShowMode();
        ReadFolders();
    }

    /// <summary>The names that are in use already, read in the background: a folder in the cloud can take a moment.</summary>
    private async void ReadFolders()
    {
        var folders = _files.Select(f => Path.GetDirectoryName(f.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _taken = await Task.Run(() =>
        {
            var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in folders) try { all.UnionWith(Directory.EnumerateFileSystemEntries(f)); } catch { }
            return all;
        });
        _read = true;
        Plan();
    }

    private void Plan()
    {
        var name = _mode.SelectedIndex switch
        {
            0 => RenamePlan.Replace(_find.Text, _with.Text),
            1 => RenamePlan.Add(_text.Text, _place.SelectedIndex == 1),
            _ => RenamePlan.Number(_name.Text, _start.Text, _numberPlace.SelectedIndex == 1),
        };
        _steps = RenamePlan.Make(_files, name, _taken);
        var ink = (Brush)FindResource("Brush.Text");
        _list.ItemsSource = _steps.Select(s => new Line
        {
            Old = s.OldName, New = s.NewName, Ink = s.Problem == RenamePlan.Problem.None ? ink : Wrong, Strength = s.Changes ? 1 : 0.45,
            Note = s.Problem switch
            {
                RenamePlan.Problem.Empty => Loc.T("no name"), RenamePlan.Problem.Invalid => Loc.T("not allowed"),
                RenamePlan.Problem.SameAsAnother => Loc.T("twice"), RenamePlan.Problem.Exists => Loc.T("taken"), _ => "",
            },
        }).ToList();
        int wrong = _steps.Count(s => s.Problem != RenamePlan.Problem.None), changed = _steps.Count(s => s.Changes);
        // The first one that is in the way is what there is to look at.
        if (wrong > 0) _list.ScrollIntoView(_list.Items[_steps.FindIndex(s => s.Problem != RenamePlan.Problem.None)]);
        Say(wrong > 0 ? Loc.F(wrong == 1 ? "{0} name can't be used" : "{0} names can't be used", wrong) : "", wrong > 0);
        _rename.IsEnabled = _read && !_busy && wrong == 0 && changed > 0;
    }

    private void Say(string text, bool wrong)
    {
        _status.Text = text;
        if (wrong) _status.Foreground = Wrong; else _status.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
    }

    private async void Rename()
    {
        if (!_rename.IsEnabled) return;
        _busy = true;
        _rename.IsEnabled = false;
        var names = _steps.Where(s => s.Changes).Select(s => (s.From, s.To)).ToList();
        try { await Renames.RunAsync(names); }
        catch (Exception ex)
        {
            // All or nothing: the files have their old names again, or it says which have not.
            _busy = false;
            if (ex is RenameFailedException) MessageBox.Show(this, Renames.Explain(ex), "Finder");
            ReadFolders();
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => Say(ex.Message, true));
            return;
        }
        Close();
        _done(names);
    }

    // ---------------------------------------------------------------- the pieces
    private static ComboBox Combo(params string[] choices)
    {
        var c = new ComboBox { Height = 34, SelectedIndex = 0, VerticalContentAlignment = VerticalAlignment.Center };
        if (Application.Current.TryFindResource("MacCombo") is Style s) c.Style = s;
        foreach (string choice in choices) c.Items.Add(Loc.T(choice));
        return c;
    }

    private static TextBox Field(string hint, out Border plate)
    {
        var box = new TextBox { FontSize = 13.5, BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 0, 10, 0) };
        box.SetResourceReference(ForegroundProperty, "Brush.Text");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Brush.Text");
        var placeholder = new TextBlock { Text = Loc.T(hint), FontSize = 13.5, Opacity = 0.45, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        box.TextChanged += (_, _) => placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var grid = new Grid();
        grid.Children.Add(box);
        grid.Children.Add(placeholder);
        plate = new Border { Child = grid, Height = 34, CornerRadius = new CornerRadius(10) };
        plate.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        return box;
    }

    private const string Xmlns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    private static readonly DataTemplate LineTemplate = (DataTemplate)XamlReader.Parse(
        $"<DataTemplate {Xmlns}><Grid Height='24'><Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='26'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
        "<TextBlock Text='{Binding Old}' FontSize='12' Opacity='0.6' TextTrimming='CharacterEllipsis' VerticalAlignment='Center'/>" +
        "<TextBlock Grid.Column='1' Text='&#xE72A;' FontFamily='{DynamicResource Font.Icons}' FontSize='9' Opacity='0.4' HorizontalAlignment='Center' VerticalAlignment='Center'/>" +
        "<TextBlock Grid.Column='2' Text='{Binding New}' FontSize='12' Foreground='{Binding Ink}' Opacity='{Binding Strength}' TextTrimming='CharacterEllipsis' VerticalAlignment='Center'/>" +
        "<TextBlock Grid.Column='3' Text='{Binding Note}' FontSize='11' Foreground='{Binding Ink}' Margin='8,0,0,0' VerticalAlignment='Center'/>" +
        "</Grid></DataTemplate>");

    private static readonly Style LineStyle = (Style)XamlReader.Parse(
        $"<Style {Xmlns} TargetType='ListBoxItem'><Setter Property='Focusable' Value='False'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>" +
        "<Border Background='Transparent' Padding='8,0'><ContentPresenter/></Border></ControlTemplate></Setter.Value></Setter></Style>");
}
