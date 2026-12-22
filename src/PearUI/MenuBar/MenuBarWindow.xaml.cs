using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;
using Forms = System.Windows.Forms;
using K = PearUI.Shell.Keys;

namespace PearUI.MenuBar;

/// <summary>The top menu bar (one per display).</summary>
public partial class MenuBarWindow : OverlayWindow
{
    public const double BarHeight = 28;

    private readonly Forms.Screen _screen;
    private AppBar _appBar;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _statusTimer;
    private GlassMenu _openMenu;
    private Button _openButton;
    private IntPtr _menuTarget;
    private readonly List<Button> _titleButtons = new();

    public Forms.Screen Screen => _screen;

    public MenuBarWindow(Forms.Screen screen) : base(ClearBar.Kind, noActivate: true)
    {
        _screen = screen;
        InitializeComponent();
        Height = BarHeight;
        ClearBar.Attach(this, screen);
        LogoPath.Data = PearLogo.CreateGeometry();

        _clockTimer = new DispatcherTimer();
        _clockTimer.Tick += (_, _) => { if (IsVisible) UpdateClock(); else _clockTimer.Stop(); };
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _statusTimer.Tick += (_, _) => { if (IsVisible) UpdateStatus(); };
        // Nothing is read while the bar is away (a game, auto-hide); it is brought up to date as it comes back.
        IsVisibleChanged += (_, _) => { if (IsVisible && IsLoaded) { UpdateClock(); UpdateStatus(); } };
        // Checked several times a second, whether or not auto-hide is on: a bar left over a game for a moment makes it give up full screen.
        FullScreenWatch.Add(QuickFullScreenCheck);
        GameDetector.AboutToActivate += OnGameAboutToActivate;

        BuildMenuTitles();
        InitStatusItems();
        InitTitleBarDrag();
        LogoButton.MouseEnter += Title_MouseEnter;
        AppNameButton.MouseEnter += Title_MouseEnter;
        SizeChanged += (_, _) => { FitMedia(); PlaceClock(SettingsStore.Current); };
        RightPanel.SizeChanged += (_, _) => PlaceClockSoon();
        ClockText.SizeChanged += (_, _) => PlaceClockSoon();
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private Win32.RECT MonitorRect => new(_screen.Bounds.Left, _screen.Bounds.Top, _screen.Bounds.Right, _screen.Bounds.Bottom);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _appBar = new AppBar(this, Win32.ABE_TOP, () => MonitorRect,
            () => (int)Math.Ceiling(BarHeight * Win32.GetScaleForScreen(_screen)));
        _appBar.FullScreenChanged += _ => CheckFullScreen();
        if (SettingsStore.Current.MenuBarAutoHide)
        {
            // Auto-hide: don't reserve screen space, and place the window through the slide position below.
            _appBar.ReserveSpace = false;
            _appBar.PositionWindow = rc => Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, rc.Left,
                rc.Top - (int)Math.Round(rc.Height * (1 - _slide)), rc.Width, rc.Height, Win32.SWP_NOACTIVATE);
            _slide = 1;
            _edgeTimer.Tick += (_, _) => EdgeTick();
            _edgeTimer.Start();
            PointerWatch.Start(WakeEdge);
        }
        _appBar.Attach();
        ClipboardHistory.Instance.Start();

