using System.Diagnostics;
using System.Windows.Threading;

namespace ExplorerABC;

internal sealed class WindowMoveEventArgs : EventArgs
{
    public WindowMoveEventArgs(WindowRect rect, double scale, bool fromWinEvent)
    {
        Rect = rect;
        Scale = scale;
        FromWinEvent = fromWinEvent;
    }

    public WindowRect Rect { get; }
    public double Scale { get; }
    public bool FromWinEvent { get; }
}

/// <summary>A system-level state hint that is not a rectangle change: foreground switch or minimize.</summary>
internal sealed class WindowSystemEventArgs : EventArgs
{
    public WindowSystemEventArgs(string reason, IntPtr hwnd)
    {
        Reason = reason;
        Hwnd = hwnd;
    }

    /// <summary>One of "foreground", "minimize-start", "minimize-end".</summary>
    public string Reason { get; }

    /// <summary>The window the event refers to; IntPtr.Zero for a foreground switch (read the foreground instead).</summary>
    public IntPtr Hwnd { get; }
}

/// <summary>
/// Follows the attached Explorer window's screen rectangle in real time.
/// <para>
/// Two mechanisms feed the same <see cref="Poll"/> path: out-of-context WinEvent hooks for
/// <c>EVENT_OBJECT_LOCATIONCHANGE</c> / <c>EVENT_SYSTEM_MOVESIZESTART</c> /
/// <c>EVENT_SYSTEM_MOVESIZEEND</c> (so the overlay is moved in the same turn as the window), and a
/// 15 ms DispatcherTimer safety net (in case a hook is unavailable or an event is missed). Only
/// <c>GetWindowRect</c> + <c>GetDpiForWindow</c> are called here — never UIA/COM — so the follow
/// loop cannot be blocked by the bridge or by Explorer's modal move/resize loop.
/// </para>
/// <para>
/// A move/resize counts as an "interaction" from the first rectangle change (or MOVESIZESTART)
/// until the rectangle has been quiet for <see cref="SettleMs"/> (or MOVESIZEEND arrives). The
/// controller pauses its expensive state polling while <see cref="IsInteracting"/> is true and
/// re-calibrates once <see cref="InteractionEnded"/> fires.
/// </para>
/// </summary>
internal sealed class WindowTracker : IDisposable
{
    private const int ObjIdWindow = 0;
    private const double SettleMs = 160.0;
    private const int PollIntervalMs = 15;

    private readonly DispatcherTimer _timer;
    private readonly NativeMethods.WinEventDelegate _winEventProc;
    private readonly List<IntPtr> _hooks = new();
    private IntPtr _foregroundHook;
    private uint _hookedPid;
    private IntPtr _hwnd;
    private WindowRect _lastRect;
    private double _lastScale = 1.0;
    private bool _hasRect;
    private bool _interacting;
    private long _lastChangeTicks;
    private bool _disposed;

    /// <summary>True while the attached window is being moved/resized (state polling is paused).</summary>
    public bool IsInteracting => _interacting;

    public IntPtr Target => _hwnd;

    /// <summary>Raised for every observed rectangle/DPI change of the attached window.</summary>
    public event EventHandler<WindowMoveEventArgs>? Moved;

    /// <summary>Raised when the quiet period after the last change expires (or MOVESIZEEND arrives).</summary>
    public event EventHandler? InteractionEnded;

    /// <summary>
    /// Raised quickly (out-of-context WinEvent, not a poll) when the foreground window changes or the
    /// attached Explorer window starts/ends minimizing. The controller can then hide the overlay in
    /// the same turn as the switch instead of waiting up to a 90 ms tick.
    /// </summary>
    public event EventHandler<WindowSystemEventArgs>? SystemStateChanged;

    public WindowTracker()
    {
        _winEventProc = OnWinEvent;
        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(PollIntervalMs),
        };
        _timer.Tick += (_, _) => Poll(fromEvent: false);

