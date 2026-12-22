using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using PearUI.Native;
using PearUI.Tiling;
using Forms = System.Windows.Forms;

namespace PearUI.Shell;

/// <summary>A small dialog on glass: its title at the top, no title bar, moved by dragging it anywhere. The window layout name and the rules use it.</summary>
internal abstract class GlassDialog : OverlayWindow
{
    protected readonly StackPanel Panel = new() { Margin = new Thickness(20, 18, 20, 18) };

    protected GlassDialog(string name, string title, double width) : base(SurfaceKind.Popup, noActivate: false, liquid: true)
    {
        Title = name;
        Width = width;
        SizeToContent = SizeToContent.Height;
        FallbackCornerRadius = 22;
        Panel.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        Content = Panel;
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };   // throws when the button went up meanwhile
    }

    /// <summary>In the middle of the window it was opened from, and tied to it; without one, in the middle of the display the pointer is on.</summary>
    public void ShowOver(Window from)
    {
        if (from is not { IsVisible: true } || from.WindowState == WindowState.Minimized) from = null;
        Topmost = from?.Topmost ?? true;   // over an ordinary window it is an ordinary window too, so Windows' file window isn't hidden behind it
        if (from != null) Owner = from;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var screen = from != null ? Forms.Screen.FromHandle(new WindowInteropHelper(from).Handle) : Forms.Screen.FromPoint(Forms.Cursor.Position);
        var room = Rect(screen.WorkingArea);
        var over = from != null ? Rect(Win32.GetFrameBounds(new WindowInteropHelper(from).Handle)) : room;
        double scale = Win32.GetScaleForScreen(screen);   // of the display it goes to, which can differ from the one it opened on
        Show();
        UpdateLayout();
        MoveTo(DialogSpot.Centre(over, new((int)(ActualWidth * scale), (int)(ActualHeight * scale)), room));
        // It grows downwards when something is added to it.
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!IsVisible || !Win32.GetWindowRect(Handle, out var r)) return;
            var (now, inside) = (Rect(r), DialogSpot.Inside(Rect(r), Rect(Forms.Screen.FromHandle(Handle).WorkingArea)));
            if (now != inside) MoveTo(inside);
        });
        Activate();
        Win32.ActivateWindow(Handle);
    }

    private void MoveTo(TileRect r) => Win32.SetWindowPos(Handle, IntPtr.Zero, r.X, r.Y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);

    private static TileRect Rect(System.Drawing.Rectangle r) => new(r.X, r.Y, r.Width, r.Height);
    private static TileRect Rect(Win32.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
}
