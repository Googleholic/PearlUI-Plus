// PearHook64.dll: the part of PearUI's window buttons that lives inside other apps.
//
// PearUI installs a WH_GETMESSAGE hook on the UI thread of each ordinary app (WindowHookInjector.cs). Windows then loads this
// DLL into that app, and the first message it sees runs OnMessage below, on the app's own thread. For every top-level window
// of the app that has a normal title bar we create a small layered pop-up that is OWNED by the window and draws the three
// buttons. Owned pop-ups always sit just above their owner, minimise, restore and hide with it, and follow it between
// virtual desktops, so (unlike PearUI's overlay for the foreground window) the buttons work on every window, not only the
// active one, and they cannot lag behind the window.
//
// Rules this file keeps:
//  - Games stay untouched: the DLL looks for game engines, store/launcher folders and anti-cheat modules, and refuses to do
//    anything in such a process. The user can add more apps to leave alone in PearUI's settings.
//  - Everything runs on the app's own thread, and it never waits on disk, the registry or the network. The only extra thread is
//    a tiny watchdog that hides the buttons while the app is frozen (otherwise they would be left behind, frozen too). It also looks
//    now and then whether the title bar changed colour: copying a bit of the screen waits for the graphics card, and the app must not.
//  - The DLL is built without the C runtime (see build.ps1): it only needs kernel32, user32, gdi32, dwmapi and comctl32.
//    That keeps it small and avoids the false alarms antivirus tools raise for DLLs that statically link the runtime.
//  - Once the DLL has done something in a process it pins itself there: an unhook must never unload code that window
//    procedures still point to. "Off" therefore removes every overlay and subclass instead of unloading.
#include <windows.h>
#include <commctrl.h>
#include <dwmapi.h>
#include <emmintrin.h>
#include "Shared.h"
#include "TitleBarHeight.h"

#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "kernel32.lib")
#pragma comment(lib, "dwmapi.lib")
#pragma comment(lib, "comctl32.lib")

#ifndef DWMWA_EXTENDED_FRAME_BOUNDS
#define DWMWA_EXTENDED_FRAME_BOUNDS 9
#endif
#ifndef DWMWA_WINDOW_CORNER_PREFERENCE
#define DWMWA_WINDOW_CORNER_PREFERENCE 33
#endif
#ifndef DWMWA_TRANSITIONS_FORCEDISABLED
#define DWMWA_TRANSITIONS_FORCEDISABLED 3
#endif
#ifndef DWMWA_CAPTION_BUTTON_BOUNDS
#define DWMWA_CAPTION_BUTTON_BOUNDS 5
#endif
#ifndef DWMWA_CLOAK
#define DWMWA_CLOAK 13
#endif

// ---- the few runtime functions the compiler may ask for (no C runtime here) ----
extern "C" int _fltused = 0;
#pragma function(memset)
extern "C" void* memset(void* dst, int v, size_t n)
{
    BYTE* p = (BYTE*)dst;
    while (n--) *p++ = (BYTE)v;
    return dst;
}

