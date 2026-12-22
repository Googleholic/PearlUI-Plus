using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Shell;

/// <summary>
/// Quick Look: press Space on a selected file in File Explorer (or on the desktop) to preview it without opening it.
/// Press Space or Esc again to close. Text boxes (search, rename, address bar) are never affected: the preview only
/// opens when a file in the list has the keyboard focus.
/// </summary>
public sealed class QuickLook : IDisposable
{
    public static QuickLook Instance { get; } = new();

    private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, VK_SPACE = 0x20;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public UIntPtr extra; }

    /// <summary>For automated tests and screenshots only: PEARUI_TEST_INPUT=1 lets simulated key presses count as real ones.</summary>
    private static readonly bool TestInput = Environment.GetEnvironmentVariable("PEARUI_TEST_INPUT") == "1";

    private readonly HookProc _proc;
    private IntPtr _hook;
    private bool _spaceDown;
    private bool _busy;
    private QuickLookWindow _window;

    private QuickLook() => _proc = Callback;

    public void Start()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = InputHookThread.Install(WH_KEYBOARD_LL, _proc);
    }

    public void Stop()
    {
        if (_hook != IntPtr.Zero) { InputHookThread.Uninstall(_hook); _hook = IntPtr.Zero; }
        Application.Current?.Dispatcher.BeginInvoke(() => _window?.Close());
    }

    public void Dispose() => Stop();

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (k.vkCode == VK_SPACE && ((k.flags & 0x10) == 0 || TestInput)) // a real key press, not one we or another app sent
            {
                int msg = wParam.ToInt32();
                if (msg == WM_KEYUP) _spaceDown = false;
                else if (msg == WM_KEYDOWN && !_spaceDown)
                {
                    _spaceDown = true; // ignore auto-repeat while the key is held
                    try { OnSpace(); } catch { }
                }
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>Runs inside the keyboard hook: do only a very cheap test here, the rest happens on another thread.</summary>
    private void OnSpace()
    {
        if (!SettingsStore.Current.QuickLook || _busy) return;
        if ((GetAsyncKeyState(0x11) | GetAsyncKeyState(0x10) | GetAsyncKeyState(0x12) | GetAsyncKeyState(0x5B) | GetAsyncKeyState(0x5C)) < 0) return;

        IntPtr fg = Win32.GetForegroundWindow();
        string cls = Win32.GetClass(fg);
        if (cls is not ("CabinetWClass" or "Progman" or "WorkerW")) return;

        _busy = true;
        var t = new Thread(() =>
        {
            try
            {
                string path = ResolveSelection(fg, cls);
                if (path != null)
                    Application.Current?.Dispatcher.BeginInvoke(() => Show(path, fg));
            }
            catch { }
            finally { _busy = false; }
        });
        t.SetApartmentState(ApartmentState.STA); // the Shell COM objects want an STA thread
        t.IsBackground = true;
        t.Start();
    }

    /// <summary>Opens the preview for a file chosen another way (for example from the right-click menu).</summary>
    internal void ShowFor(string path, IntPtr returnTo) => Show(path, returnTo);

    private void Show(string path, IntPtr returnTo)
    {
        // The window asks the drive itself, in the background: it is there at once, also when the drive sleeps.
        try { _window?.Close(); } catch { }
        var window = _window = new QuickLookWindow(path, returnTo);
        window.Closed += (_, _) => { if (_window == window) _window = null; };
        window.ShowPreview();
    }

    // ---------- which file is selected? ----------
    /// <summary>The file that has the keyboard focus in an Explorer window or on the desktop, or null when focus is elsewhere.</summary>
    private static string ResolveSelection(IntPtr fg, string cls)
    {
        // Only react when a list item is focused (not the search box, the address bar or a rename box).
        string focusedName;
        try
        {
            var el = AutomationElement.FocusedElement;
            var type = el?.Current.ControlType;
            if (type != ControlType.ListItem && type != ControlType.DataItem) return null;
            focusedName = el.Current.Name;
        }
        catch { return null; }

        bool desktop = cls is "Progman" or "WorkerW";
        if (ShellSelection.Focused(fg, desktop) is { } focused && focused.IsShownAs(focusedName)) return Real(focused.Path);
        return ShellSelection.Selected(fg, desktop) is { Count: 1 } one && one[0].IsShownAs(focusedName) ? Real(one[0].Path) : null;
    }

    /// <summary>Nothing to preview for This PC, the Recycle Bin and the like.</summary>
    private static string Real(string path) => Path.IsPathFullyQualified(path) ? path : null;
}