        WindowTracker.Instance.ForegroundChanged += OnForegroundChanged;
        SettingsStore.Changed += OnClockSettings;
        OnForegroundChanged();
        StatusFeed.Start();
        UpdateClock();
        UpdateStatus();
        _statusTimer.Interval = Efficiency.Interval(Poll.MenuBarStatus);
        _statusTimer.Start();
        Efficiency.Changed += OnEfficiencyChanged;
        SystemStatus.MediaChanged += OnMediaChanged;
        SoundWatch.Changed += OnSoundChanged;
        SoundWatch.Start();
        _ = SystemStatus.InitMediaAsync();
        BackgroundAppService.Instance.Changed += OnBackgroundChanged;
        BackgroundAppService.PinsChanged += RebuildPinnedApps;
        BackgroundAppService.Instance.Start();
    }

    private void OnEfficiencyChanged() => _statusTimer.Interval = Efficiency.Interval(Poll.MenuBarStatus);

    private void OnClosed(object sender, EventArgs e)
    {
        Efficiency.Changed -= OnEfficiencyChanged;
        WindowTracker.Instance.ForegroundChanged -= OnForegroundChanged;
        SettingsStore.Changed -= OnClockSettings;
        _clockTimer.Stop();
        _statusTimer.Stop();
        FullScreenWatch.Remove(QuickFullScreenCheck);
        _inputTimer.Stop();
        _dragTimer.Stop();
        _preview?.Close();
        GameDetector.AboutToActivate -= OnGameAboutToActivate;
        _edgeTimer.Stop();
        PointerWatch.Stop(WakeEdge);
        CompositionTarget.Rendering -= OnSlideFrame;
        SystemStatus.MediaChanged -= OnMediaChanged;
        SoundWatch.Changed -= OnSoundChanged;
        BackgroundAppService.Instance.Changed -= OnBackgroundChanged;
        BackgroundAppService.PinsChanged -= RebuildPinnedApps;
        ItemsChanged -= ApplyItemLayout;
        _appBar?.Dispose();
    }

    // ===================== foreground app =====================
    private (IntPtr Window, string App) _frontSeen = (-1, null);

    private void OnForegroundChanged()
    {
        var app = WindowTracker.Instance.ForegroundApp;
        // The title of the window in front raises this too, and some change theirs all the time: nothing here depends on it.
        var front = (WindowTracker.Instance.ForegroundWindow, app?.Key);
        if (front == _frontSeen) return;
        _frontSeen = front;
        ReassertOnTop();
        AppNameText.Text = app?.Name ?? Loc.T("Desktop");
        if (InputButton.Visibility == Visibility.Visible) { InputSource.SnapshotTsf(forceRefresh: true); RefreshInputSource(); }
        MenuTitles.Visibility = app != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateMenuProfile(app);   // a browser, File Explorer or VS Code get menus that suit them
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(FitMedia));
    }

    // ===================== status item clicks =====================
    private void Clock_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(ClockButton, () => new CalendarPopup());
    private void Battery_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(BatteryButton, () => new BatteryPopup());
    private async void Wifi_Click(object sender, RoutedEventArgs e) => await ShowWifiAsync();

    private async Task ShowWifiAsync()
    {
        _popup?.CloseMenu();
        var p = AnchorPoint(WifiButton);
        await NetworkMenus.ShowWifiMenuAsync((int)p.X - 2, (int)p.Y + 2);
    }

    private async void Bluetooth_Click(object sender, RoutedEventArgs e)
    {
        _popup?.CloseMenu();
        var p = AnchorPoint(BluetoothButton);
        await NetworkMenus.ShowBluetoothMenuAsync((int)p.X - 2, (int)p.Y + 2);
    }

    private void Volume_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(VolumeButton, () => new VolumePopup());
    private void Mic_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(MicButton, () => new PrivacyPopup("microphone"));
    private void Camera_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(CameraButton, () => new PrivacyPopup("webcam"));

    private void Disks_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(DisksButton, () => new DisksPopup());
    private void Brightness_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(BrightnessButton, () => new BrightnessPopup());
    private void Notifications_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(NotificationsButton, () => new NotificationsPopup());

    private void Search_Click(object sender, RoutedEventArgs e) => App.Instance.ToggleLauncher();
    private void ControlCenter_Click(object sender, RoutedEventArgs e) => App.Instance.ToggleControlCenter(_screen);

    private BarPopup _popup;
    private Button _popupOwner;

    private void ToggleBarPopup(Button owner, Func<BarPopup> create)
    {
        if (_popup != null)
        {
            bool same = _popupOwner == owner;
            _popup.CloseMenu();
            if (same) return;
        }
        if (_openMenu != null) _openMenu.CloseMenu();

        var popup = create();
        popup.PopupClosed += () =>
        {
            owner.Tag = null;
            TurnArrow(owner, false);
            if (_popup == popup) { _popup = null; _popupOwner = null; }
            StatusFeed.Forget();   // it may just have changed the sound or the microphone
            UpdateStatus();
        };
        owner.Tag = "Open";
        TurnArrow(owner, true);
        _popup = popup;
        _popupOwner = owner;
        var pt = AnchorPoint(owner);
        // A clock in the middle of the bar opens its calendar centred under it; anywhere else a popup starts at its button's left edge.
        if (owner == ClockButton && CenterHost.Child == ClockButton && PresentationSource.FromVisual(owner) != null)
        {
            var middle = owner.PointToScreen(new Point(owner.ActualWidth / 2, 0));
            popup.ShowAt((int)middle.X, (int)pt.Y + 4, centered: true);
        }
        else popup.ShowAt((int)pt.X - 2, (int)pt.Y + 4);
    }

    /// <summary>The background-apps arrow turns to point down while its popup is open, and back up when it closes.</summary>
    private void TurnArrow(Button owner, bool open)
    {
        if (owner != BackgroundButton) return;
        var anim = new System.Windows.Media.Animation.DoubleAnimation(open ? 180 : 0, TimeSpan.FromMilliseconds(220))
        { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
        BackgroundArrowRotate.BeginAnimation(RotateTransform.AngleProperty, anim);
    }

    // ---------- background apps: the arrow button opens the flyout; its tooltip shows how many there are ----------
    private void OnBackgroundChanged() => Dispatcher.BeginInvoke(() =>
    {
        int n = BackgroundAppService.Instance.Apps.Count;
        BackgroundButton.ToolTip = n == 0 ? Loc.T("Background apps") : Loc.F("Background apps ({0})", n);
        RebuildPinnedApps();
    });

    // ---------- background apps pinned to the bar: an icon each, shown while the app is running ----------
    private string _pinnedSignature;

    private void RebuildPinnedApps()
    {
        var pins = SettingsStore.Current.PinnedBackgroundApps ?? new();
        var shown = pins.Select(k => BackgroundAppService.Instance.Apps.FirstOrDefault(a => string.Equals(BackgroundAppService.KeyOf(a), k, StringComparison.OrdinalIgnoreCase)))
            .Where(a => a != null).ToList();
        string sig = string.Join("|", shown.Select(BackgroundAppService.KeyOf));
        if (sig == _pinnedSignature) return;     // nothing changed: leave the icons alone
        _pinnedSignature = sig;

        PinnedAppsPanel.Children.Clear();
        foreach (var app in shown)
        {
            var icon = new Image { Width = 16, Height = 16 };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            ShellIcons.LoadInto(icon, app.Target != null ? AppCatalog.Instance.IconFor(app.Target) ?? app.IconSource : app.IconSource, 48);
            var button = new Button { Style = (Style)FindResource("BarButton"), Content = icon, ToolTip = app.Name };
            var entry = app;
            button.Click += (_, _) => BackgroundAppManager.Open(entry);
            button.PreviewMouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                OpenMenu(button, Menu(
                    Item("Open", () => BackgroundAppManager.Open(entry)),
                    Item("Quit", () => { _ = Task.Run(() => BackgroundAppManager.Quit(entry)).ContinueWith(_ => BackgroundAppService.Instance.RefreshNow()); }),
                    null,
                    Item("Move Left", () => BackgroundAppService.MovePinned(entry, -1)),
                    Item("Move Right", () => BackgroundAppService.MovePinned(entry, 1)),
                    null,
                    Item("Unpin from Menu Bar", () => BackgroundAppService.SetPinned(entry, false))));
            };
            PinnedAppsPanel.Children.Add(button);
        }
    }

    private void Background_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(BackgroundButton, () => new BackgroundAppsPopup());

    private void Media_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(MediaButton, () => new MediaPopup());

    private void Clipboard_Click(object sender, RoutedEventArgs e)
    {
        var target = WindowTracker.Instance.ForegroundWindow; // where "paste" should go
        ToggleBarPopup(ClipboardButton, () => new ClipboardPopup(target));
    }

    private void Volume_Wheel(object sender, MouseWheelEventArgs e)
    {
        float v = AudioVolume.GetVolume();
        if (v < 0) return;
        AudioVolume.SetVolume(v + (e.Delta > 0 ? 0.05f : -0.05f));
        StatusFeed.Forget();
        UpdateStatus();
    }
}