namespace {

// ---------------------------------------------------------------- measurements (in DIPs; multiplied by the window's scale)
const float Dot = 14, Gap = 9, PadX = 12, BarH = 32;                 // the same as PearUI's own overlay
const float LeftW = PadX + Dot * 3 + Gap * 2 + 8;                     // strip on the left: just the buttons
const float RightW = 128, RightH = 31;                                // strip on the right: covers the Windows buttons (the symbols of 3 x 46 sit in its right 128; a wider one would cover a toolbar button next to them)
const float RightMargin = 16;                                         // gap between the buttons and the window edge there

// ---------------------------------------------------------------- state shared by every thread of the app
const int MaxWindows = 64;

struct Lights
{
    HWND  owner;       // the app window; nullptr = free slot
    HWND  overlay;
    DWORD tid;
    int   hover;       // -1 = pointer elsewhere, 0..2 = over that button
    int   down;        // button pressed, -1 = none
    bool  groupHover;  // pointer anywhere on the strip: macOS shows the symbols on all three buttons
    BYTE  bgR, bgG, bgB; // title-bar colour (used when the strip covers the Windows buttons)
    bool  right;       // the layout used the last time we drew
    bool  active;      // the window is the one in use: from WM_NCACTIVATE, which says so before the foreground window changes
    BYTE  rememberedActive[3], rememberedInactive[3]; // the last good title-bar colour for each state (R, G, B)
    bool  haveActive, haveInactive;
    int   extra;       // extra width (px) extending towards the title bar while the app moves its own caption buttons
    int   minW;        // narrowest the window has been since it last settled (px)
    bool  noTransitions; // Windows' maximise/minimise animation is switched off for this window (see Reposition)
    int   barH;        // height (px) of the app's own title bar, measured from the screen; 0 = not measured yet
    int   capH;        // visible height (px) of a title bar Windows draws (kind 1), from the window's geometry: shorter when maximised
    bool  sysStripped; // WS_SYSMENU was taken off this window so Windows draws no buttons of its own (restored when we let go)
    int   kind;        // 0 = not decided, 1 = Windows draws the title bar buttons (we take them away), 2 = the app draws its own (we cover them)
    bool  windowsFrame; // Explorer and Store frames have system caption cells inside custom title bars
    bool  appFrame;    // ApplicationFrameWindow can report no system caption bounds
    bool  probingCaption; // a window can re-enter its subclass while processing WM_NCHITTEST
    int   captionSide; // -1 = left, 0 = unknown, 1 = right
    int   captionW, captionH; // measured caption footprint, in screen pixels
    int   buttonH;     // height (px) of the app's own close button as the app itself reports it; 0 = it does not say
    int   buttonsW;    // width (px) from the window edge to the far side of the minimise button, as the app reports it; 0 = it does not say
    int   btnW;        // cover width in DIPs; 0 = standard
    bool  steam;       // Steam's window (SDL_app): its own buttons are taller than the strip would measure, see SampleTitleBar
    bool  hold;        // a new Windows-app window: its strip stays hidden until Windows has hidden ("cloaked") the window, see Reposition
    bool  wasCloaked;  // the window has been cloaked since we first saw it
    ULONGLONG born;    // GetTickCount64() when the strip was made
    ULONGLONG cloakedSince; // GetTickCount64() when the window was first seen cloaked (while holding)
    volatile LONG asked; // 1 = the watchdog has asked this window's own thread to look again (MsgLook) and it has not done so yet
};

HINSTANCE g_inst;
UINT g_refreshMsg;
UINT g_detachMsg;
PearBlock* g_block;
volatile LONG g_ownerGone;
ATOM g_class;
HANDLE g_watchdog;
SRWLOCK g_lock = SRWLOCK_INIT;
Lights g_slots[MaxWindows];
const UINT_PTR SubclassId = 0x50454152; // 'PEAR'
const UINT_PTR TimerResample = 1;
const UINT MsgLook = WM_APP + 1;       // to our own strip only, from the watchdog: the title bar looks different. wParam 1 = measure everything again

// ---------------------------------------------------------------- tiny helpers
inline float Sqrt(float x) { return _mm_cvtss_f32(_mm_sqrt_ss(_mm_set_ss(x))); }
inline float Abs(float v) { return v < 0 ? -v : v; }
inline float Clamp01(float v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }
inline float Min(float a, float b) { return a < b ? a : b; }

wchar_t Lc(wchar_t c) { return (wchar_t)(UINT_PTR)CharLowerW((LPWSTR)(UINT_PTR)c); }

bool ContainsI(const wchar_t* text, const wchar_t* part)
{
    for (; *text; ++text)
    {
        const wchar_t* a = text; const wchar_t* b = part;
        while (*a && *b && Lc(*a) == Lc(*b)) { ++a; ++b; }
        if (!*b) return true;
    }
    return false;
}

void Lower(wchar_t* s) { CharLowerBuffW(s, (DWORD)lstrlenW(s)); }

// ---------------------------------------------------------------- the settings block PearUI publishes
bool OpenBlock()
{
    if (g_block) return true;
    HANDLE h = OpenFileMappingW(FILE_MAP_READ, FALSE, PEAR_BLOCK_NAME);
    if (!h) return false;
    void* v = MapViewOfFile(h, FILE_MAP_READ, 0, 0, sizeof(PearBlock));
    CloseHandle(h);   // the view keeps the mapping alive
    if (!v) return false;
    PearBlock* b = (PearBlock*)v;
    if (b->size != sizeof(PearBlock) || b->version != PEAR_BLOCK_VERSION) { UnmapViewOfFile(v); return false; }
    if (InterlockedCompareExchangePointer((PVOID volatile*)&g_block, v, nullptr) != nullptr) UnmapViewOfFile(v);
    return true;
}

// Other threads may swap the block while one is being read, so every reader takes the pointer once. A block is never unmapped (see RefreshThread).
PearBlock* Block() { return (PearBlock*)ReadPointerAcquire((PVOID volatile*)&g_block); }

bool Enabled() { PearBlock* b = Block(); return b && b->enabled && !g_ownerGone; }

// ---------------------------------------------------------------- is this process one we may touch?
void ProcessNames(wchar_t* path, wchar_t* name)
{
    GetModuleFileNameW(nullptr, path, 520);
    Lower(path);
    const wchar_t* base = path;
    for (const wchar_t* p = path; *p; ++p) if (*p == L'\\') base = p + 1;
    lstrcpynW(name, base, 260);
}

// Games must never be touched: a hook in a game can trip its anti-cheat and its window is not meant to have a title bar anyway.
bool LooksLikeGame(const wchar_t* path)
{
    // Store launchers live in the same folders as the games they start (Epic keeps games in "Epic Games\<Game>" and itself in
    // "Epic Games\Launcher"), and load the same SDK files. The launcher is an app like any other.
    if (ContainsI(path, L"\\epic games\\launcher\\")) return false;

    static const wchar_t* modules[] = {
        L"UnityPlayer.dll", L"GameAssembly.dll", L"steam_api64.dll", L"steam_api.dll", L"GameOverlayRenderer64.dll",
        L"EOSSDK-Win64-Shipping.dll", L"EasyAntiCheat.dll", L"EasyAntiCheat_x64.dll", L"EasyAntiCheat_EOS.dll",
        L"BEClient_x64.dll", L"BEClient.dll", L"Galaxy64.dll", L"discord_game_sdk.dll",
    };
    for (const wchar_t* m : modules) if (GetModuleHandleW(m)) return true;

    static const wchar_t* folders[] = {
        L"\\steamapps\\", L"\\epic games\\", L"\\xboxgames\\", L"\\gog galaxy\\games\\", L"\\gog games\\",
        L"\\riot games\\", L"\\ubisoft game launcher\\games\\", L"\\ea games\\", L"\\origin games\\", L"\\battle.net\\games\\",
    };
    for (const wchar_t* f : folders) if (ContainsI(path, f)) return true;
    return false;
}

// Parts of Windows that have windows with title bars but are not apps.
bool IsSystemProcess(const wchar_t* name)
{
    static const wchar_t* names[] = {
        L"pearui.exe", L"searchhost.exe", L"startmenuexperiencehost.exe",
        L"shellexperiencehost.exe", L"textinputhost.exe", L"lockapp.exe", L"logonui.exe", L"dwm.exe", L"csrss.exe",
        L"winlogon.exe", L"consent.exe", L"securityhealthsystray.exe", L"widgets.exe", L"sihost.exe",
    };
    for (const wchar_t* n : names) if (lstrcmpiW(name, n) == 0) return true;
    return false;
}

bool ProcessAllowed()
{
    wchar_t path[520], name[260];
    ProcessNames(path, name);
    if (IsSystemProcess(name)) return false;
    if (LooksLikeGame(path)) return false;
    PearBlock* b = Block();
    if (b && b->excluded[0])
    {
        wchar_t needle[270];
        lstrcpyW(needle, L";");
        lstrcatW(needle, name);
        lstrcatW(needle, L";");
        if (ContainsI(b->excluded, needle)) return false;
    }
    return true;
}

// ---------------------------------------------------------------- which windows get buttons
bool Qualifies(HWND h)
{
    if (!IsWindow(h) || !IsWindowVisible(h)) return false;
    LONG_PTR st = GetWindowLongPtrW(h, GWL_STYLE), ex = GetWindowLongPtrW(h, GWL_EXSTYLE);
    if (st & WS_CHILD) return false;
    if (ex & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) return false;
    // A normal title bar, or an app that draws its own but keeps a resizable frame (Chrome, VS Code…).
    if ((st & WS_CAPTION) != WS_CAPTION && !(st & WS_THICKFRAME)) return false;
    if (GetWindow(h, GW_OWNER)) return false;  // dialogs and pop-ups keep the title bar they have

    wchar_t cls[64];
    if (GetClassNameW(h, cls, 64))
    {
        static const wchar_t* skip[] = {
            L"Windows.UI.Core.CoreWindow", L"ConsoleWindowClass", L"Shell_TrayWnd",
            L"Shell_SecondaryTrayWnd", L"Progman", L"WorkerW", L"#32768", L"PearUILights",
        };
        for (const wchar_t* c : skip) if (lstrcmpW(cls, c) == 0) return false;
    }

    RECT r;
    GetWindowRect(h, &r);
    float s = (float)GetDpiForWindow(h) / 96.0f;
    if ((r.right - r.left) < 220 * s || (r.bottom - r.top) < 80 * s) return false;

    // Full-screen windows (video players, a browser in F11) are none of our business; a maximised window is not full-screen.
    if (!IsZoomed(h))
    {
        HMONITOR mon = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
        MONITORINFO mi = { sizeof(mi) };
        if (GetMonitorInfoW(mon, &mi) && r.left <= mi.rcMonitor.left && r.top <= mi.rcMonitor.top &&
            r.right >= mi.rcMonitor.right && r.bottom >= mi.rcMonitor.bottom) return false;
    }
    return true;
}

#include "Drawing.inl"

// ---------------------------------------------------------------- the strip's own window
int ButtonAt(Lights* L, int mx, int my)
{
    Layout m = LayoutFor(L);
    float r = Dot * m.s / 2;
    for (int b = 0; b < 3; ++b)
    {
        float dx = mx - (m.firstX + r + Slot(m, b) * (Dot + Gap) * m.s), dy = my - m.cy;
        if (dx * dx + dy * dy <= (r + 2 * m.s) * (r + 2 * m.s)) return b;
    }
    return -1;
}

UINT g_animMsg;

// Hands a close / minimise to PearUI's message window so it can animate it.
// Uses SendMessageTimeoutW with an explicit acknowledgement (return value 1): if PearUI is busy, closing, or declines
// the request, the caller falls back immediately to WM_CLOSE / SW_MINIMIZE so a button click never silently drops.
bool AskPearToAnimate(HWND owner, int button)
{
    PearBlock* b = Block();
    if (!b || g_ownerGone || !b->animHwnd) return false;
    HWND receiver = (HWND)(UINT_PTR)b->animHwnd;
    if (!IsWindow(receiver)) return false;
    if (!g_animMsg) g_animMsg = RegisterWindowMessageW(PEAR_ANIMATE_MSG);
    DWORD_PTR handled = 0;
    return g_animMsg &&
        SendMessageTimeoutW(receiver, g_animMsg, (WPARAM)owner, (LPARAM)button,
                            SMTO_ABORTIFHUNG | SMTO_NORMAL, 80, &handled) != 0 &&
        handled == 1;
}

void Press(Lights* L, int button)
{
    // WM_SYSCOMMAND would need the window's system menu, which we take away on windows with a normal title bar.
    LONG_PTR st = GetWindowLongPtrW(L->owner, GWL_STYLE);
    if (button == 0) { if (!AskPearToAnimate(L->owner, 0)) PostMessageW(L->owner, WM_CLOSE, 0, 0); }
    else if (button == 1 && (st & WS_MINIMIZEBOX)) { if (!AskPearToAnimate(L->owner, 1)) ShowWindow(L->owner, SW_MINIMIZE); }
    else if (button == 2 && (st & WS_MAXIMIZEBOX)) ShowWindow(L->owner, IsZoomed(L->owner) ? SW_RESTORE : SW_MAXIMIZE);
}

LRESULT CALLBACK OverlayProc(HWND h, UINT msg, WPARAM w, LPARAM l)
{
    if (msg == WM_NCCREATE)
    {
        SetWindowLongPtrW(h, GWLP_USERDATA, (LONG_PTR)((CREATESTRUCTW*)l)->lpCreateParams);
        // The strip paints and handles mouse coordinates in physical left-to-right order on either edge.
        LONG_PTR ex = GetWindowLongPtrW(h, GWL_EXSTYLE);
        if (ex & WS_EX_LAYOUTRTL) SetWindowLongPtrW(h, GWL_EXSTYLE, ex & ~(LONG_PTR)WS_EX_LAYOUTRTL);
        return TRUE;
    }
    Lights* L = (Lights*)GetWindowLongPtrW(h, GWLP_USERDATA);
    if (!L) return DefWindowProcW(h, msg, w, l);

    auto repaint = [&] {
        RECT r; GetWindowRect(h, &r);
        Paint(L, r.left, r.top);
    };
    switch (msg)
    {
    case WM_MOUSEACTIVATE: return MA_NOACTIVATE;   // clicking a button must not take the focus from the app
    case WM_MOUSEMOVE:
    {
        int b = ButtonAt(L, (short)LOWORD(l), (short)HIWORD(l));
        if (!L->groupHover)
        {
            TRACKMOUSEEVENT t = { sizeof(t), TME_LEAVE, h, 0 };
            TrackMouseEvent(&t);
            L->groupHover = true;
            L->hover = b;
            repaint();
        }
        else if (b != L->hover) { L->hover = b; repaint(); }
        return 0;
    }
    case WM_MOUSELEAVE:
        L->groupHover = false; L->hover = -1;
        repaint();
        return 0;
    case WM_LBUTTONDOWN:
        L->down = ButtonAt(L, (short)LOWORD(l), (short)HIWORD(l));
        SetCapture(h);
        repaint();
        return 0;
    case WM_LBUTTONUP:
    {
        int down = L->down;
        L->down = -1;
        if (GetCapture() == h) ReleaseCapture();
        repaint();
        if (down >= 0 && down == ButtonAt(L, (short)LOWORD(l), (short)HIWORD(l))) Press(L, down);
        return 0;
    }
    case WM_TIMER:
        if (w == TimerResample) { KillTimer(h, TimerResample); L->extra = 0; L->minW = 0; Reposition(L, true); }
        return 0;
    case MsgLook:
    {
        InterlockedExchange(&L->asked, 0);
        if (w) { Reposition(L, true); return 0; }
        Layout m = LayoutFor(L);
        if (!m.cover || !IsWindowVisible(h)) return 0;
        RECT r;
        GetWindowRect(h, &r);
        if (SampleTitleBar(L, m.right ? r.left : r.right, r.top, m.s, m.right)) Reposition(L);
        return 0;
    }
    }
    return DefWindowProcW(h, msg, w, l);
}

bool EnsureClass()
{
    if (g_class) return true;
    WNDCLASSEXW wc = { sizeof(wc) };
    wc.lpfnWndProc = OverlayProc;
    wc.hInstance = g_inst;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.lpszClassName = L"PearUILights";
    g_class = RegisterClassExW(&wc);
    return g_class != 0;
}

// ---------------------------------------------------------------- attaching to and letting go of windows
LRESULT CALLBACK OwnerProc(HWND h, UINT msg, WPARAM w, LPARAM l, UINT_PTR, DWORD_PTR ref);

void DetachWindow(Lights* L)
{
    HWND owner = L->owner;
    if (!owner) return;
    if (L->noTransitions) { BOOL on = FALSE; DwmSetWindowAttribute(owner, DWMWA_TRANSITIONS_FORCEDISABLED, &on, sizeof(on)); }
    if (L->sysStripped)
    {
        L->sysStripped = false;
        SetWindowLongPtrW(owner, GWL_STYLE, GetWindowLongPtrW(owner, GWL_STYLE) | WS_SYSMENU);
        SetWindowPos(owner, nullptr, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }
    RemoveWindowSubclass(owner, OwnerProc, SubclassId);
    RemovePropW(owner, PEAR_LIGHTS_PROP);
    if (L->overlay) { KillTimer(L->overlay, TimerResample); DestroyWindow(L->overlay); }
    AcquireSRWLockExclusive(&g_lock);
    ZeroMemory(L, sizeof(*L));
    ReleaseSRWLockExclusive(&g_lock);
}

LRESULT CALLBACK OwnerProc(HWND h, UINT msg, WPARAM w, LPARAM l, UINT_PTR, DWORD_PTR ref)
{
    Lights* L = (Lights*)ref;
    if (g_detachMsg && msg == g_detachMsg) { DetachWindow(L); return 0; }
    if (msg == WM_NCDESTROY) { DetachWindow(L); return DefSubclassProc(h, msg, w, l); }

    LRESULT r = DefSubclassProc(h, msg, w, l);
    switch (msg)
    {
    case WM_WINDOWPOSCHANGED:
    case WM_SIZE:
    case WM_SHOWWINDOW:
    case WM_DPICHANGED:
    case WM_EXITSIZEMOVE:
        Reposition(L);
        // The title bar now has other things behind it (a Mica title bar takes its colour from the wallpaper): sample it again
        // once the window stops moving.
        if (L->overlay && (LayoutFor(L).cover || L->kind == 2)) SetTimer(L->overlay, TimerResample, 150, nullptr);
        break;
    case WM_NCACTIVATE:
        // wParam says whether the window is becoming the active one. GetForegroundWindow() still names the old window at this
        // point, so asking it here painted the wrong colours while switching apps.
        L->active = w != 0;
        // Use the colour this state had last time at once; the look that follows corrects it if it changed meanwhile.
        if (L->active ? L->haveActive : L->haveInactive)
        {
            const BYTE* keep = L->active ? L->rememberedActive : L->rememberedInactive;
            L->bgR = keep[0]; L->bgG = keep[1]; L->bgB = keep[2];
        }
        // Title bars fade to their new colour; look again once that has settled.
        if (L->overlay) SetTimer(L->overlay, TimerResample, 150, nullptr);
        Reposition(L);
        break;
    case WM_SETTINGCHANGE:
    case WM_DWMCOLORIZATIONCOLORCHANGED:
        if (L->overlay) SetTimer(L->overlay, TimerResample, 300, nullptr);
        break;
    }
    return r;
}

void Attach(HWND h)
{
    if (!g_detachMsg) g_detachMsg = RegisterWindowMessageW(PEAR_DETACH_MSG);
    if (GetPropW(h, PEAR_LIGHTS_PROP) || !Qualifies(h) || !EnsureClass()) return;

    Lights* slot = nullptr;
    AcquireSRWLockExclusive(&g_lock);
    for (int i = 0; i < MaxWindows; ++i)
        if (!g_slots[i].owner) { slot = &g_slots[i]; slot->owner = h; slot->tid = GetCurrentThreadId(); break; }
    ReleaseSRWLockExclusive(&g_lock);
    if (!slot) return;

    slot->hover = slot->down = -1;
    slot->active = OwnerIsActive(h);
    slot->born = GetTickCount64();
    {
        wchar_t cn[64];
        slot->hold = GetClassNameW(h, cn, 64) && lstrcmpW(cn, L"ApplicationFrameWindow") == 0 && GetPropW(h, L"PearUI.NewWindow") != nullptr;   // PearUI marks a window that has only just shown
    }
    // Until the title bar has been looked at (a hidden window cannot be): the colour of an app's title bar in the user's theme.
    DWORD light = 1, cb = sizeof(light);
    if (RegGetValueW(HKEY_CURRENT_USER, L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize", L"AppsUseLightTheme", RRF_RT_REG_DWORD, nullptr, &light, &cb) != ERROR_SUCCESS) light = 1;
    slot->bgR = slot->bgG = slot->bgB = light ? 243 : 32;
    HWND overlay = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, L"PearUILights", PEAR_OVERLAY_TITLE,
                                   WS_POPUP, 0, 0, 1, 1, h /* owner */, nullptr, g_inst, slot);
    if (!overlay) { AcquireSRWLockExclusive(&g_lock); ZeroMemory(slot, sizeof(*slot)); ReleaseSRWLockExclusive(&g_lock); return; }
    slot->overlay = overlay;

    SetPropW(h, PEAR_LIGHTS_PROP, (HANDLE)1);
    SetWindowSubclass(h, OwnerProc, SubclassId, (DWORD_PTR)slot);
    Reposition(slot, true);
}

BOOL CALLBACK AttachProc(HWND h, LPARAM) { Attach(h); return TRUE; }

// ---------------------------------------------------------------- the watchdog
// The title bar can change colour with no message to us (a browser tab with a dark page, a theme change), so the watchdog looks now and
// then. The window's own thread only hears of it when the colour or the bar's height really differ. `sinceInput` is in ms.
void WatchTitleBar(int slot, ULONGLONG now, DWORD sinceInput)
{
    static struct { HWND overlay; ULONGLONG next; } looks[MaxWindows];
    AcquireSRWLockShared(&g_lock);
    Lights seenNow = g_slots[slot];   // a copy: the screen is not read while holding the lock
    ReleaseSRWLockShared(&g_lock);
    Lights* L = &seenNow;
    if (!L->owner || !L->overlay || L->asked) return;
    if (looks[slot].overlay != L->overlay) { looks[slot].overlay = L->overlay; looks[slot].next = 0; }
    if (now < looks[slot].next || !IsWindow(L->owner) || IsIconic(L->owner)) return;

    // This thread measures the screen the way the window's own thread does.
    SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(L->owner));
    Layout m = LayoutFor(L);
    WPARAM everything = 0;
    if (!m.available && L->captionSide == 0)
    {   // the app has not said yet where its buttons are: often for a new window, and then less and less useful
        looks[slot].next = now + (now - L->born < 5000 ? 250 : 2000);
        everything = 1;
    }
    else
    {
        looks[slot].next = now + (sinceInput > 5000 ? 2000 : (L->active ? 250 : 1000));
        if (!m.cover || L->extra || m.s <= 0 || !IsWindowVisible(L->overlay)) return;
        RECT r;
        TitleBarLook seen;
        if (!GetWindowRect(L->overlay, &r) || !LookAtTitleBar(L->owner, L->steam, m.right ? r.left : r.right, r.top, m.s, m.right, seen)) return;
        if (!LooksDifferent(L, seen)) return;
    }

    AcquireSRWLockShared(&g_lock);
    Lights* real = &g_slots[slot];
    if (real->overlay == L->overlay && InterlockedExchange(&real->asked, 1) == 0 && !PostMessageW(real->overlay, MsgLook, everything, 0))
        InterlockedExchange(&real->asked, 0);
    ReleaseSRWLockShared(&g_lock);
}

// A frozen app cannot repaint, move or close anything, and its overlay lives on the same thread, so it would stay behind
// on screen while Windows shows its ghost window. Cloaking a window is done by the window manager, so it works from here.
DWORD WINAPI Watchdog(LPVOID)
{
    static struct { HWND overlay; BOOL hidden; } told[MaxWindows];   // what the window manager was last told, so it only hears of changes
    ULONGLONG nextOwnerCheck = 0;
    DWORD sinceInput = 0;
    for (;;)
    {
        // This thread is in every app with buttons, so it is seldom awake while nobody is at the PC.
        Sleep(sinceInput > 5000 ? 1000 : 250);
        ULONGLONG now = GetTickCount64();
        LASTINPUTINFO input = { sizeof(input), 0 };
        sinceInput = GetLastInputInfo(&input) ? (DWORD)now - input.dwTime : 0;
        PearBlock* b = Block();
        if (now >= nextOwnerCheck && b && !g_ownerGone)
        {
            nextOwnerCheck = now + 750;
            HANDLE p = OpenProcess(SYNCHRONIZE, FALSE, b->ownerPid);
            if (!p || WaitForSingleObject(p, 0) == WAIT_OBJECT_0) InterlockedExchange(&g_ownerGone, 1);
            if (p) CloseHandle(p);
        }
        bool off = !Enabled();
        AcquireSRWLockShared(&g_lock);
        for (int i = 0; i < MaxWindows; ++i)
        {
            Lights* L = &g_slots[i];
            if (!L->owner || !L->overlay) continue;
            BOOL hide = off || IsHungAppWindow(L->owner);
            if (told[i].overlay != L->overlay || told[i].hidden != hide)
            {
                HWND overlay = L->overlay;
                if (SUCCEEDED(DwmSetWindowAttribute(overlay, DWMWA_CLOAK, &hide, sizeof(hide)))) { told[i].overlay = overlay; told[i].hidden = hide; }
            }
            if (g_ownerGone && g_detachMsg) PostMessageW(L->owner, g_detachMsg, 0, 0);   // nobody will ever bring PearUI back to this copy
        }
        ReleaseSRWLockShared(&g_lock);
        if (!off) for (int i = 0; i < MaxWindows; ++i) if (g_slots[i].owner && !told[i].hidden) WatchTitleBar(i, now, sinceInput);
    }
}

void PinDll()
{
    HMODULE self;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN | GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, (LPCWSTR)&Watchdog, &self);
}

// ---------------------------------------------------------------- what the hook does
// Looks at this thread's windows again: new ones get buttons, everything is dropped when the feature is off.
void RefreshThread()
{
    if (g_ownerGone && g_block)
    {   // PearUI was closed and started again: read the new block
        // The old block stays mapped: another window thread or the watchdog may be reading it, and unmapping it then would crash this app.
        // It is one small view for each time PearUI is started again.
        InterlockedExchangePointer((PVOID volatile*)&g_block, nullptr);
        InterlockedExchange(&g_ownerGone, 0);
    }
    OpenBlock();

    DWORD tid = GetCurrentThreadId();
    for (int i = 0; i < MaxWindows; ++i)
    {
        Lights* L = &g_slots[i];
        if (L->owner && L->tid == tid)
        {
            if (!Enabled() || !ProcessAllowed()) DetachWindow(L);
            else Reposition(L, true);
        }
    }
    if (Enabled() && ProcessAllowed())
    {
        if (!g_watchdog)
        {
            PinDll();
            g_watchdog = CreateThread(nullptr, 0, Watchdog, nullptr, 0, nullptr);
        }
        EnumThreadWindows(tid, AttachProc, 0);
    }
}

void OnMessage(MSG* m)
{
    if (!g_refreshMsg) g_refreshMsg = RegisterWindowMessageW(PEAR_REFRESH_MSG);
    if (m->message == g_refreshMsg) { RefreshThread(); return; }

    // New windows of an app that is already hooked: look at the window a paint or activation message is for.
    if (!m->hwnd || !Enabled()) return;
    if (m->message != WM_PAINT && m->message != WM_ACTIVATE && m->message != WM_SETFOCUS) return;
    HWND top = GetAncestor(m->hwnd, GA_ROOT);
    if (top && !GetPropW(top, PEAR_LIGHTS_PROP) && Qualifies(top) && ProcessAllowed()) Attach(top);   // the quick test first: this runs at every paint
}

}  // namespace

extern "C" __declspec(dllexport) LRESULT CALLBACK GetMsgProc(int code, WPARAM w, LPARAM l)
{
    if (code == HC_ACTION && l) OnMessage((MSG*)l);
    return CallNextHookEx(nullptr, code, w, l);
}

extern "C" BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) { g_inst = h; DisableThreadLibraryCalls(h); }
    return TRUE;
}
