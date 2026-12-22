using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;

namespace PearUI.Dock;

/// <summary>What a click on an item does, and the menu of each.</summary>
public partial class DockWindow
{
    // ===================== actions =====================
    /// <summary>The File Explorer icon is Finder while Win+E opens Finder (Settings → General).</summary>
    private static string DisplayName(PinnedApp pin) =>
        SettingsStore.Current.FinderOnWinE && pin.Target != null && string.Equals(System.IO.Path.GetFileName(pin.Target), "explorer.exe", StringComparison.OrdinalIgnoreCase)
            ? "Finder" : pin.Name;

    private void Activate(Item it)
    {
        ClosePreview();
        switch (it.Kind)
        {
            case Kind.Downloads:
            case Kind.Folder: ToggleStack(it); return;
            case Kind.Window: PearUI.WindowControls.WindowAnimator.Restore(it.Window, activate: true); return;
            case Kind.Trash: PearUI.Finder.FinderWindow.OpenTrash(); return;
            case Kind.AllApps: App.Instance.ToggleAllApps(); return;
            case Kind.MissionControl: Shell.Features.MissionControl(); return;
        }

        // The File Explorer icon opens Finder while Win+E does (Settings → General).
        if (SettingsStore.Current.FinderOnWinE && it.Pin?.Target is { } pinTarget && string.Equals(System.IO.Path.GetFileName(pinTarget), "explorer.exe", StringComparison.OrdinalIgnoreCase))
        {
            PearUI.Finder.FinderWindow.DockClick();
            return;
        }

        var run = it.Running;
        if (run != null && run.Windows.Count > 0)
        {
            var fg = WindowTracker.Instance.ForegroundApp;
            bool isActive = fg != null && fg.Key == run.Key && !Win32.IsIconic(run.Windows[0].Hwnd);
            if (!isActive && run.Windows.Count > 1) ShowPreview(it);
            else if (!isActive)
            {
                // Bring every window of the app forward (like macOS), most recent on top; minimised ones open out of the icon.
                PearUI.WindowControls.WindowAnimator.ShowApp(run);
            }
            else if (run.Windows.Count > 1) ShowPreview(it); // pick a window
            else PearUI.WindowControls.WindowAnimator.Minimize(run.Windows[0].Hwnd);
            return;
        }
        LaunchNew(it);
    }

    private void LaunchNew(Item it)
    {
        string target = it.Pin?.Target ?? it.Running?.IconSource;
        if (target == null) return;
        // An app that closed to the tray is still running with no window to show: click its tray icon instead of starting it again.
        string exe = it.Pin?.ExePath ?? AppCatalog.ResolveAppsFolderPath(target);
        if (exe != null && TrayActivator.RestoreOrFallback(exe, () => Launch.Open(target))) { Bounce(it); return; }
        Launch.Open(target);
        Bounce(it);
    }

