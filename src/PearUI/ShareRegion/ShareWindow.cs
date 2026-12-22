using System.Drawing;
using System.Runtime.InteropServices;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Tiling;
using Forms = System.Windows.Forms;

namespace PearUI.ShareRegion;

/// <summary>
/// Share one part of a wide screen: it appears in an ordinary window, and that window is what the user chooses in the meeting app. It may lie behind
/// other windows, but not be minimised. Runs only while that window is open. UI thread.
/// </summary>
internal sealed class ShareWindow : Forms.Form
{
    private static ShareWindow _open;

    /// <summary>Choose a part and share it; when one is shared, stop.</summary>
    public static void Toggle()
    {
        if (_open != null) { _open.Close(); return; }
        Win32.GetCursorPos(out var p);
        var screen = WindowPlacing.Screens().FirstOrDefault(s => p.X >= s.Bounds.Left && p.X < s.Bounds.Right && p.Y >= s.Bounds.Top && p.Y < s.Bounds.Bottom);
        if (screen.Handle != IntPtr.Zero) SharePicker.Ask(Rect(screen.Bounds), screen.Scale, region => Begin(screen.Handle, Rect(screen.Bounds), region));
    }

    private static TileRect Rect(Win32.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    internal static ShareWindow Begin(IntPtr screen, TileRect bounds, TileRect region)
    {
        _open?.Close();
        var w = new ShareWindow(bounds, region);
        try
        {
            w._capture = new RegionCapture(screen, region with { X = region.X - bounds.X, Y = region.Y - bounds.Y }, w.Handle);
            w._capture.Ended += () => w.BeginInvoke(() => { if (w == _open) { ShortcutToast.Show("", Loc.T("Sharing stopped: the display changed."), longer: true); w.Close(); } });
        }
        catch (Exception ex)
        {
            ErrorLog.Note(ex);
            w.Dispose();
            ShortcutToast.Show("", Loc.T("This part of the screen can't be shared."), longer: true);
            return null;
        }
        _open = w;
        w.Show();
        // Behind the others: seen in the part it shows, it would be a window in a window in a window.
        Win32.SetWindowPos(w.Handle, new IntPtr(1) /*HWND_BOTTOM*/, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        WindowTracker.Instance.RegisterOwnWindow(w.Handle, Environment.ProcessPath, Loc.T("Shared Area"));   // the way to it, and to its close button, is the Dock
        ShortcutToast.Show("", Loc.F("Now choose the window “{0}” in your meeting. Close it to stop.", w.Text), longer: true);
        return w;
    }

    private readonly List<Forms.Form> _frame = new();
    private RegionCapture _capture;

    internal int Pictures => _capture?.Pictures ?? 0;

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);

    private ShareWindow(TileRect screen, TileRect region)
    {
        Text = "PearlUI+ – " + Loc.T("Shared Area");
        FormBorderStyle = Forms.FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleMode = Forms.AutoScaleMode.None;
        StartPosition = Forms.FormStartPosition.Manual;
        BackColor = Color.Black;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath); } catch { }   // Windows' own then
        SetStyle(Forms.ControlStyles.Opaque | Forms.ControlStyles.UserPaint | Forms.ControlStyles.AllPaintingInWmPaint, true);   // the graphics card fills it

        // On another screen when there is one: there it can stay in sight.
        var other = Forms.Screen.AllScreens.Where(s => s.Bounds.X != screen.X || s.Bounds.Y != screen.Y).OrderByDescending(s => (long)s.WorkingArea.Width * s.WorkingArea.Height).FirstOrDefault();
        var room = (other ?? Forms.Screen.FromPoint(new(screen.X + screen.W / 2, screen.Y + screen.H / 2))).WorkingArea;
        Location = room.Location;
        var border = SizeFromClientSize(Size.Empty);
        var fit = ShareGeometry.Fit(new(region.W, region.H), new(room.Width - border.Width, room.Height - border.Height));
        ClientSize = new(fit.W, fit.H);
        Location = new(room.X + (room.Width - Width) / 2, room.Y + (room.Height - Height) / 2);

        foreach (var line in ShareGeometry.Frame(region, screen, 3)) _frame.Add(new Line(line));
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        foreach (var line in _frame) line.Show();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (_capture != null) _capture.Idle = WindowState == Forms.FormWindowState.Minimized;
    }

    protected override void OnPaintBackground(Forms.PaintEventArgs e) { }

    protected override void OnFormClosed(Forms.FormClosedEventArgs e)
    {
        if (_open == this) _open = null;
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (IsHandleCreated) WindowTracker.Instance.UnregisterOwnWindow(Handle);
            _capture?.Dispose();
            foreach (var line in _frame) line.Dispose();
            _frame.Clear();
        }
        base.Dispose(disposing);
    }

    /// <summary>One side of the thin frame around what is shared. Not in any capture, and it never takes the focus.</summary>
    private sealed class Line : Forms.Form
    {
        public Line(TileRect at)
        {
            FormBorderStyle = Forms.FormBorderStyle.None;
            AutoScaleMode = Forms.AutoScaleMode.None;
            StartPosition = Forms.FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(0xFF, 0x3B, 0x30);
            Bounds = new(at.X, at.Y, at.W, at.H);
        }

        protected override bool ShowWithoutActivation => true;

        protected override Forms.CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x80 | 0x8;   // never active, a tool window, on top
                return p;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetWindowDisplayAffinity(Handle, 0x11 /* WDA_EXCLUDEFROMCAPTURE */);
        }
    }

    internal static IEnumerable<ShortcutAction> ShortcutActions()
    {
        yield return new() { Id = "share-region", Group = "PearUI", Title = "Share part of the screen, or stop sharing it", Run = _ => Toggle() };
    }

    internal static string MenuText => _open == null ? "Share Part of the Screen…" : "Stop Sharing Part of the Screen";
}
