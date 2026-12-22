using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Themes;

namespace PearUI.Settings;

public partial class SettingsWindow : Shell.OverlayWindow
{
    public sealed class PinRow : INotifyPropertyChanged
    {
        private ImageSource _icon;
        public PinnedApp Pin { get; init; }
        public string Name => Pin.Name;
        public ImageSource Icon { get => _icon; set { _icon = value; PropertyChanged?.Invoke(this, new(nameof(Icon))); } }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    private readonly ObservableCollection<PinRow> _pins = new();
    private readonly DispatcherTimer _saveDebounce = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _loading;

    /// <summary>Frosted glass that stays readable in the light theme.</summary>
    protected override Color GlassTint => ThemeManager.ReadableGlassTint;

    public SettingsWindow() : base(Shell.SurfaceKind.Popup, noActivate: false)
    {
        InitializeComponent();
        if (Loc.Current == "he")
            SettingsPages.FlowDirection = FlowDirection.RightToLeft;
        // On a small or high-DPI screen the fixed 1060x680 is taller than the work area, and CenterScreen
        // then puts the title bar above the top edge where it can't be reached or dragged (issue #66).
        var work = SystemParameters.WorkArea;
        MaxWidth = work.Width; MaxHeight = work.Height;
        Width = Math.Min(Width, work.Width); Height = Math.Min(Height, work.Height);
        MinWidth = Math.Min(640, work.Width); MinHeight = Math.Min(420, work.Height);
        Topmost = false;          // an ordinary window, not an overlay
        ShowInTaskbar = true;
        ToolWindow = false;
        Shell.OwnAppWindow.Track(this, "PearUI Settings");   // so it can be found again from the Dock and Alt+Tab
        FallbackCornerRadius = 12;
        Shell.GlassChrome.AddCaptionButtons(CaptionButtons, this);
        Shell.GlassChrome.EnableDrag(this, TopBar);
        PreviewKeyDown += OnPageKey;
        SizeChanged += (_, _) => FitWallpaper();
        Shell.PearLogo.ApplyWindowIcon(this);
        _saveDebounce.Tick += (_, _) => { _saveDebounce.Stop(); SettingsStore.Save(); };
        VersionText.Text = "PearlUI+ " + (typeof(App).Assembly.GetName().Version?.ToString(3) ?? "");
        AccentBox.ItemsSource = ThemeManager.AccentNames.ToList();
        PinnedList.ItemsSource = _pins;

        LoadValues();
        WireEvents();
        Nav.SelectedIndex = 0;   // builds the first page: see BuildPage

        SourceInitialized += (_, _) => ApplyTitleBarTheme();
        ThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;

        AppCatalog.Instance.Loaded += OnCatalogLoaded;
        Closed += (_, _) => AppCatalog.Instance.Loaded -= OnCatalogLoaded;
        // A widget's own menu (resize, remove) or a drag changes the list while this window is open: redraw the rows.
        Widgets.WidgetHost.Instance.WidgetsChanged += OnWidgetsChanged;
        Closed += (_, _) => Widgets.WidgetHost.Instance.WidgetsChanged -= OnWidgetsChanged;
        Closed += (_, _) => { if (_saveDebounce.IsEnabled) { _saveDebounce.Stop(); SettingsStore.Save(); } };   // changed a moment ago: not lost when PearUI quits now
        Activated += (_, _) => { if (_builtPages.Contains("Desktop")) FillHiddenApps(); };   // one may have been hidden from All Apps while this window was open
    }

    private void OnThemeChanged() => Dispatcher.BeginInvoke(ApplyTitleBarTheme);
    // Deferred: the event can fire from inside a row's own handler, and the rebuild replaces that row.
    private void OnWidgetsChanged() => Dispatcher.BeginInvoke(() => { if (_builtPages.Contains("Desktop")) BuildWidgetRows(); });
    private void OnCatalogLoaded() => Dispatcher.BeginInvoke(() =>
    {
        if (_builtPages.Contains("Dock")) FillAllApps();
        if (_builtPages.Contains("Desktop")) FillHiddenApps();
    });

    private readonly HashSet<string> _builtPages = new();

