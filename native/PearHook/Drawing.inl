// The buttons' pictures and where they go: a part of PearHook.cpp, which includes it inside its namespace.

// ---------------------------------------------------------------- drawing
struct Rgb { float r, g, b; };

void Put(BYTE* p, Rgb c, float a)   // premultiplied "source over"
{
    float ia = 1.0f - a;
    p[0] = (BYTE)(c.b * a + p[0] * ia + 0.5f);
    p[1] = (BYTE)(c.g * a + p[1] * ia + 0.5f);
    p[2] = (BYTE)(c.r * a + p[2] * ia + 0.5f);
    p[3] = (BYTE)(255.0f * a + p[3] * ia + 0.5f);
}

// Distance from point to the segment a-b.
float SegDist(float px, float py, float ax, float ay, float bx, float by)
{
    float dx = bx - ax, dy = by - ay, t = ((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy);
    t = Clamp01(t);
    float qx = ax + t * dx - px, qy = ay + t * dy - py;
    return Sqrt(qx * qx + qy * qy);
}

int ReportedCaptionSide(const Lights* L, float scale, RECT& bounds)
{
    bool mirrored = (GetWindowLongPtrW(L->owner, GWL_EXSTYLE) & WS_EX_LAYOUTRTL) != 0;
    RECT window, buttons;
    if (SUCCEEDED(DwmGetWindowAttribute(L->owner, DWMWA_CAPTION_BUTTON_BOUNDS, &buttons, sizeof(buttons))) &&
        GetWindowRect(L->owner, &window) && buttons.right > buttons.left && buttons.left >= 0 &&
        buttons.right <= window.right - window.left && buttons.top >= 0 && buttons.bottom > buttons.top &&
        buttons.bottom <= 64 * scale && buttons.right - buttons.left < window.right - window.left)
    {
        int leftGap = buttons.left, rightGap = window.right - window.left - buttons.right;
        if ((leftGap > 24 * scale && rightGap > 24 * scale) || leftGap == rightGap) return 0;
        // DWM can return an unmirrored rectangle for WS_EX_LAYOUTRTL windows, even when the close button is visibly on the left.
        if (mirrored && rightGap < leftGap)
        {
            buttons.right = window.right - window.left - leftGap;
            buttons.left = rightGap;
        }
        bounds = { window.left + buttons.left, window.top + buttons.top, window.left + buttons.right, window.top + buttons.bottom };
        return !mirrored && rightGap < leftGap ? 1 : -1;
    }

    // An app frame can mirror its caption without setting the flag on the top-level window.
    if (L->appFrame) return mirrored ? -1 : 0;
    if (!mirrored) return 1;
    return L->kind == 1 || L->windowsFrame ? -1 : 0;
}

LRESULT CaptionHit(HWND owner, int x, int y)
{
    DWORD_PTR hit = 0;
    return SendMessageTimeoutW(owner, WM_NCHITTEST, 0, MAKELPARAM(x, y), SMTO_BLOCK | SMTO_ABORTIFHUNG, 25, &hit)
        ? (LRESULT)hit : HTERROR;
}

template <typename HitAt>
int CaptionExtent(int inside, int outside, HitAt hitAt)
{
    while (outside - inside > 1)
    {
        int mid = inside + (outside - inside) / 2;
        LRESULT hit = hitAt(mid);
        if (hit == HTCLOSE || hit == HTMINBUTTON || hit == HTMAXBUTTON) inside = mid;
        else outside = mid;
    }
    return outside;
}

// How tall the app's close button is: the rows below the top of the window that the app calls "close". 0 when the app does not say
// (it draws its buttons as ordinary page content, as Discord does).
int CloseButtonHeight(HWND owner, const RECT& frame, float scale, bool right)
{
    int x = right ? frame.right - (int)(23 * scale + 0.5f) : frame.left + (int)(23 * scale + 0.5f);
    int row = (int)(17 * scale + 0.5f), limit = (int)(64 * scale);
    if (CaptionHit(owner, x, frame.top + row) != HTCLOSE || CaptionHit(owner, x, frame.top + limit) == HTCLOSE) return 0;
    return CaptionExtent(row, limit, [&](int distance) { return CaptionHit(owner, x, frame.top + distance); });
}

// How far the app's three buttons reach in from the edge of the window. They differ per app (138 DIPs in browsers, 146 in Photos), and a
// cover that stops short leaves the edge of the minimise button showing when the pointer is on it. 0 when the app does not say.
int ButtonsWidth(HWND owner, const RECT& frame, float scale, bool right)
{
    int edge = right ? frame.right : frame.left, direction = right ? -1 : 1;
    int inset = (int)(23 * scale + 0.5f), y = frame.top + (int)(17 * scale + 0.5f);
    int half = (frame.right - frame.left) / 2, limit = (int)(180 * scale);
    if (limit > half) limit = half;
    if (limit <= inset || CaptionHit(owner, edge + direction * inset, y) != HTCLOSE) return 0;
    return CaptionExtent(inset, limit, [&](int distance) { return CaptionHit(owner, edge + direction * distance, y); });
}

int CaptionSide(const Lights* L, const RECT& frame, float scale, RECT& bounds)
{
    int reported = ReportedCaptionSide(L, scale, bounds);
    int inset = (int)(23 * scale + 0.5f), row = (int)(17 * scale + 0.5f), y = frame.top + row;
    bool left = CaptionHit(L->owner, frame.left + inset, y) == HTCLOSE;
    bool right = CaptionHit(L->owner, frame.right - inset, y) == HTCLOSE;
    if (left == right) return reported;

    int side = right ? 1 : -1;
    // An app may report default DWM bounds even though its actual caption is on the other edge.
    if (reported != side || bounds.right <= bounds.left)
    {
        int edge = right ? frame.right : frame.left, direction = right ? -1 : 1;
        int outer = edge + direction * inset;
        int maxWidth = (frame.right - frame.left) / 2, limit = (int)(180 * scale);
        int width = CaptionExtent(inset, maxWidth < limit ? maxWidth : limit,
            [&](int distance) { return CaptionHit(L->owner, edge + direction * distance, y); });
        int height = CaptionExtent(row, (int)(64 * scale),
            [&](int distance) { return CaptionHit(L->owner, outer, frame.top + distance); });
        bounds = { right ? edge - width : edge, frame.top, right ? edge : edge + width, frame.top + height };
    }
    return side;
}

// The strip covers custom-drawn buttons. A conventional title bar can have its buttons removed.
struct Layout { int w, h; float s; float firstX, cy; bool right, cover, replace, available; };

Layout LayoutFor(const Lights* L)
{
    Layout m;
    m.s = (float)GetDpiForWindow(L->owner) / 96.0f;
    PearBlock* b = Block();
    LONG position = b ? b->position : 2;
    m.right = position == 1 || (position != 0 && L->captionSide > 0);
    m.available = L->captionSide != 0 && (position != 1 || L->captionSide > 0);
    m.replace = m.available && (position != 0 || L->captionSide < 0);
    m.cover = m.replace && L->kind == 2;
    if (m.right || m.cover)
    {
        int full = (int)(RightH * m.s + 0.5f);
        int coverW = (int)((L->btnW > 0 ? L->btnW : RightW) * m.s + 0.5f);
        if ((!m.right || L->windowsFrame) && L->captionW > coverW) coverW = L->captionW;
        if (m.cover && !L->steam && L->buttonsW > coverW) coverW = L->buttonsW;   // never over anything but the app's own buttons
        m.w = m.cover ? coverW + L->extra : (int)(RightW * m.s + 0.5f);
        // As tall as the real bar, so the dots are centred in it on every app, DPI and window state. The strip starts 1 pixel down,
        // under the window's top border.
        m.h = full;
        if (m.cover && L->barH > 0) m.h = L->barH;
        else if (L->kind == 1 && L->capH > 1) m.h = L->capH - 1;
        else if (L->kind == 2 && L->barH > 0) m.h = L->barH;
        if (m.cover && (!m.right || L->windowsFrame) && L->captionH > m.h) m.h = L->captionH;
        // The height read from the screen can stop at an icon or a line inside the bar. The app's own buttons must never show under the
        // strip, so it always reaches the bottom of them.
        if (m.cover && L->buttonH > m.h) m.h = L->buttonH;
        m.firstX = m.right ? m.w - (RightMargin + Dot * 3 + Gap * 2) * m.s : PadX * m.s;
    }
    else
    {
        m.w = (int)(LeftW * m.s + 0.5f);
        m.h = (L->kind == 1 && L->capH > 0) ? L->capH
            : (L->kind == 2 && L->barH > 0) ? L->barH
            : (int)(BarH * m.s + 0.5f);
        m.firstX = PadX * m.s;
    }
    m.cy = m.h / 2.0f;
    return m;
}

// Where button b (0 close, 1 minimise, 2 zoom) sits in the row: red, yellow, green on the left like macOS;
// on the right green, yellow, red so that close is in the corner, where the Windows close button was.
int Slot(const Layout& m, int b) { return m.right ? 2 - b : b; }

bool OwnerIsActive(HWND owner)
{
    HWND fg = GetForegroundWindow();
    return fg && (fg == owner || GetAncestor(fg, GA_ROOTOWNER) == owner);
}

// Reads the colour of the title bar just inside the strip's inner edge.
// Three points one above the other, so a single glyph or tab edge does not decide the colour: the two that agree win.
// Returns false when there was nothing to see. Only reads: it can run on the watchdog's thread as well as the window's own.
// The same look also measures how tall the app's title bar is: going down the column, the bar ends where the colour changes (the
// toolbar or page below it). The strip must not be taller than that, or it covers part of the app (Discord's bar is only ~22 DIPs).
struct TitleBarLook { BYTE r, g, b; int barH; };

bool LookAtTitleBar(HWND owner, bool steam, int innerEdge, int stripTop, float s, bool right, TitleBarLook& seen)
{
    int inset = (int)(2 * s);
    int x = innerEdge + (right ? -inset : inset);
    // Only read the screen where this window really is on top. The Alt+Tab switcher, a menu or another window in front of the title
    // bar would give us its colour (dimmed, blurred) instead, and the strip would keep it until the next change.
    POINT probe = { x, stripTop + (int)(8 * s) };
    HWND top = GetAncestor(WindowFromPoint(probe), GA_ROOT);
    if (top != owner) return false;

    // The top of the window can be under something else (PearUI's own menu bar covers the first rows of a maximised window): the
    // colour has to come from the first row that really is this window.
    int startRow = 0;
    const int maxStart = (int)(14 * s);
    for (; startRow < maxStart; ++startRow)
    {
        POINT p = { x, stripTop + startRow };
        if (GetAncestor(WindowFromPoint(p), GA_ROOT) == owner) break;
    }
    if (startRow >= maxStart) return false;

    const int rows = (int)(60 * s + 0.5f);
    const int width = (int)(56 * s) + 1;   // include columns farther into the title bar to avoid sampling a single glyph
    // Measure only the rows that really are this window. Another window in front of the lower part of the block (a normal window over a
    // maximised one) has edges of its own, and its top border would pass for the line under the bar. Both ends of the block are checked.
    const int farX = right ? x - (width - 1) : x + (width - 1);
    int visibleRows = startRow;
    for (; visibleRows < rows; ++visibleRows)
    {
        POINT a = { x, stripTop + visibleRows }, b = { farX, stripTop + visibleRows };
        if (GetAncestor(WindowFromPoint(a), GA_ROOT) != owner || GetAncestor(WindowFromPoint(b), GA_ROOT) != owner) break;
    }
    if (visibleRows <= startRow) return false;   // nothing of this window is left to measure
    BITMAPINFO bi = {};
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = width;
    bi.bmiHeader.biHeight = -rows;
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;
    HDC screen = GetDC(nullptr);
    HDC mem = screen ? CreateCompatibleDC(screen) : nullptr;
    void* bits = nullptr;
    HBITMAP bmp = mem ? CreateDIBSection(mem, &bi, DIB_RGB_COLORS, &bits, nullptr, 0) : nullptr;
    bool ok = false;
    if (bmp && bits)
    {
        HGDIOBJ old = SelectObject(mem, bmp);
        ok = BitBlt(mem, 0, 0, width, rows, screen, right ? x - (width - 1) : x, stripTop, SRCCOPY) != FALSE;
        SelectObject(mem, old);
    }
    if (!ok)
    {
        if (bmp) DeleteObject(bmp);
        if (mem) DeleteDC(mem);
        if (screen) ReleaseDC(nullptr, screen);
        return false;
    }
    const TitleBarPixels px = { (const BYTE*)bits, width, visibleRows, right };
    auto atc = [&](int c, int j) { return TitleBarPixel(px, c, j); };
    auto at = [&](int j) { return atc(width - 1, j); };   // the column next to the strip: the title-bar colour comes from here

    int refRow = startRow + (int)(3 * s);
    int barH = MeasureTitleBarHeight(px, startRow, s, (int)(RightH * s + 0.5f), steam);
    int columns[4];
    TitleBarColumns(width, s, columns);

    // The title-bar colour is what the very top of the bar looks like. Further down there can be a label, a button or a search box with a
    // colour of its own (Steam's account chip), but the top few rows are bar all the way. Several exact matches are needed; a noisy bar
    // (Mica) falls back to the nearest column.
    auto same = [&](const BYTE* a, const BYTE* b) { return a[0] == b[0] && a[1] == b[1] && a[2] == b[2]; };
    const BYTE* pick = at(refRow);
    int best = 0;
    const int fromRow = startRow + (int)(2 * s), toRow = startRow + (int)(5 * s) + 1;
    for (int c : columns)
        for (int j = fromRow; j < toRow; ++j)
        {
            const BYTE* cand = atc(c, j);
            int count = 0;
            for (int c2 : columns)
                for (int j2 = fromRow; j2 < toRow; ++j2)
                    if (same(cand, atc(c2, j2))) ++count;
            if (count > best) { best = count; pick = cand; }
        }
    if (best < 4) pick = at(refRow);
    seen = { pick[2], pick[1], pick[0], barH };
    DeleteObject(bmp);
    DeleteDC(mem);
    ReleaseDC(nullptr, screen);
    return true;
}

bool LooksDifferent(const Lights* L, const TitleBarLook& seen)
{
    return seen.r != L->bgR || seen.g != L->bgG || seen.b != L->bgB || seen.barH != L->barH;
}

// Looks at the title bar and keeps what it saw. On the window's own thread. Returns true when the colour or the height changed.
bool SampleTitleBar(Lights* L, int innerEdge, int stripTop, float s, bool right)
{
    if (L->extra) return false;   // the strip covers the place we would look at while it is wide: the next look is after it settles
    TitleBarLook seen;
    if (!LookAtTitleBar(L->owner, L->steam, innerEdge, stripTop, s, right, seen)) return false;
    BYTE r = seen.r, g = seen.g, b = seen.b;
    BYTE* keep = L->active ? L->rememberedActive : L->rememberedInactive;
    keep[0] = r; keep[1] = g; keep[2] = b;
    (L->active ? L->haveActive : L->haveInactive) = true;
    bool changed = LooksDifferent(L, seen);
    L->bgR = r; L->bgG = g; L->bgB = b;
    L->barH = seen.barH;
    return changed;
}

void Paint(Lights* L, int x, int y)
{
    Layout m = LayoutFor(L);
    L->right = m.right;

    BITMAPINFO bi = {};
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = m.w;
    bi.bmiHeader.biHeight = -m.h;   // top-down
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;
    void* bits = nullptr;
    HDC mem = CreateCompatibleDC(nullptr);
    HBITMAP bmp = CreateDIBSection(mem, &bi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!mem || !bmp || !bits) { if (bmp) DeleteObject(bmp); if (mem) DeleteDC(mem); return; }
    HGDIOBJ old = SelectObject(mem, bmp);

    BYTE* px = (BYTE*)bits;
    int stride = m.w * 4;
    // Background: opaque in the title-bar colour when covering the Windows buttons; otherwise almost invisible, but not
    // fully, so the whole strip receives the pointer and the symbols can show while it is over any part of it.
    for (int j = 0; j < m.h; ++j)
        for (int i = 0; i < m.w; ++i)
        {
            BYTE* p = px + j * stride + i * 4;
            if (m.cover) { p[0] = L->bgB; p[1] = L->bgG; p[2] = L->bgR; p[3] = 255; }
            else { p[0] = p[1] = p[2] = 0; p[3] = 1; }
        }

    LONG_PTR st = GetWindowLongPtrW(L->owner, GWL_STYLE);
    bool active = L->active;
    bool dark = (L->bgR * 3 + L->bgG * 6 + L->bgB) / 10 < 110;
    bool can[3] = { true, (st & WS_MINIMIZEBOX) != 0, (st & WS_MAXIMIZEBOX) != 0 };

    static const Rgb live[3]  = { { 255, 95, 87 }, { 254, 188, 46 }, { 40, 200, 64 } };
    static const Rgb glyph[3] = { { 77, 0, 0 }, { 153, 87, 0 }, { 0, 101, 0 } };

    float r = Dot * m.s / 2;
    for (int b = 0; b < 3; ++b)
    {
        float cx = m.firstX + r + Slot(m, b) * (Dot + Gap) * m.s;
        Rgb fill = live[b];
        if (!active || !can[b])
            fill = dark ? Rgb{ 90, 90, 90 } : Rgb{ 198, 198, 198 };   // inactive or unavailable: grey, as on macOS
        if (L->down == b) { fill.r *= 0.78f; fill.g *= 0.78f; fill.b *= 0.78f; }
        bool symbol = L->groupHover && can[b] && active;

        int x0 = (int)(cx - r - 2), x1 = (int)(cx + r + 3), y0 = (int)(m.cy - r - 2), y1 = (int)(m.cy + r + 3);
        for (int j = y0 < 0 ? 0 : y0; j < y1 && j < m.h; ++j)
            for (int i = x0 < 0 ? 0 : x0; i < x1 && i < m.w; ++i)
            {
                float dx = i + 0.5f - cx, dy = j + 0.5f - m.cy;
                float d = Sqrt(dx * dx + dy * dy);
                float cov = Clamp01(r + 0.5f - d);
                if (cov <= 0) continue;
                Rgb c = fill;
                if (d > r - 0.9f * m.s) { c.r *= 0.88f; c.g *= 0.88f; c.b *= 0.88f; }   // thin darker rim, like the real ones
                BYTE* p = px + j * stride + i * 4;
                Put(p, c, cov);

                if (symbol)
                {
                    float u = dx / m.s, v = dy / m.s, g = 0;   // in DIPs from the centre
                    if (b == 0) g = Min(SegDist(u, v, -3.2f, -3.2f, 3.2f, 3.2f), SegDist(u, v, 3.2f, -3.2f, -3.2f, 3.2f));
                    else if (b == 1) g = SegDist(u, v, -3.4f, 0, 3.4f, 0);
                    if (b < 2) g = Clamp01(0.5f + (0.7f * 1.0f - g) * m.s);
                    else if (IsZoomed(L->owner))
                    {   // maximised: two small triangles pointing back in at the centre (macOS's "exit full screen")
                        float a1 = -(u + v) * 0.7071f, b1 = (v - u) * 0.7071f;
                        float m1 = Min(Min(3.6f - a1, a1 - 0.9f), (a1 - 0.9f) * 0.9f - Abs(b1));
                        float a2 = (u + v) * 0.7071f, b2 = (u - v) * 0.7071f;
                        float m2 = Min(Min(3.6f - a2, a2 - 0.9f), (a2 - 0.9f) * 0.9f - Abs(b2));
                        float in = m1 > m2 ? m1 : m2;
                        g = Clamp01(0.5f + in * m.s);
                    }
                    else
                    {   // two small triangles pointing at the corners
                        float t1 = Min(Min(u + 3.6f, v + 3.6f), -2.4f - (u + v)) * 0.7071f;
                        float t2 = Min(Min(3.6f - u, 3.6f - v), (u + v) - 2.4f) * 0.7071f;
                        float in = t1 > t2 ? t1 : t2;
                        g = Clamp01(0.5f + in * m.s);
                    }
                    if (g > 0) Put(p, glyph[b], g * cov);
                }
            }
    }

    // Match the window's rounded outer corner when the strip covers caption buttons, staying inside Windows 11's DWM border
    // (1px at 100% DPI, 2px at 150%/200% DPI, symmetric on top and side edges).
    int pref = 0;
    if (m.cover && !IsZoomed(L->owner) && SUCCEEDED(DwmGetWindowAttribute(L->owner, DWMWA_WINDOW_CORNER_PREFERENCE, &pref, sizeof(pref))) && pref != 1)
    {
        float rad = (pref == 3 ? 4.0f : 8.0f) * m.s;                  // 3 = the small curve some apps ask for
        int border = (int)(m.s + 0.5f);                               // 1px @100%, 2px @150%/200%
        if (border < 1) border = 1;
        float cutRad = rad - (float)border;                           // leave the native DWM corner border untouched
        float ccx = m.w - (rad - border), ccy = rad - border;         // the curve's centre, in the strip's own pixels
        for (int j = 0; j < (int)(rad + 2) && j < m.h; ++j)
            for (int i = (int)(ccx - 1); i < m.w; ++i)
            {
                if (i < 0) continue;
                float dx = i + 0.5f - ccx, dy = j + 0.5f - ccy;
                if (dx <= 0 || dy >= 0) continue;
                float cov = Clamp01(cutRad + 0.5f - Sqrt(dx * dx + dy * dy));
                if (cov >= 1) continue;
                int column = m.right ? i : m.w - 1 - i;
                BYTE* p = px + j * stride + column * 4;
                for (int c = 0; c < 4; ++c) p[c] = (BYTE)(p[c] * cov + 0.5f);
            }
    }

    POINT dst = { x, y }, src = { 0, 0 };
    SIZE size = { m.w, m.h };
    BLENDFUNCTION bf = { AC_SRC_OVER, 0, 255, AC_SRC_ALPHA };
    UpdateLayeredWindow(L->overlay, nullptr, &dst, &size, mem, &src, 0, &bf, ULW_ALPHA);

    SelectObject(mem, old);
    DeleteObject(bmp);
    DeleteDC(mem);
}

bool IsTopmost(HWND h) { return (GetWindowLongPtrW(h, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0; }

// The strip is an owned window, and Windows keeps owned windows above their owner. If an app moves its window with
// SWP_NOOWNERZORDER, the window goes over its own strip, and the app's own caption buttons show again until something else
// reorders the window. Put the strip back right above the window, in its band.
void KeepAboveOwner(Lights* L)
{
    const UINT flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
    bool ownerTop = IsTopmost(L->owner);
    if (IsTopmost(L->overlay) != ownerTop)
        SetWindowPos(L->overlay, ownerTop ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, flags);
    HWND above = GetWindow(L->owner, GW_HWNDPREV);
    if (above == L->overlay) return;
    // Just below whatever is above the app's window, so the strip stays behind any window in front of the app. If that is a topmost
    // window and the app's is not, at the top of the non-topmost band.
    HWND after = above && IsTopmost(above) == ownerTop ? above : (ownerTop ? HWND_TOPMOST : HWND_TOP);
    SetWindowPos(L->overlay, after, 0, 0, 0, 0, flags);
}

// Puts the strip where it belongs for the window's current place, or hides it.
void Reposition(Lights* L, bool resample = false)
{
    if (!L->owner || !L->overlay || L->probingCaption) return;
    if (!Enabled() || !IsWindowVisible(L->owner) || IsIconic(L->owner) || !Qualifies(L->owner))
    {
        ShowWindow(L->overlay, SW_HIDE);
        return;
    }
    // A new window of a Windows app (Calculator, Settings) starts hidden ("cloaked") and is revealed a moment later. A strip shown with
    // it is hidden along with it and appears in the very same frame as the window, so its own Windows buttons are never seen. Before
    // Windows has hidden it (a few milliseconds after it shows) the window is still blank, and a strip shown then would float over the
    // desktop: wait for that, but only for a moment: a window that is not hidden at all (Settings) gets its strip at once.
    if (L->hold)
    {
        int cloaked = 0;
        DwmGetWindowAttribute(L->owner, DWMWA_CLOAKED, &cloaked, sizeof(cloaked));
        if (cloaked)
        {
            // Windows hides the strip along with its window, but a moment after: wait for that before showing it.
            if (!L->wasCloaked) { L->wasCloaked = true; L->cloakedSince = GetTickCount64(); }
            if (GetTickCount64() - L->cloakedSince < 60)
            {
                ShowWindow(L->overlay, SW_HIDE);
                SetTimer(L->overlay, TimerResample, 70, nullptr);
                return;
            }
        }
        else if (L->wasCloaked || GetTickCount64() - L->born > 120) L->hold = false;   // revealed, or it is not hidden at all (Settings): a window like any other
        else
        {
            ShowWindow(L->overlay, SW_HIDE);
            SetTimer(L->overlay, TimerResample, 20, nullptr);
            return;
        }
    }
    RECT fb;
    if (FAILED(DwmGetWindowAttribute(L->owner, DWMWA_EXTENDED_FRAME_BOUNDS, &fb, sizeof(fb)))) GetWindowRect(L->owner, &fb);
    // A maximised window shows only the part inside the work area, but some windows (Store and other app frames) report frame bounds
    // that still include the invisible border beyond it: the strip would sit 8 pixels above the real title bar. Keep to the work area.
    if (IsZoomed(L->owner))
    {
        MONITORINFO mi = { sizeof(mi) };
        if (GetMonitorInfoW(MonitorFromWindow(L->owner, MONITOR_DEFAULTTONEAREST), &mi))
        {
            if (fb.top < mi.rcWork.top) fb.top = mi.rcWork.top;
            if (fb.left < mi.rcWork.left) fb.left = mi.rcWork.left;
            if (fb.right > mi.rcWork.right) fb.right = mi.rcWork.right;
        }
    }

    // During a resize, custom captions can lag behind the frame. Extend the cover towards the interior until it settles.
    int curW = fb.right - fb.left;
    if (!L->minW || curW < L->minW) L->minW = curW;
    if (curW > L->minW)
    {
        float sc = (float)GetDpiForWindow(L->owner) / 96.0f;
        int e = curW - L->minW + (int)(8 * sc), cap = (int)(1200 * sc);
        L->extra = e > cap ? cap : e;
        SetTimer(L->overlay, TimerResample, 90, nullptr);
    }
    else if (L->extra) { L->extra = 0; }

    // Who draws the title bar buttons? A normal window has a title bar of its own (non-client area) above its client area, and Windows
    // draws the buttons in it. A browser or an Electron app removes that and draws its title bar and buttons inside its client area
    // (the style bits still say "title bar", so they cannot tell). So: how far below the top of the window does the client area start?
    // Decided once, before we change anything.
    float scale = (float)GetDpiForWindow(L->owner) / 96.0f;
    if (!L->kind)
    {
        POINT origin = { 0, 0 };
        ClientToScreen(L->owner, &origin);
        wchar_t className[32] = {};
        GetClassNameW(L->owner, className, 32);
        L->appFrame = lstrcmpW(className, L"ApplicationFrameWindow") == 0;
        L->windowsFrame = L->appFrame || lstrcmpW(className, L"CabinetWClass") == 0;
        L->kind = !L->appFrame && (origin.y - fb.top) >= (int)(20 * scale) ? 1 : 2;
        // Steam squeezes its three window buttons (about 30 DIPs each) and puts its Big Picture button right next to them, so the
        // standard width would cover that button. Only Steam is narrower; every other app keeps the standard width.
        if (L->kind == 2 && lstrcmpW(className, L"SDL_app") == 0) { L->btnW = 98; L->steam = true; }
        // File Explorer and Store apps have the buttons Windows draws itself: each one sits in a 46-wide cell with a faint background of its
        // own, so the strip has to cover all 3 x 46 or the edge of the first cell shows next to it. (Chromium apps have no such cells and
        // their toolbar buttons sit right against the three, so they keep the narrower standard strip.)
        if (L->kind == 2 && L->windowsFrame) L->btnW = 140;
    }

    // Keep the measured side while WS_SYSMENU is removed, since DWM may then report no caption buttons.
    if (!L->sysStripped)
    {
        RECT bounds = {};
        L->probingCaption = true;
        L->captionSide = CaptionSide(L, fb, scale, bounds);
        L->probingCaption = false;
        if (!L->owner || !L->overlay) return;
        L->captionW = bounds.right <= bounds.left ? 0 :
            (L->captionSide > 0 ? fb.right - bounds.left : bounds.right - fb.left);
        L->captionH = bounds.bottom > bounds.top ? bounds.bottom - fb.top - 1 : 0;
    }

    // A title bar Windows draws: its visible height is exact from the geometry (the client area starts right under it). A maximised
    // window's bar is shorter than a restored one's (part of the frame is off the screen), and it differs with DPI and theme, so it is
    // read every time rather than assumed.
    if (L->kind == 1)
    {
        POINT origin = { 0, 0 };
        ClientToScreen(L->owner, &origin);
        float sc1 = (float)GetDpiForWindow(L->owner) / 96.0f;
        int cap = origin.y - fb.top, hi = (int)(48 * sc1);
        L->capH = cap < 0 ? 0 : (cap > hi ? hi : cap);
    }

    Layout m = LayoutFor(L);
    // Windows animates maximise and restore, and nothing tells us where the window is during it, so the strip that covers the
    // app's own buttons could only jump ahead of the window or stay behind (the Windows buttons showed for a moment). With the
    // animation off for this window, the window and the strip change place together. Only where the strip covers buttons.
    if (m.replace != L->noTransitions)
    {
        BOOL off = m.replace;
        DwmSetWindowAttribute(L->owner, DWMWA_TRANSITIONS_FORCEDISABLED, &off, sizeof(off));
        L->noTransitions = m.replace;
    }
    // A window with a normal title bar needs no cover: take the Windows buttons off it (what clearing WS_SYSMENU does) and the bar
    // stays clean, with only our three dots on it. Put them back when we let go or the layout changes.
    LONG_PTR st = GetWindowLongPtrW(L->owner, GWL_STYLE);
    bool nativeBar = m.replace && !m.cover;
    if (nativeBar && (st & WS_SYSMENU) && !L->sysStripped)
    {
        L->sysStripped = true;
        SetWindowLongPtrW(L->owner, GWL_STYLE, st & ~(LONG_PTR)WS_SYSMENU);
        SetWindowPos(L->owner, nullptr, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }
    else if (!nativeBar && L->sysStripped)
    {
        L->sysStripped = false;
        SetWindowLongPtrW(L->owner, GWL_STYLE, st | WS_SYSMENU);
        SetWindowPos(L->owner, nullptr, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    if (!m.available)
    {
        ShowWindow(L->overlay, SW_HIDE);
        return;
    }
    bool zoomed = IsZoomed(L->owner);
    int border = (int)(m.s + 0.5f);
    if (border < 1) border = 1;
    int insetX = (!zoomed && m.cover) ? border : 0;
    int insetY = m.replace ? ((!zoomed && m.cover) ? border : 1) : 0;
    int x = m.right ? fb.right - m.w - insetX : fb.left + (m.cover ? insetX : 1);
    int y = fb.top + insetY;
    // An app that draws its own bar is measured on screen, whatever the layout: on the left too the strip has to be as tall as the bar,
    // or the dots sit below its middle (a compact bar such as Discord's is only ~22 DIPs). The look is next to the app's own buttons:
    // inside the strip's inner edge when it covers them, left of where they are when the strip is on the other side.
    if ((m.cover || L->kind == 2) && (resample || m.right != L->right || !L->barH))
    {
        if (m.cover)
        {
            L->probingCaption = true;
            int height = CloseButtonHeight(L->owner, fb, m.s, L->captionSide > 0);
            int width = ButtonsWidth(L->owner, fb, m.s, L->captionSide > 0);
            L->probingCaption = false;
            if (!L->owner || !L->overlay) return;
            L->buttonsW = width > insetX ? width - insetX : 0;   // counted from the strip's outer edge
            m = LayoutFor(L);
            x = m.right ? fb.right - m.w - insetX : fb.left + insetX;
            L->buttonH = height > insetY ? height - insetY : 0;   // counted from the strip's top
            SampleTitleBar(L, m.right ? x : x + m.w, y, m.s, m.right);
        }
        else SampleTitleBar(L, fb.right - (L->btnW > 0 ? (int)(L->btnW * m.s + 0.5f) : (int)(RightW * m.s + 0.5f)), fb.top + 1, m.s, true);
        m = LayoutFor(L);   // the bar's height may have just been measured
    }
    // Hardly any of the bar is on screen (its top is under something, or the window is mid-animation): dots there would hang over
    // the app's content.
    if (m.h < (int)(14 * m.s))
    {
        ShowWindow(L->overlay, SW_HIDE);
        return;
    }

    Paint(L, x, y);
    if (!IsWindowVisible(L->overlay)) ShowWindow(L->overlay, SW_SHOWNOACTIVATE);
    KeepAboveOwner(L);
}
