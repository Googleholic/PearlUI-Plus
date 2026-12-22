using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Widgets;

/// <summary>
/// The Claude Duet chat, always there on the desktop: claude.ai/duet itself, drawn by the Edge component every Windows 11 has. You sign in there
/// once, on Claude's own page. PearUI puts nothing into the page and reads nothing from it, and the sign-in stays in a folder of its own.
/// The strip above the page is what moves the widget and has its menu: the page keeps the mouse for itself.
/// </summary>
internal sealed class DuetWidget : WidgetContent
{
    private static string Folder => Path.Combine(Environment.GetEnvironmentVariable("PEARUI_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PearUI"), "duet");

    private readonly Grid _page = new();
    private readonly TextBlock _note = Label(13, FontWeights.Normal, "Brush.SecondaryText");
    private WebView2 _web;
    private bool _closed, _pointless;

    public override string Kind => "Duet";
    public override bool TakesTyping => true;

    public DuetWidget(string size) : base(size)
    {
        var title = Label(12.5, FontWeights.SemiBold);
        title.Text = "Claude Duet";
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.VerticalAlignment = VerticalAlignment.Center;
        var outside = new Button
        {
            Content = "\uE8A7", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12, Width = 26, Height = 24, Padding = new Thickness(0),
            ToolTip = Loc.T("Open in your browser"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
        };
        System.Windows.Automation.AutomationProperties.SetName(outside, Loc.T("Open in your browser"));
        if (Application.Current?.TryFindResource("FlatButton") is Style flat) outside.Style = flat;
        outside.Click += (_, _) => Launch.Open(DuetLinks.Home);

        var bar = new Grid { Height = 34, Background = Brushes.Transparent };
        bar.Children.Add(title);
        bar.Children.Add(outside);
        _note.TextWrapping = TextWrapping.Wrap;
        _note.TextAlignment = TextAlignment.Center;
        _note.Margin = new Thickness(28);
        _note.HorizontalAlignment = HorizontalAlignment.Center;
        _note.VerticalAlignment = VerticalAlignment.Center;
        _page.Margin = new Thickness(6, 0, 6, 8);
        _page.Children.Add(_note);

        var root = new DockPanel { Background = Brushes.Transparent };
        DockPanel.SetDock(bar, System.Windows.Controls.Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(_page);
        Root = root;
        AccessibleName = "Claude Duet";
        root.Loaded += (_, _) => { if (_web == null) Load(); };
    }

    /// <summary>Once a minute: a page that could not be opened (no internet yet at sign-in) or that stopped is tried again.</summary>
    public override void Update(DateTime now)
    {
        if (_web == null && !_pointless && Root.IsLoaded) Load();
    }

    private System.Windows.Threading.DispatcherTimer _restSoon;

    /// <summary>
    /// A page nobody sees is told so after a while: it stops drawing, as a browser tab in the background does. An answer that is still coming in
    /// goes on. Not at once: it would have to be drawn again each time a window passes over it.
    /// </summary>
    public override void Rest(bool resting)
    {
        if (_restSoon == null)
        {
            _restSoon = new() { Interval = TimeSpan.FromSeconds(20) };
            _restSoon.Tick += (_, _) => { _restSoon.Stop(); _page.Visibility = Visibility.Hidden; };
        }
        _restSoon.Stop();
        if (resting) _restSoon.Start(); else _page.Visibility = Visibility.Visible;
    }

    public override void OnClick()
    {
        if (_web == null) Load(); else _web.Focus();
    }

    private async void Load()
    {
        if (_closed) return;
        _pointless = false;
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
                // It is never given the keyboard here: that would take it from whatever you are typing in.
                if (e.IsSuccess || e.HttpStatusCode != 0) { web.Visibility = Visibility.Visible; _note.Visibility = Visibility.Collapsed; }
                else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled && web.Visibility != Visibility.Visible)
                    Root.Dispatcher.BeginInvoke(() => Fail(web, "Claude can't be reached. It is tried again every minute."));
            };
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    Root.Dispatcher.BeginInvoke(() => Fail(web, "The chat stopped. It opens again in a minute, or when you click here."));
            };
            core.Navigate(DuetLinks.Home);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            _pointless = true;
            Fail(web, "This PC doesn't have Microsoft's WebView2, which draws the chat. The button above opens Duet in your browser.");
        }
        catch (Exception ex)
        {
            ErrorLog.Note(ex);
            Fail(web, "The chat couldn't be opened. The button above opens Duet in your browser.");
        }
    }

    private static void OpenOutside(string url, bool clicked) { if (clicked && DuetLinks.MayOpenOutside(url)) Launch.Open(url); }

    private void Say(string text) { _note.Text = Loc.T(text); _note.Visibility = Visibility.Visible; }

    private void Fail(WebView2 web, string text)
    {
        if (_web != web) return;
        DropPage();
        if (!_closed) Say(text);
    }

    private void DropPage()
    {
        var web = _web;
        _web = null;
        if (web == null) return;
        _page.Children.Remove(web);
        try { web.Dispose(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    public override void Dispose() { _closed = true; _restSoon?.Stop(); DropPage(); }
}
