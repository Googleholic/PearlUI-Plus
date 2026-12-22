using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>Ctrl+click in the clipboard history chooses several, to be pasted one after the other.</summary>
        public bool PasteInOrder { get; set; } = true;
    }
}

namespace PearUI.MenuBar
{
    /// <summary>
    /// Pastes several clipboard entries one after the other: each Ctrl+V you press puts the next one on the clipboard. Only while such a round is on does it
    /// look at the keyboard, and only for Ctrl+V and Esc. It ends after the last one, on Esc, when you copy something else, or after five minutes unused.
    /// </summary>
    internal sealed class PasteQueue
    {
        private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYUP = 0x105, VK_ESCAPE = 0x1B, Injected = 0x10;
        private static readonly TimeSpan Late = TimeSpan.FromMilliseconds(350);   // some apps read the clipboard a moment after the key
        private static readonly TimeSpan Unused = TimeSpan.FromMinutes(5);

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        private static PasteQueue _current;

        private readonly PasteOrder<ClipEntry> _order;
        private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
        private readonly HookProc _proc;
        private readonly DispatcherTimer _next = new() { Interval = Late }, _unused = new() { Interval = Unused };
        private IntPtr _hook;
        private uint _sequence;
        private volatile bool _held, _over;

        private PasteQueue(PasteOrder<ClipEntry> order)
        {
            _order = order;
            _proc = OnKey;
            _next.Tick += (_, _) => { _next.Stop(); Next(); };
            _unused.Tick += (_, _) => End();
        }

        /// <summary>Puts the first one on the clipboard and goes back to the window you were in.</summary>
        public static void Start(PasteOrder<ClipEntry> order, IntPtr target)
        {
            _current?.End();
            if (order.Count == 0) return;
            var queue = _current = new PasteQueue(order);
            if (!queue.Put()) { queue.End(); return; }
            queue._hook = InputHookThread.Install(13 /* WH_KEYBOARD_LL */, queue._proc);
            if (queue._hook == IntPtr.Zero) { queue.End(); return; }
            queue._unused.Start();
            if (target != IntPtr.Zero && Win32.IsWindow(target)) Win32.ActivateWindow(target);
        }

        private bool Put()
        {
            while (_order.Current is { } entry)
            {
                if (ClipboardHistory.Instance.Restore(entry))
                {
                    _sequence = GetClipboardSequenceNumber();
                    ShortcutToast.Show("Ctrl+V", Loc.F("Paste {0} of {1} (Esc ends it)", _order.Number, _order.Count));
                    return true;
                }
                _order.Next();   // an image whose file is gone
            }
            return false;
        }

        private void Next()
        {
            if (_over) return;
            if (GetClipboardSequenceNumber() != _sequence) { End(); return; }   // something else was copied meanwhile: that stays
            if (!_order.Next() || !Put()) { End(); return; }
            _unused.Stop();
            _unused.Start();
        }

        private void End()
        {
            if (_over) return;
            _over = true;
            _next.Stop();
            _unused.Stop();
            InputHookThread.Uninstall(_hook);
            if (_current == this) _current = null;
        }

        /// <summary>On the hook's own thread.</summary>
        private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && !_over)
            {
                int key = Marshal.ReadInt32(lParam), flags = Marshal.ReadInt32(lParam, 8), message = (int)wParam;
                if ((flags & Injected) == 0)
                {
                    if (key == 'V')
                    {
                        if (message is WM_KEYUP or WM_SYSKEYUP) _held = false;
                        else if (message == WM_KEYDOWN && !_held && Down(0x11) && !Down(0x12))
                        {
                            _held = true;
                            _ui.BeginInvoke(() => { if (!_over && !_next.IsEnabled) _next.Start(); });
                        }
                    }
                    else if (key == VK_ESCAPE && message == WM_KEYDOWN)
                    {
                        _ui.BeginInvoke(() => { End(); ShortcutToast.Show("Esc", Loc.T("Pasting in order has ended")); });
                        return 1;
                    }
                }
            }
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        private static bool Down(int key) => GetAsyncKeyState(key) < 0;

        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    }
}
