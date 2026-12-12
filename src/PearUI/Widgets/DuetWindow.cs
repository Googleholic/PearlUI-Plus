using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;
using Forms = System.Windows.Forms;

namespace PearUI.Widgets;

/// <summary>
/// The Claude Duet chat: claude.ai/duet itself in a small window, drawn by the Edge component every Windows 11 has. You sign in there once, on
/// Claude's own page. PearUI puts nothing into the page and reads nothing from it, and the sign-in stays in a folder of its own.
///
/// Putting it away only hides it, asleep, so it comes back where you left it; after <see cref="Forget"/> the page is closed to free its memory.
/// </summary>
internal sealed class DuetWindow : Window
{
    private const double Bar = 46;
    private static readonly TimeSpan Forget = TimeSpan.FromMinutes(5);
    private static DuetWindow _current;

    public static event Action OpenChanged;
    public static bool IsOpen => _current is { IsVisible: true, WindowState: not WindowState.Minimized };
    private static string Folder => Path.Combine(Environment.GetEnvironmentVariable("PEARUI_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PearUI"), "duet");

    private readonly DispatcherTimer _forget = new() { Interval = Forget };
    private readonly Grid _page = new();
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(32), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private WebView2 _web;
    private bool _placed;

    /// <summary>Opens the chat beside the card, brings it forward when it is behind something, or puts it away.</summary>
    public static void Toggle(Win32.RECT card)
    {
        if (_current != null && IsOpen && _current.InFront()) { _current.PutAway(); return; }
        _current ??= new DuetWindow();
        _current.Open(card);
    }

    /// <summary>Closes the chat for good (PearUI is quitting, or the widget was removed).</summary>
    public static void Stop() => _current?.Close();