    private void Bounce(Item it)
    {
        double h = IconSize * 0.5;
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(720), RepeatBehavior = new RepeatBehavior(2) };
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(-h, KeyTime.FromPercent(0.45), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.9), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        it.View.Bounce.BeginAnimation(TranslateTransform.YProperty, a);
    }

    private void ShowItemMenu(Item it, FrameworkElement anchor, bool windowsOnly = false)
    {
        ClosePreview();
        var m = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };

        MenuItem Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (action != null) mi.Click += (_, _) => action();
            m.Items.Add(mi);
            return mi;
        }

        switch (it.Kind)
        {
            case Kind.Trash:
                Add("Open", () => PearUI.Finder.FinderWindow.OpenTrash());
                m.Items.Add(new Separator());
                Add("Empty Recycle Bin", () =>
                {
                    EmptyTrash();
                }, _trashFull != false);
                IconStyles.AddMenuItems(m.Items, "Recycle Bin", null, IconStyles.BinSource);
                break;

            case Kind.AllApps:
                Add("Open", () => App.Instance.ToggleAllApps());
                m.Items.Add(new Separator());
                Add("Remove from Dock", () => { S.DockShowAllApps = false; SettingsStore.Save(); });
                IconStyles.AddMenuItems(m.Items, "All Apps", null, IconStyles.AllAppsKey);
                break;

            case Kind.MissionControl:
                Add("Open", () => Shell.Features.MissionControl());
                m.Items.Add(new Separator());
                Add("Remove from Dock", () => { S.DockShowMissionControl = false; SettingsStore.Save(); });
                break;

            case Kind.Downloads:
                Add("Open", () => PearUI.Finder.FinderWindow.OpenFolder(DownloadsPath));
                foreach (var f in RecentDownloads())
                {
                    if (m.Items.Count == 1) m.Items.Add(new Separator());
                    string path = f;
                    Add(System.IO.Path.GetFileName(path), () => Launch.Open(path));
                }
                m.Items.Add(new Separator());
                Add("Add Folder to Dock…", () => Dispatcher.BeginInvoke(() => AddFolder()));   // after the menu has gone
                IconStyles.AddMenuItems(m.Items, "Downloads", null, IconStyles.DownloadsSource);
                break;

            case Kind.Folder:
                AddFolderMenu(it, m);
                break;

            case Kind.Window:
                Add("Open", () => PearUI.WindowControls.WindowAnimator.Restore(it.Window, activate: true));
                Add("Close", () => WindowTracker.Close(it.Window));
                break;

            default:
                var run = it.Running;
                if (run != null)
                {
                    foreach (var w in run.Windows.Take(12))
                    {
                        var hwnd = w.Hwnd;
                        string title = string.IsNullOrWhiteSpace(w.Title) ? it.Name : w.Title;
                        if (title.Length > 60) title = title[..57] + "…";
                        var mi = Add(title, () =>
                        {
                            if (Win32.IsIconic(hwnd)) PearUI.WindowControls.WindowAnimator.Restore(hwnd, activate: true);
                            else Win32.ActivateWindow(hwnd);
                        });
                        if (hwnd == WindowTracker.Instance.ForegroundWindow) mi.IsChecked = true;
                    }
                    if (windowsOnly)
                    {
                        m.Items.Add(new Separator());
                        Add("Show All Windows", () =>
                        {
                            PearUI.WindowControls.WindowAnimator.ShowApp(run);
                        });
                        break;
                    }
                    m.Items.Add(new Separator());
                }

                bool pinned = it.Pin != null;
                Add(pinned ? "Remove from Dock" : "Keep in Dock", () =>
                {
                    if (pinned) App.Instance.Unpin(it.Pin);
                    else if (run != null) App.Instance.PinApp(run);
                });
                string exe = run?.ExePath ?? it.Pin?.ExePath;
                if (exe != null) Add(Launch.RevealLabel, () => Launch.Reveal(exe));
                m.Items.Add(new Separator());
                Add(run != null ? "New Window" : "Open", () => LaunchNew(it));
                string adminExe = Launch.AdminExe(exe);
                if (adminExe != null) Add("Run as Administrator", () => Launch.RunAsAdmin(adminExe));
                if (run != null)
                {
                    Add("Hide", () => { foreach (var w in run.Windows) PearUI.WindowControls.WindowAnimator.Minimize(w.Hwnd); });
                    Add("Quit", () => WindowTracker.QuitApp(run));
                    Add("Force Quit", () => WindowTracker.ForceQuitApp(run));
                }
                string iconSrc = !string.IsNullOrEmpty(it.IconSource) ? AppCatalog.Instance.IconFor(it.IconSource) : exe;
                if (!string.IsNullOrEmpty(iconSrc))
                    IconStyles.AddMenuItems(m.Items, it.Name, exe, iconSrc);
                break;
        }

        _menuOpen = true;
        NameTip.Visibility = Visibility.Collapsed;

        // The Dock never takes focus, so Windows doesn't tell the menu about clicks elsewhere. Watch the mouse buttons
        // ourselves: any click outside the menu closes it, and the click still goes through to whatever was clicked.
        var outsideWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        bool wasDown = true; // the right-click that opened the menu may still be held
        outsideWatch.Tick += (_, _) =>
        {
            bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;
            if (down && !wasDown && !CursorOverMenu(m)) m.IsOpen = false;
            wasDown = down;
        };
        outsideWatch.Start();

        m.Closed += (_, _) =>
        {
            outsideWatch.Stop();
            _menuOpen = false;
            _mouseInside = false;
            HoverZone.Fill = null;
            _lastInside = DateTime.UtcNow;
            StartRendering(0.5);
        };
        m.IsOpen = true;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    /// <summary>True when the mouse pointer is over the (separate) popup window of an open context menu.</summary>
    private static bool CursorOverMenu(ContextMenu menu)
    {
        try
        {
            if (PresentationSource.FromVisual(menu) is not System.Windows.Interop.HwndSource src) return false;
            if (!Win32.GetWindowRect(src.Handle, out var r) || !Win32.GetCursorPos(out var p)) return false;
            return p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
        }
        catch { return false; }
    }

    private static IEnumerable<string> RecentDownloads()
    {
        try
        {
            return new DirectoryInfo(DownloadsPath).EnumerateFileSystemInfos()
                .Where(f => !f.Attributes.HasFlag(FileAttributes.Hidden))
                .OrderByDescending(f => f.LastWriteTime).Take(8).Select(f => f.FullName).ToList();
        }
        catch { return Array.Empty<string>(); }
    }
}