        // Foreground is owned by whichever process is active, so this one hook is global
        // (processId = 0) and stays installed for the tracker's whole lifetime.  All other hooks are
        // scoped to Explorer's process and only exist while attached.
        _foregroundHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
            _winEventProc, 0);
    }

    public void Attach(IntPtr hwnd)
    {
        if (_disposed || hwnd == IntPtr.Zero) return;
        if (_hwnd == hwnd && _timer.IsEnabled)
        {
            Seed();
            return;
        }

        DetachCore();
        _hwnd = hwnd;
        EnsureHooks(hwnd);
        Seed();
        _timer.Start();
        Log.Info($"window tracker attached hwnd=0x{hwnd.ToInt64():X} hooks={_hooks.Count}");
    }

    public void Detach()
    {
        if (_hwnd == IntPtr.Zero && _hooks.Count == 0 && !_timer.IsEnabled) return;
        DetachCore();
        Log.Info("window tracker detached");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        Unhook();
        NativeMethods.UnhookWinEventHook(_foregroundHook);
        _foregroundHook = IntPtr.Zero;
        _hwnd = IntPtr.Zero;
        _hasRect = false;
        _interacting = false;
    }

    private void DetachCore()
    {
        _timer.Stop();
        Unhook();
        _hwnd = IntPtr.Zero;
        _hasRect = false;
        _interacting = false;
        _lastChangeTicks = 0;
    }

    private void Seed()
    {
        _hasRect = false;
        _interacting = false;
        _lastChangeTicks = 0;
        if (_hwnd == IntPtr.Zero || !NativeMethods.IsAlive(_hwnd) || NativeMethods.IsMinimized(_hwnd)) return;
        if (!NativeMethods.TryGetWindowRect(_hwnd, out var r)) return;
        _lastRect = new WindowRect(r.Left, r.Top, r.Width, r.Height);
        _lastScale = NativeMethods.GetDpiScale(_hwnd);
        _hasRect = true;
    }

    private void EnsureHooks(IntPtr hwnd)
    {
        uint pid = NativeMethods.GetWindowProcessId(hwnd);
        if (pid == 0)
        {
            Unhook();
            return;
        }
        if (pid == _hookedPid && _hooks.Count > 0) return;

        Unhook();
        _hookedPid = pid;
        // Scope the hooks to Explorer's process only; the callback further filters on hwnd.
        IntPtr moveHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MOVESIZESTART, NativeMethods.EVENT_SYSTEM_MOVESIZEEND,
            _winEventProc, pid);
        if (moveHook != IntPtr.Zero) _hooks.Add(moveHook);
        IntPtr locationHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE, NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            _winEventProc, pid);
        if (locationHook != IntPtr.Zero) _hooks.Add(locationHook);
        IntPtr minimizeHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MINIMIZESTART, NativeMethods.EVENT_SYSTEM_MINIMIZEEND,
            _winEventProc, pid);
        if (minimizeHook != IntPtr.Zero) _hooks.Add(minimizeHook);
        Log.Info($"window tracker hooks pid={pid} installed={_hooks.Count}/3 foreground={(_foregroundHook != IntPtr.Zero ? 1 : 0)}");
    }

    private void Unhook()
    {
        foreach (IntPtr h in _hooks) NativeMethods.UnhookWinEventHook(h);
        _hooks.Clear();
        _hookedPid = 0;
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint eventThread, uint eventTime)
    {
        if (_disposed) return;

        if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND)
        {
            // Fires even when we are currently detached, so the controller can notice Explorer
            // coming back to the foreground without waiting for its next poll.
            RaiseSystemState("foreground", IntPtr.Zero);
            return;
        }
        if (_hwnd == IntPtr.Zero || hwnd != _hwnd) return;

        switch (eventType)
        {
            case NativeMethods.EVENT_SYSTEM_MOVESIZESTART:
                BeginInteraction();
                break;
            case NativeMethods.EVENT_SYSTEM_MOVESIZEEND:
                Poll(fromEvent: true);
                EndInteraction();
                break;
            case NativeMethods.EVENT_SYSTEM_MINIMIZESTART:
                RaiseSystemState("minimize-start", hwnd);
                break;
            case NativeMethods.EVENT_SYSTEM_MINIMIZEEND:
                RaiseSystemState("minimize-end", hwnd);
                break;
            case NativeMethods.EVENT_OBJECT_LOCATIONCHANGE:
                if (idObject != ObjIdWindow || idChild != 0) return;
                Poll(fromEvent: true);
                break;
        }
    }

    private void RaiseSystemState(string reason, IntPtr hwnd)
    {
        try { SystemStateChanged?.Invoke(this, new WindowSystemEventArgs(reason, hwnd)); }
        catch (Exception ex) { Log.Error("system state handler failed", ex); }
    }

    private void BeginInteraction()
    {
        if (_interacting) return;
        _interacting = true;
        _lastChangeTicks = Stopwatch.GetTimestamp();
        Log.Info("window interaction start (movesize)");
    }

    private void Poll(bool fromEvent)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        if (!NativeMethods.IsAlive(_hwnd))
        {
            if (_interacting) EndInteraction();
            return;
        }
        if (NativeMethods.IsMinimized(_hwnd))
        {
            // The controller hides on its next tick; the restore will look like a rectangle change.
            if (_interacting) EndInteraction();
            return;
        }
        if (!NativeMethods.TryGetWindowRect(_hwnd, out var r)) return;
        double scale = NativeMethods.GetDpiScale(_hwnd);
        var rect = new WindowRect(r.Left, r.Top, r.Width, r.Height);

        if (!_hasRect)
        {
            _lastRect = rect;
            _lastScale = scale;
            _hasRect = true;
            _lastChangeTicks = Stopwatch.GetTimestamp();
            return;
        }

        bool changed = rect != _lastRect || Math.Abs(scale - _lastScale) > 0.001;
        if (changed)
        {
            _lastRect = rect;
            _lastScale = scale;
            _lastChangeTicks = Stopwatch.GetTimestamp();
            if (!_interacting)
            {
                _interacting = true;
                Log.Info($"window interaction start at {rect.X},{rect.Y} {rect.W}x{rect.H} scale={scale:0.##} ({Source(fromEvent)})");
            }
            try { Moved?.Invoke(this, new WindowMoveEventArgs(rect, scale, fromEvent)); }
            catch (Exception ex) { Log.Error("window move handler failed", ex); }
            return;
        }

        if (_interacting && ElapsedMs(_lastChangeTicks) >= SettleMs)
        {
            EndInteraction();
        }
    }

    private void EndInteraction()
    {
        if (!_interacting) return;
        _interacting = false;
        Log.Info("window interaction end");
        try { InteractionEnded?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { Log.Error("window settle handler failed", ex); }
    }

    private static string Source(bool fromEvent) => fromEvent ? "event" : "timer";

    private static double ElapsedMs(long sinceTicks) =>
        (Stopwatch.GetTimestamp() - sinceTicks) * 1000.0 / Stopwatch.Frequency;
}
