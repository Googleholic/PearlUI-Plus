using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using Forms = System.Windows.Forms;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>A Dock on every monitor, like the menu bar. Off: only on the main one.</summary>
        public bool DockAllDisplays { get; set; } = true;
    }
}

namespace PearUI.Dock
{
    /// <summary>
    /// One Dock per monitor, all with the same items. Each looks after its own monitor (hiding, full screen, scale, previews); what is the
    /// same for all of them (the timers, the badges, the Recycle Bin, where windows are) is done once here.
    /// </summary>
    public partial class DockWindow
    {
        private static readonly List<DockWindow> Docks = new();   // the main monitor's first

        /// <summary>Opens the Docks afresh: at start-up, after a setting changed, and when a monitor came, went or moved.</summary>
        public static void OpenAll()
        {
            CloseAll();
            foreach (var screen in Forms.Screen.AllScreens.Where(s => s.Primary || S.DockAllDisplays).OrderByDescending(s => s.Primary))
            {
                var dock = new DockWindow(screen);
                Docks.Add(dock);
                dock.ShowDock();
            }
        }

        public static void CloseAll()
        {
            foreach (var dock in Docks.ToArray()) dock.Close();
        }

        /// <summary>Pins, folders or running apps changed: every Dock shows them.</summary>
        public static void RefreshAll()
        {
            foreach (var dock in Docks.ToArray()) dock.RebuildItems();
        }

        private void RefreshOthers()
        {
            foreach (var dock in Docks.ToArray()) if (dock != this) dock.RebuildItems();
        }

        /// <summary>The Dock on the monitor a window is on (or was, when it is minimised); the main one if that monitor has none. Null without a Dock.</summary>
        public static DockWindow For(IntPtr hwnd)
        {
            if (Docks.Count < 2) return Docks.FirstOrDefault();
            var m = Win32.GetMonitorInfoFor(hwnd).rcMonitor;
            return Docks.FirstOrDefault(d => d._screen.Bounds.Left == m.Left && d._screen.Bounds.Top == m.Top) ?? Docks[0];
        }

        // ===================== shared timers =====================
        private static DispatcherTimer _slowTimer;
        private static bool _skip;

        private static void StartTimers()
        {
            if (_slowTimer == null)
            {
                _slowTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                _slowTimer.Tick += (_, _) => { foreach (var dock in Docks.ToArray()) dock.SlowTick(); };
            }
            FullScreenWatch.Add(QuickTick);
            _slowTimer.Start();
            WatchTrash();
        }

        /// <summary>With every check for full-screen apps. The rest (auto-hide, previews) goes half as often in Efficiency mode.</summary>
        private static void QuickTick()
        {
            Frames.Clear();
            _skip = Efficiency.Active && !_skip;
            foreach (var dock in Docks.ToArray()) if (_skip) dock.CheckFullScreen(); else dock.EdgeTick();
        }

        /// <summary>A Dock closed: with the last one, the shared work stops.</summary>
        private void Leave()
        {
            Docks.Remove(this);
            if (Docks.Count > 0) return;
            FullScreenWatch.Remove(QuickTick);
            _slowTimer?.Stop();
            UnwatchTrash();
            Pictures.Clear();
        }

        private static readonly Dictionary<IntPtr, Win32.RECT?> Frames = new();   // asked at most once per tick, however many Docks there are

        /// <summary>Where a window is on the screen right now; null while it is not shown.</summary>
        private static Win32.RECT? FrameOf(IntPtr hwnd)
        {
            if (!Frames.TryGetValue(hwnd, out var frame))
                Frames[hwnd] = frame = Win32.IsIconic(hwnd) || !Win32.IsWindowVisible(hwnd) || Win32.IsCloaked(hwnd) ? null : Win32.GetFrameBounds(hwnd);
            return frame;
        }

        // ===================== pictures of minimised windows =====================
        private static readonly Dictionary<IntPtr, Task<ImageSource>> Pictures = new();   // drawn once, shown in every Dock

        private static Task<ImageSource> WindowPicture(IntPtr hwnd, string iconSource) =>
            Pictures.TryGetValue(hwnd, out var picture) ? picture : Pictures[hwnd] = DrawWindowPicture(hwnd, iconSource);

        // ===================== room for the icons =====================
        private double _fit = 1;   // below 1 on a monitor too narrow for the icons at the size from Settings

        private void UpdateFit(List<Item> items)
        {
            int separators = items.Count(i => i.Kind == Kind.Separator);
            _fit = DockFit.IconSize(WantedSize, WantedMagSize, items.Count - separators, separators, Pad, _screen.Bounds.Width / _scale) / WantedSize;
        }
    }
}
