using System.Runtime.InteropServices;
using System.Text;

namespace ExplorerABC;

/// <summary>Small Win32 surface used by the overlay: window tracking, styles, placement and DPI.</summary>
internal static class NativeMethods
{
    public const int GWL_EXSTYLE = -20;

    public const long WS_EX_TOPMOST = 0x00000008L;
    public const long WS_EX_TOOLWINDOW = 0x00000080L;
    public const long WS_EX_APPWINDOW = 0x00040000L;
    public const long WS_EX_NOACTIVATE = 0x08000000L;
    public const long WS_EX_TRANSPARENT = 0x00000020L;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_HIDEWINDOW = 0x0080;
    public const uint SWP_NOOWNERZORDER = 0x0200;
    public const uint SWP_NOSENDCHANGING = 0x0400;

    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);

    public const uint GW_HWNDPREV = 3;

    public const int SW_HIDE = 0;
    public const int SW_SHOWNOACTIVATE = 4;

    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int MA_NOACTIVATE = 3;

    // WinEvent hooks: used to follow the Explorer window while the user drags it. The 15 ms timer in
    // WindowTracker is the safety net; these events give us the move on the same message pump turn
    // instead of waiting for the next tick.
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A;
    public const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    public const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
    public const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    public const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    public const uint GA_ROOT = 2;
    public const uint GW_OWNER = 4;

    public delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint dwEventThread, uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    public static IntPtr GetForeground() => GetForegroundWindow();

    public static uint GetWindowProcessId(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return 0;
        try
        {
            GetWindowThreadProcessId(hWnd, out uint pid);
            return pid;
        }
        catch
        {
            return 0;
        }
    }

    public static IntPtr GetRootWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            IntPtr root = GetAncestor(hWnd, GA_ROOT);
            return root != IntPtr.Zero ? root : hWnd;
        }
        catch
        {
            return hWnd;
        }
    }

    public static IntPtr GetOwnerWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return IntPtr.Zero;
        try { return GetWindow(hWnd, GW_OWNER); }
        catch { return IntPtr.Zero; }
    }

    public static IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, WinEventDelegate callback, uint processId)
    {
        try
        {
            return SetWinEventHook(eventMin, eventMax, IntPtr.Zero, callback, processId, 0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    public static void UnhookWinEventHook(IntPtr hook)
    {
        if (hook == IntPtr.Zero) return;
        try { UnhookWinEvent(hook); } catch { }
    }

    public static string GetWindowClass(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return string.Empty;
        try
        {
            var sb = new StringBuilder(128);
            int n = GetClassNameW(hWnd, sb, sb.Capacity);
            return n > 0 ? sb.ToString() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static bool IsExplorerWindow(IntPtr hWnd) =>
        hWnd != IntPtr.Zero && string.Equals(GetWindowClass(hWnd), "CabinetWClass", StringComparison.Ordinal);

    public static bool TryGetWindowRect(IntPtr hWnd, out RECT rect)
    {
        if (hWnd != IntPtr.Zero && GetWindowRect(hWnd, out rect)) return true;
        rect = default;
        return false;
    }

    public static bool IsAlive(IntPtr hWnd) => hWnd != IntPtr.Zero && IsWindow(hWnd);

    public static bool IsAlive(long hWnd) => hWnd != 0 && IsWindow(new IntPtr(hWnd));

    public static bool IsMinimized(IntPtr hWnd) => hWnd != IntPtr.Zero && IsIconic(hWnd);

    public static bool IsMinimized(long hWnd) => hWnd != 0 && IsIconic(new IntPtr(hWnd));

    public static bool IsShown(IntPtr hWnd) => hWnd != IntPtr.Zero && IsWindowVisible(hWnd);

    public static void AddNoActivateStyles(IntPtr hWnd)
    {
        long ex = GetWindowLongPtrW(hWnd, GWL_EXSTYLE).ToInt64();
        ex |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
        // Never WS_EX_TOPMOST: the bar belongs to the Explorer window's layer, not to the desktop
        // topmost band. Other windows above Explorer must be able to cover it.
        ex &= ~(WS_EX_APPWINDOW | WS_EX_TOPMOST);
        SetWindowLongPtrW(hWnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>
    /// Styles for the target toast: never activated, tool window, click-through, and not topmost so
    /// another window above Explorer covers it just like it covers the bar.
    /// </summary>
    public static void AddClickThroughStyles(IntPtr hWnd)
    {
        long ex = GetWindowLongPtrW(hWnd, GWL_EXSTYLE).ToInt64();
        ex |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT;
        ex &= ~(WS_EX_APPWINDOW | WS_EX_TOPMOST);
        SetWindowLongPtrW(hWnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>
    /// Position the bar/toast in the Explorer window's z-order layer, directly ABOVE the attached
    /// Explorer window but below anything that sits above Explorer. This keeps it above Explorer's
    /// client area and chrome while another app window above Explorer covers the bar (unlike the
    /// old HWND_TOPMOST placement, which floated the bar over other apps).
    ///
    /// Win32 detail: SetWindowPos(hWnd, hWndInsertAfter, ...) puts hWnd AFTER hWndInsertAfter in
    /// z-order (i.e. BELOW it). To land directly above the owner we insert after the window that
    /// currently precedes the owner; if that predecessor is topmost (or there is none) we use
    /// HWND_TOP, which puts the bar at the top of the normal band, still below topmost windows.
    /// If the owner itself is topmost (QA / user-pinned Explorer), the bar follows it into the
    /// topmost band so it remains visible above its owner; when the owner stops being topmost the
    /// bar is demoted again. The bar is never made topmost while the owner is normal.
    /// </summary>
    public static void SetAboveOwner(IntPtr hWnd, IntPtr ownerHwnd, int x, int y, int width, int height, bool show)
    {
        if (hWnd == IntPtr.Zero) return;
        uint flags = SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        if (show) flags |= SWP_SHOWWINDOW;

        long ownerEx = ownerHwnd != IntPtr.Zero ? GetWindowLongPtrW(ownerHwnd, GWL_EXSTYLE).ToInt64() : 0;
        bool ownerTopmost = ownerHwnd != IntPtr.Zero && (ownerEx & WS_EX_TOPMOST) != 0;
        if (ownerTopmost)
        {
            // Keep the bar in the topmost band, above its (topmost) owner. This is the only case
            // in which the bar is topmost; it mirrors the Explorer window the user pinned.
            SetWindowPos(hWnd, HWND_TOPMOST, x, y, width, height, flags);
            return;
        }

        long selfEx = GetWindowLongPtrW(hWnd, GWL_EXSTYLE).ToInt64();
        if ((selfEx & WS_EX_TOPMOST) != 0)
        {
            // Owner is no longer topmost: leave the topmost band first so the normal-band insert
            // below actually places the bar next to Explorer.
            SetWindowPos(hWnd, HWND_NOTOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }

        IntPtr insertAfter = IntPtr.Zero; // HWND_TOP = top of the normal (non-topmost) band
        if (ownerHwnd != IntPtr.Zero)
        {
            IntPtr prev = GetWindow(ownerHwnd, GW_HWNDPREV);
            if (prev != IntPtr.Zero)
            {
                if (prev == hWnd)
                {
                    // Already directly above the owner. Passing hWndInsertAfter == hWnd makes
                    // SetWindowPos a no-op for the position, so during a normal (non-topmost)
                    // window drag the bar stayed at its old spot and only jumped after release.
                    // Move/resize only and keep the current z-order.
                    SetWindowPos(hWnd, IntPtr.Zero, x, y, width, height, flags | SWP_NOZORDER);
                    return;
                }
                long prevEx = GetWindowLongPtrW(prev, GWL_EXSTYLE).ToInt64();
                if ((prevEx & WS_EX_TOPMOST) == 0) insertAfter = prev;
            }
        }
        SetWindowPos(hWnd, insertAfter, x, y, width, height, flags);
    }

    public static void ShowNoActivate(IntPtr hWnd)
    {
        if (hWnd != IntPtr.Zero) ShowWindow(hWnd, SW_SHOWNOACTIVATE);
    }

    public static void Hide(IntPtr hWnd)
    {
        if (hWnd != IntPtr.Zero) ShowWindow(hWnd, SW_HIDE);
    }

    public static double GetDpiScale(IntPtr hWnd)
    {
        try
        {
            uint dpi = hWnd != IntPtr.Zero ? GetDpiForWindow(hWnd) : 0;
            if (dpi < 72 || dpi > 960) return 1.0;
            return dpi / 96.0;
        }
        catch
        {
            return 1.0;
        }
    }

    /// <summary>Non-activating activation: used when the bar receives WM_MOUSEACTIVATE.</summary>
    public static IntPtr SendMouseActivate(IntPtr hWnd) =>
        SendMessageW(hWnd, WM_MOUSEACTIVATE, IntPtr.Zero, IntPtr.Zero);
}