    private DuetWindow()
    {
        Title = "Claude Duet";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Width, Height, MinWidth, MinHeight) = (440, 680, 340, 380);
        SetResourceReference(FontFamilyProperty, "Font.UI");
        SetResourceReference(ForegroundProperty, "Brush.Text");
        // A web page can't be drawn in a see-through window, so this one is solid.
        Background = new System.Windows.Media.SolidColorBrush(ThemeManager.IsDark ? System.Windows.Media.Color.FromRgb(0x26, 0x26, 0x24) : System.Windows.Media.Color.FromRgb(0xFA, 0xF9, 0xF5));
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });

        var title = new TextBlock { Text = "Claude Duet", FontWeight = FontWeights.SemiBold, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var buttons = new StackPanel();
        GlassChrome.AddCloseButton(buttons, PutAway);
        buttons.Margin = new Thickness(buttons.Margin.Left, (Bar - 14) / 2, buttons.Margin.Right, 0);
        var outside = new Button { Content = "\uE8A7", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13, Width = 30, Height = 28, Padding = new Thickness(0), ToolTip = Loc.T("Open in your browser"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        System.Windows.Automation.AutomationProperties.SetName(outside, Loc.T("Open in your browser"));
        outside.HorizontalAlignment = SettingsStore.Current.WindowControlsPosition != "Left" ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        if (TryFindResource("FlatButton") is Style flat) outside.Style = flat;
        outside.Click += (_, _) => { Launch.Open(DuetLinks.Home); PutAway(); };

        var bar = new Grid { Height = Bar, Background = System.Windows.Media.Brushes.Transparent };
        bar.Children.Add(title);
        bar.Children.Add(outside);
        bar.Children.Add(buttons);
        GlassChrome.EnableDrag(this, bar);
        var all = new DockPanel();
        DockPanel.SetDock(bar, System.Windows.Controls.Dock.Top);
        all.Children.Add(bar);
        _page.Margin = new Thickness(6, 0, 6, 6);   // room to take hold of the edges: the page would keep the mouse for itself
        _page.Children.Add(_note);
        all.Children.Add(_page);
        Content = all;

        _forget.Tick += (_, _) => { _forget.Stop(); if (!IsOpen) Close(); };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape && !(_web?.IsKeyboardFocusWithin ?? false)) { PutAway(); e.Handled = true; } };
        IsVisibleChanged += (_, _) => OpenChanged?.Invoke();
        Closing += (_, _) => Remember();
        Closed += (_, _) =>
        {
            _forget.Stop();
            DropPage();
            if (_current == this) _current = null;
            OpenChanged?.Invoke();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr h = new WindowInteropHelper(this).Handle;
        int round = 2, dark = ThemeManager.IsDark ? 1 : 0;
        DwmSetWindowAttribute(h, 33, ref round, 4);
        DwmSetWindowAttribute(h, 20, ref dark, 4);
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int what, ref int value, int size);

    private bool InFront() => Win32.GetForegroundWindow() == new WindowInteropHelper(this).Handle || IsActive;

    private void Open(Win32.RECT card)
    {
        _forget.Stop();
        IntPtr h = new WindowInteropHelper(this).EnsureHandle();
        if (!_placed) { Place(h, card); _placed = true; }
        if (_web?.CoreWebView2 is { } core) try { core.Resume(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (_web == null) Load(); else _web.Focus();
    }

    /// <summary>Where it was left if that is still on a display, otherwise beside the card, whichever side has the room.</summary>
    private void Place(IntPtr h, Win32.RECT card)
    {
        var saved = DuetLinks.Bounds(SettingsStore.Current.DuetBounds);
        if (saved is { } s && Forms.Screen.AllScreens.Any(x => x.WorkingArea.Contains(s.X + s.W / 2, s.Y + 20)))
        {
            Win32.SetWindowPos(h, IntPtr.Zero, s.X, s.Y, s.W, s.H, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
            return;
        }
        var screen = Forms.Screen.FromRectangle(new System.Drawing.Rectangle(card.Left, card.Top, Math.Max(card.Width, 1), Math.Max(card.Height, 1)));
        var area = screen.WorkingArea;
        double k = Win32.GetScaleForScreen(screen);
        int gap = (int)(12 * k), w = Math.Min((int)(440 * k), area.Width - 2 * gap), height = Math.Min((int)(680 * k), area.Height - 2 * gap);
        int x = card.Left - gap - w >= area.Left ? card.Left - gap - w : card.Right + gap + w <= area.Right ? card.Right + gap : area.Left + (area.Width - w) / 2;
        int y = Math.Clamp(card.Top, area.Top + gap, Math.Max(area.Top + gap, area.Bottom - gap - height));
        // Twice: crossing to a display with another scaling resizes the window on the way.
        for (int i = 0; i < 2; i++) Win32.SetWindowPos(h, IntPtr.Zero, x, y, w, height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    private void Remember()
    {
        if (!_placed || WindowState != WindowState.Normal || !Win32.GetWindowRect(new WindowInteropHelper(this).Handle, out var r)) return;
        string now = $"{r.Left},{r.Top},{r.Width},{r.Height}";
        if (SettingsStore.Current.DuetBounds == now) return;
        SettingsStore.Current.DuetBounds = now;
        SettingsStore.Save(raiseEvent: false);
    }

    private async void PutAway()
    {
        Remember();
        Hide();
        _forget.Stop();
        _forget.Start();
        try { if (_web?.CoreWebView2 is { } core) await core.TrySuspendAsync(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    private async void Load()
    {
        Say("Opening Claude Duet…");
        var web = _web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Transparent, Visibility = Visibility.Hidden };
        _page.Children.Insert(0, web);
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, Folder);
            if (_web != web) return;
            await web.EnsureCoreWebView2Async(environment);
            if (_web != web) return;
            var core = web.CoreWebView2;
            var s = core.Settings;
            // Nothing of PearUI can be reached from the page, and the page can't talk to PearUI.
            (s.AreHostObjectsAllowed, s.IsWebMessageEnabled, s.AreDevToolsEnabled, s.IsStatusBarEnabled) = (false, false, false, false);
            (s.IsPasswordAutosaveEnabled, s.IsGeneralAutofillEnabled) = (false, false);
            core.NavigationStarting += (_, e) =>
            {
                if (DuetLinks.StaysInside(e.Uri)) return;
                e.Cancel = true;
                OpenOutside(e.Uri, e.IsUserInitiated);
            };
            core.NewWindowRequested += (_, e) =>
            {
                if (DuetLinks.StaysInside(e.Uri)) return;   // a sign-in page in a small window of its own
                e.Handled = true;
                OpenOutside(e.Uri, e.IsUserInitiated);
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess) { web.Visibility = Visibility.Visible; _note.Visibility = Visibility.Collapsed; web.Focus(); }
                else if (e.WebErrorStatus is not (CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.Unknown) && web.Visibility != Visibility.Visible)
                { DropPage(); Say("Claude can't be reached. Check your internet connection, then open the chat again."); }
            };
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)) return;
                Dispatcher.BeginInvoke(() => { DropPage(); Say("The chat stopped. Close it and open it again."); });
            };
            core.Navigate(DuetLinks.Home);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            DropPage();
            Say("This PC doesn't have Microsoft's WebView2, which draws the chat. Use the button above to open Duet in your browser.");
        }
        catch (Exception ex)
        {
            ErrorLog.Note(ex);
            DropPage();
            Say("The chat couldn't be opened. Use the button above to open Duet in your browser.");
        }
    }

    private static void OpenOutside(string url, bool clicked) { if (clicked && DuetLinks.MayOpenOutside(url)) Launch.Open(url); }

    private void Say(string text) { _note.Text = Loc.T(text); _note.Visibility = Visibility.Visible; }

    private void DropPage()
    {
        var web = _web;
        _web = null;
        if (web == null) return;
        _page.Children.Remove(web);
        try { web.Dispose(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
    }
}
