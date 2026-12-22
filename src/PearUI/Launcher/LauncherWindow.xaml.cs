using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Themes;
using Forms = System.Windows.Forms;

namespace PearUI.Launcher;

/// <summary>Spotlight-style search window.</summary>
public partial class LauncherWindow : Shell.OverlayWindow
{
    private readonly ObservableCollection<SearchResult> _results = new();
    private readonly DispatcherTimer _fileDebounce = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private CancellationTokenSource _fileCts;
    private DateTime _shownAt;

    public LauncherWindow() : base(Shell.SurfaceKind.Popup, noActivate: false, liquid: true)
    {
        FallbackCornerRadius = 26;
        InitializeComponent();
        Results.ItemsSource = _results;
        FileSearch.Start();
        InstalledApps.Watch();
        // The one window is hidden and shown again: Alt+F4 must not close it, or search could not open again until PearUI restarts.
        PreviewKeyDown += (_, e) => { if (e.Key == Key.System && e.SystemKey == Key.F4) { e.Handled = true; HideLauncher(); } };
        Deactivated += (_, _) => { if ((DateTime.Now - _shownAt).TotalMilliseconds > 150) HideLauncher(); };
        _fileDebounce.Tick += async (_, _) =>
        {
            _fileDebounce.Stop();
            await SearchFilesAsync(Query.Text);
        };
    }

    public void Toggle()
    {
        if (IsVisible) HideLauncher();
        else ShowLauncher();
    }

    public void ShowLauncher()
    {
        // Center on the display holding the mouse, a fifth of the way down.
        Win32.GetCursorPos(out var p);
        var screen = Forms.Screen.FromPoint(new System.Drawing.Point(p.X, p.Y));
        double s = Win32.GetScaleForScreen(screen);
        var b = screen.Bounds;

        LookInFront();
        FileSearch.Wake();
        _shownAt = DateTime.Now;
        if (AppCatalog.Instance.Apps.Count == 0) _ = AppCatalog.Instance.LoadAsync();
        Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        int w = (int)(Width * s);
        Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, b.Left + (b.Width - w) / 2, b.Top + (int)(b.Height * 0.2), 0, 0,
            Win32.SWP_NOSIZE);
        Activate();
        Win32.SetForegroundWindow(hwnd);
        Query.Focus();
        Keyboard.Focus(Query);
        Query.SelectAll();
        if (Query.Text.Length > 0) RunSearch();
    }

    public void HideLauncher()
    {
        _fileDebounce.Stop();
        _fileCts?.Cancel();
        StopAsking();
        Hide();
    }

    private void Query_TextChanged(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RunSearch();
    }

    private void RunSearch()
    {
        string q = Query.Text;
        _fileCts?.Cancel();
        StopAsking();
        _results.Clear();
        foreach (var r in SearchProviders.Instant(q, _front)) _results.Add(r);
        LoadIcons(_results.ToList());

        _fileDebounce.Stop();
        if (SettingsStore.Current.LauncherSearchFiles && q.Trim().Length >= 2) _fileDebounce.Start();

        bool any = _results.Count > 0;
        Results.Visibility = Divider.Visibility = Footer.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (any) Results.SelectedIndex = 0;
    }

    private async Task SearchFilesAsync(string q)
    {
        _fileCts = new CancellationTokenSource();
        var ct = _fileCts.Token;
        try
        {
            await Task.Run(() => FileSearch.Find(q, ct, hits =>
            {
                var rows = hits.Select(FileRow).ToList();   // the pictures too: not on the UI thread
                Dispatcher.BeginInvoke(() => { if (!ct.IsCancellationRequested && q == Query.Text) AddFiles(rows); });
            }), ct);
        }
        catch (OperationCanceledException) { }   // more was typed
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    private static SearchResult FileRow(FileHit hit)
    {
        var (icon, kind) = FileKinds.Of(hit.Path, hit.Folder);
        return new SearchResult
        {
            Title = hit.Name, Subtitle = hit.Path, Category = kind ?? Loc.T(hit.Folder ? "Folder" : "File"), Icon = icon, RevealPath = hit.Path, Score = 5, FromFiles = true,
            Execute = () => Launch.Open(hit.Path),
        };
    }

    /// <summary>
    /// Files go after everything else, before asking Claude and searching the web. When more come a moment later the list is put in order again,
    /// unless someone is choosing among the files already: then the new ones are added below.
    /// </summary>
    private void AddFiles(List<SearchResult> files)
    {
        if (_asked != null) return;
        bool choosing = (Results.SelectedItem as SearchResult)?.FromFiles == true;
        if (!choosing) foreach (var old in _results.Where(r => r.FromFiles).ToList()) _results.Remove(old);
        int at = _results.Count;
        while (at > 0 && _results[at - 1].Score <= 2) at--;
        var there = _results.Select(r => r.RevealPath).Where(p => p != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files) if (there.Add(f.RevealPath)) _results.Insert(at++, f);
        if (Results.SelectedIndex < 0 && _results.Count > 0) Results.SelectedIndex = 0;
    }

    private static void LoadIcons(IEnumerable<SearchResult> items)
    {
        foreach (var r in items.Where(r => r.IconSource != null && r.Icon == null))
        {
            var item = r;
            ShellIcons.GetAsync(item.IconSource, ShellIcons.PixelsFor(40)).ContinueWith(t =>
            {
                if (t.Result != null) item.Icon = t.Result;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private void Query_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (AskingKey(e)) return;
        switch (e.Key)
        {
            case Key.Escape:
                if (Query.Text.Length > 0) Query.Clear(); else HideLauncher();
                e.Handled = true;
                break;
            case Key.Down:
                Move(1); e.Handled = true; break;
            case Key.Up:
                Move(-1); e.Handled = true; break;
            case Key.Tab:
                Cycle((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1); e.Handled = true; break;
            case Key.Enter:
                bool reveal = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                ExecuteSelected(reveal);
                e.Handled = true;
                break;
        }
    }

    private void Move(int delta)
    {
        if (_results.Count == 0) return;
        int i = Math.Clamp(Results.SelectedIndex + delta, 0, _results.Count - 1);
        Results.SelectedIndex = i;
        Results.ScrollIntoView(Results.SelectedItem);
    }

    /// <summary>Tab goes to the next result and wraps from the last back to the first; Shift+Tab goes the other way.</summary>
    private void Cycle(int delta)
    {
        if (_results.Count == 0) return;
        Results.SelectedIndex = ((Results.SelectedIndex < 0 ? 0 : Results.SelectedIndex) + delta + _results.Count) % _results.Count;
        Results.ScrollIntoView(Results.SelectedItem);
    }

    private void Results_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) ExecuteSelected(false);
    }

    private void ExecuteSelected(bool reveal)
    {
        if (Results.SelectedItem is not SearchResult r || MoreToDo(r)) return;
        HideLauncher();
        if (reveal && r.RevealPath != null) Launch.Reveal(r.RevealPath);
        else r.Execute?.Invoke();
        Query.Clear();
    }
}