    /// <summary>What a page shows besides its switches is made when the page is first opened: asking Windows about services, apps and pictures for every page made the window slow to open.</summary>
    private void BuildPage(string page)
    {
        if (!_builtPages.Add(page)) return;
        switch (page)
        {
            case "General": FillTerminalShells(); break;
            case "Desktop": ShowWallpaperInHotCorners(); BuildExplorerTweaks(); BuildWidgetRows(); FillHiddenApps(); break;
            case "Dock": FillAllApps(); ReloadPins(); break;
            case "Shortcuts": BuildTerminalCommands(); BuildShortcuts(); BuildTerminalKeys(); break;
            case "Performance": BuildServices(); break;
        }
        if (FindName("Page" + page) is System.Windows.Controls.StackPanel host)
            foreach (var (_, create) in FeaturePanels.All.Where(p => p.Page == page)) host.Children.Add(create());
    }

    private void FillAllApps() => AllApps.ItemsSource = AppCatalog.Instance.Apps.ToList();

    /// <summary>The apps hidden from All Apps, each with a button to put it back.</summary>
    private void FillHiddenApps()
    {
        HiddenAppsList.Children.Clear();
        foreach (var app in PearUI.AllApps.AllAppsWindow.HiddenApps())
        {
            var show = new Button { Content = "Show", Style = (Style)FindResource("FlatButton") };
            System.Windows.Automation.AutomationProperties.SetName(show, "Show " + app.Name);
            show.Click += (_, _) => { PearUI.AllApps.AllAppsWindow.SetHidden(app.Aumid, false); FillHiddenApps(); };
            DockPanel.SetDock(show, System.Windows.Controls.Dock.Right);
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            row.Children.Add(show);
            row.Children.Add(new TextBlock { Text = app.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            HiddenAppsList.Children.Add(row);
        }
    }

    private void ApplyTitleBarTheme()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = ThemeManager.IsDark ? 1 : 0;
        Win32.DwmSetWindowAttribute(hwnd, 20 /*DWMWA_USE_IMMERSIVE_DARK_MODE*/, ref dark, sizeof(int));
    }

    private static AppSettings S => SettingsStore.Current;

    private void EnableTransparency_Click(object sender, RoutedEventArgs e)
    {
        Backdrop.SetSystemTransparency(true);
        TransparencyWarning.Visibility = Visibility.Collapsed;
    }

    // ---------- Mac window buttons: excluded apps ----------
    private void RebuildExcludedApps()
    {
        ExcludedAppsList.Children.Clear();
        var list = S.WindowControlsExcludedApps ??= new List<string>();
        foreach (var name in list.ToList())
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var remove = new Button { Content = "Remove", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(8, 0, 0, 0) };
            Grid.SetColumn(remove, 1);
            string captured = name;
            remove.Click += (_, _) =>
            {
                S.WindowControlsExcludedApps.RemoveAll(x => string.Equals(x, captured, StringComparison.OrdinalIgnoreCase));
                RebuildExcludedApps();
                Changed();
            };
            row.Children.Add(remove);
            ExcludedAppsList.Children.Add(row);
        }
    }

    private void AddExcludedApp(string raw)
    {
        string name = Path.GetFileName((raw ?? "").Trim().Trim('"'));   // a pasted path becomes its file name
        if (string.IsNullOrWhiteSpace(name)) return;
        var list = S.WindowControlsExcludedApps ??= new List<string>();
        string stem = Path.GetFileNameWithoutExtension(name);
        bool have = list.Any(e => { var n = e?.Trim(); return !string.IsNullOrEmpty(n) && (string.Equals(n, name, StringComparison.OrdinalIgnoreCase) || string.Equals(n, stem, StringComparison.OrdinalIgnoreCase)); });
        if (!have) list.Add(name);
        ExcludeInput.Text = "";
        RebuildExcludedApps();
        Changed();
    }

    private void ExcludeAdd_Click(object sender, RoutedEventArgs e) => AddExcludedApp(ExcludeInput.Text);

    private async void ExcludeBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (await Pick.File("Choose an app to exclude", "Programs (*.exe)|*.exe") is { } file) AddExcludedApp(file);
    }

    private async void ExcludeInput_DropDownOpened(object sender, EventArgs e)
    {
        // The apps running now that have a window, as program file names. Asking every process takes a while, so not on this thread.
        var names = await Task.Run(RunningPrograms);
        string typed = ExcludeInput.Text;
        ExcludeInput.ItemsSource = names;
        ExcludeInput.Text = typed;
    }

    private static SortedSet<string> RunningPrograms()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            try { if (p.MainWindowHandle != IntPtr.Zero && p.Id != Environment.ProcessId) names.Add(p.ProcessName + ".exe"); }
            catch { }
            finally { p.Dispose(); }
        }
        return names;
    }

    private async void FillTerminalShells()
    {
        var shells = await Terminal.ShellCatalog.LookAsync();
        bool wasLoading = _loading;
        _loading = true;   // filling the list is not a choice
        TerminalShellBox.Items.Clear();
        TerminalShellBox.Items.Add(new ComboBoxItem { Content = "Automatic (Bash if installed)", Tag = "" });
        foreach (var shell in shells)
            TerminalShellBox.Items.Add(new ComboBoxItem { Content = shell.Name, Tag = shell.Id, ToolTip = shell.Exe });
        TerminalShellBox.SelectedIndex = 0;
        foreach (ComboBoxItem i in TerminalShellBox.Items) if ((i.Tag as string ?? "") == (S.TerminalShell ?? "")) TerminalShellBox.SelectedItem = i;
        _loading = wasLoading;
    }

    // ---------- File Explorer tweaks ----------
    private void BuildExplorerTweaks()
    {
        ExplorerTweaksList.Children.Clear();
        foreach (var tweak in ExplorerTweaks.All)
        {
            var t = tweak;
            AddOption(ExplorerTweaksList, t.Title, t.Description, ExplorerTweaks.IsApplied(t), out var box);
            box.Click += (_, _) => ExplorerTweaks.Set(t, box.IsChecked == true);
        }
    }

    // ---------- desktop widgets ----------
    private static string WidgetKindLabel(string kind) => kind == "Stats" ? "System Stats" : kind == "Year" ? "Year Progress" : kind == "SpeedTest" ? "Speed Test" : kind == "Duet" ? "Claude Duet" : kind; // Clock, Calendar, Battery

    /// <summary>
    /// One row per widget kind: a switch that adds it to the desktop or removes every widget of that kind, and its size.
    /// WidgetHost saves the list itself (without the settings event), so these rows never call <see cref="Changed"/>.
    /// </summary>
    private void BuildWidgetRows()
    {
        bool wasLoading = _loading;
        _loading = true;   // filling the size lists must not count as a choice
        WidgetsList.Children.Clear();
        var list = S.Widgets ?? new List<Widgets.WidgetPlacement>();
        foreach (var k in Widgets.WidgetLayout.Kinds)
        {
            string kind = k;
            string label = Loc.T(WidgetKindLabel(kind));
            var placements = list.Where(p => p.Kind == kind).ToList();
            bool has = placements.Count > 0;
            string size = has ? Widgets.WidgetLayout.NormalizeSize(placements[0].Size) : "Small";

            var box = new CheckBox { Content = label, IsChecked = has, VerticalAlignment = VerticalAlignment.Center };
            var sizeBox = new ComboBox { Style = (Style)FindResource("MacCombo"), MinWidth = 120, VerticalAlignment = VerticalAlignment.Center, IsEnabled = has };
            foreach (var option in new[] { "Small", "Medium" })
            {
                var item = new ComboBoxItem { Tag = option, Content = Loc.T(option) };
                sizeBox.Items.Add(item);
                if (option == size) sizeBox.SelectedItem = item;
            }
            System.Windows.Automation.AutomationProperties.SetName(sizeBox, Loc.F("{0} widget size", label));
            Grid.SetColumn(sizeBox, 1);

            box.Click += (_, _) =>
            {
                if (box.IsChecked == true)
                    Widgets.WidgetHost.Instance.Add(kind, (sizeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Small");
                else
                    Widgets.WidgetHost.Instance.RemoveKind(kind);
            };
            sizeBox.SelectionChanged += (_, _) =>
            {
                if (_loading || sizeBox.SelectedItem is not ComboBoxItem item) return;
                string chosen = (string)item.Tag;
                foreach (var p in (S.Widgets ?? new()).Where(p => p.Kind == kind).ToList())
                    Widgets.WidgetHost.Instance.Resize(p.Id, chosen);
            };

            var row = new Grid { Style = (Style)FindResource("Row") };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(box);
            row.Children.Add(sizeBox);
            WidgetsList.Children.Add(new Separator());
            WidgetsList.Children.Add(row);
        }
        WidgetsResetButton.IsEnabled = list.Count > 0;
        _loading = wasLoading;
    }

    // ---------- terminal commands (wg, update) ----------
    private void BuildTerminalCommands()
    {
        TerminalCommandsList.Children.Clear();
        void Row(string command, string runs, string text, bool first)
        {
            if (!first) TerminalCommandsList.Children.Add(new Separator());
            var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var cmd = new TextBlock { Text = command, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontWeight = FontWeights.SemiBold, FontSize = 12.5 };
            var what = new TextBlock { Text = runs, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 16, 0) };
            var desc = new TextBlock { Text = text, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(what, 1);
            Grid.SetColumn(desc, 2);
            grid.Children.Add(cmd);
            grid.Children.Add(what);
            grid.Children.Add(desc);
            TerminalCommandsList.Children.Add(grid);
        }

        Row("update", "Windows Update", "Install Windows updates quietly in the background (asks for administrator rights)", true);
        Row("update all", "Windows Update", "Install everything: regular and optional updates (preview updates, drivers). \"update optional\" does the same", false);
        Row("info", "PearUI", "Show a summary of this PC: system, CPU, memory, disks and more", false);
        foreach (var c in Core.TerminalCommands.WgCommands)
            Row("wg " + c.Alias, "winget " + c.WingetArgs, c.Description, false);
    }

    private void DockCapsule_Click(object sender, RoutedEventArgs e)
    {
        S.DockCornerRadius = 999;
        _loading = true; DockCornerRadius.Value = DockCornerRadius.Maximum; _loading = false;
        Changed();
    }

    private void DockCornerDefault_Click(object sender, RoutedEventArgs e)
    {
        S.DockCornerRadius = -1;
        _loading = true; DockCornerRadius.Value = 14; _loading = false;
        Changed();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        UpdateStatus.Text = "Checking…";
        UpdateStatus.Text = await App.Instance.CheckForUpdates(manual: true);
        CheckUpdatesButton.IsEnabled = true;
    }

    // ---------- optional services ----------
    private readonly List<(OptionalServices.Def Def, CheckBox Box)> _serviceBoxes = new();

    private readonly List<(Debloat.Tweak Tweak, CheckBox Box)> _tweakBoxes = new();

    private void AddOption(Panel list, string title, string desc, bool isChecked, out CheckBox box)
    {
        if (list.Children.Count > 0) list.Children.Add(new Separator());
        box = new CheckBox { Content = title, IsChecked = isChecked };
        list.Children.Add(box);
        list.Children.Add(new TextBlock { Text = desc, Style = (Style)FindResource("Hint"), Margin = new Thickness(26, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
    }

    private void BuildServices()
    {
        ServicesList.Children.Clear();
        DebloatList.Children.Clear();
        _serviceBoxes.Clear();
        _tweakBoxes.Clear();
        foreach (var d in OptionalServices.All)
        {
            if (!OptionalServices.Exists(d.Name)) continue;
            AddOption(ServicesList, d.Title, d.Description, OptionalServices.IsDisabled(d.Name), out var box);
            _serviceBoxes.Add((d, box));
        }
        foreach (var t in Debloat.All)
        {
            if (!Debloat.IsRelevant(t)) continue;
            AddOption(DebloatList, t.Title, t.Description, Debloat.IsApplied(t), out var box);
            _tweakBoxes.Add((t, box));
        }
    }

    private void ApplyServices_Click(object sender, RoutedEventArgs e)
    {
        var changes = _serviceBoxes
            .Where(x => (x.Box.IsChecked == true) != OptionalServices.IsDisabled(x.Def.Name))
            .Select(x => (x.Def.Name, x.Box.IsChecked == true)).ToList();
        var tweaks = _tweakBoxes
            .Where(x => (x.Box.IsChecked == true) != Debloat.IsApplied(x.Tweak))
            .Select(x => (x.Tweak, Apply: x.Box.IsChecked == true)).ToList();
        if (changes.Count == 0 && tweaks.Count == 0) { ServicesStatus.Text = "Nothing to change."; return; }

        // Current-user registry changes need no permission; the rest goes to one elevated helper.
        foreach (var (t, apply) in tweaks) Debloat.ApplyUserPart(t, apply);
        var admin = tweaks.Where(x => x.Tweak.NeedsAdmin).Select(x => (x.Tweak.Id, x.Apply)).ToList();
        if (changes.Count == 0 && admin.Count == 0) { BuildServices(); ServicesStatus.Text = "Done."; return; }

        ServicesStatus.Text = "Waiting for administrator permission…";
        ApplyServices.IsEnabled = false;
        Task.Run(() => OptionalServices.ApplyElevated(changes, admin)).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            ApplyServices.IsEnabled = true;
            BuildServices();
            ServicesStatus.Text = t.Result ? "Done. Some changes need a restart or sign-out." : "Cancelled. Administrator changes were not applied.";
        }));
    }

    private Shell.WallpaperPicker _wallpaperPicker;

    /// <summary>The wallpaper grid takes all the height the window has left.</summary>
    private void FitWallpaper()
    {
        if (_wallpaperPicker != null) _wallpaperPicker.ScrollHeight = ActualHeight - 330;
    }

    /// <summary>Up and Down (and Page Up / Page Down) scroll the page, unless the focused control needs the arrows itself.</summary>
    private void OnPageKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down or Key.PageUp or Key.PageDown)) return;
        var focused = Keyboard.FocusedElement as DependencyObject;
        if (focused is ComboBox or TextBox or Slider or PasswordBox or ComboBoxItem) return;
        if (focused is ListBoxItem && !Nav.IsKeyboardFocusWithin) return;   // the pinned apps list uses the arrows to choose
        int direction = e.Key is Key.Up or Key.PageUp ? -1 : 1;
        bool page = e.Key is Key.PageUp or Key.PageDown;
        if (PageWallpaper.Visibility == Visibility.Visible && _wallpaperPicker != null)
        {
            _wallpaperPicker.ScrollBy(direction, page);   // the wallpaper grid scrolls inside the page
            e.Handled = true;
            return;
        }
        double step = e.Key is Key.PageUp or Key.PageDown ? PageScroll.ViewportHeight * 0.9 : 64;
        if (e.Key is Key.Up or Key.PageUp) step = -step;
        Wheel.Scroll(PageScroll, step);
        e.Handled = true;
    }

    /// <summary>The hot corners picture is your own desktop wallpaper, like a small screen.</summary>
    private void ShowWallpaperInHotCorners()
    {
        var image = Shell.DesktopWallpaper.Load(480);
        if (image != null) HotScreen.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        else HotScreen.SetResourceReference(Border.BackgroundProperty, "Brush.Accent");
    }

    /// <summary>Switches to the page with this tag ("General", "Desktop"...); an unknown tag leaves the page as it is.</summary>
    public void ShowPage(string tag)
    {
        foreach (var item in Nav.Items.OfType<ListBoxItem>())
            if (item.Tag as string == tag) { Nav.SelectedItem = item; return; }
    }

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        string tag = (Nav.SelectedItem as ListBoxItem)?.Tag as string ?? "General";
        BuildPage(tag);
        foreach (var (name, page) in new (string, FrameworkElement)[]
                 {
                     ("General", PageGeneral), ("MenuBar", PageMenuBar), ("Dock", PageDock), ("Desktop", PageDesktop), ("Wallpaper", PageWallpaper),
                     ("Launcher", PageLauncher), ("Shortcuts", PageShortcuts), ("Performance", PagePerformance), ("Support", PageSupport), ("About", PageAbout),
                 })
            page.Visibility = name == tag ? Visibility.Visible : Visibility.Collapsed;
        Wheel.To(PageScroll, 0);   // all pages share one scroller, which would keep the place of the last one
        if (tag == "Wallpaper" && WallpaperHost.Child == null)
        {
            WallpaperHost.Child = _wallpaperPicker = new Shell.WallpaperPicker(420);
            FitWallpaper();
        }
        if (tag == "Support") _ = LoadSupportAsync();
        if (tag == "About") _ = LoadOtherAppsAsync();
    }

    // ---------- about ----------
    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SettingsStore.Folder);
        Launch.Open(SettingsStore.Folder);
    }

    private void Tour_Click(object sender, RoutedEventArgs e) => App.Instance.ShowOnboarding();
    private void LanguageRestart_Click(object sender, RoutedEventArgs e) => App.Instance.Restart();

    private void MacIconsKey_Click(object sender, RoutedEventArgs e) => Launch.Open(MacIcons.SiteUrl);

    private void MacIconsReset_Click(object sender, RoutedEventArgs e)
    {
        S.IconStyle = IconStyles.Original;
        S.IconStyleOverrides = new();
        S.MacIconOverrides = new();
        _loading = true;
        foreach (ComboBoxItem i in IconStyleBox.Items) if ((string)i.Tag == IconStyles.Original) IconStyleBox.SelectedItem = i;
        _loading = false;
        IconStyleStatus.Text = "";
        Native.ShellIcons.InvalidateAll();
        SettingsStore.Save(raiseEvent: false);
        MacIcons.RaiseChanged();
    }

    /// <summary>Dock icons are read again so a changed pick (or turning the feature off) shows at once.</summary>
    private void RefreshMacIcons()
    {
        foreach (var k in (S.MacIconOverrides ?? new()).Keys.ToList()) Native.ShellIcons.Invalidate(k);
        Changed();
        MacIcons.RaiseChanged();
    }

    private void Privacy_Click(object sender, RoutedEventArgs e) => Launch.Open(ForkVersion.RepoUrl + "/blob/main/PRIVACY.md");

    private void Quit_Click(object sender, RoutedEventArgs e) => App.Instance.Quit();
}
