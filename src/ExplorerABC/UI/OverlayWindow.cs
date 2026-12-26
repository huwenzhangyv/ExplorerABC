using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ExplorerABC;

/// <summary>
/// Borderless, transparent, non-activating top-level window that hosts the index bar.
/// It never takes focus from File Explorer: the window is created with WS_EX_NOACTIVATE and
/// WM_MOUSEACTIVATE is answered with MA_NOACTIVATE, so clicking or dragging the bar leaves
/// Explorer's foreground state and selection intact. It is deliberately NOT topmost: the
/// controller positions it directly above the attached Explorer window in z-order, so another
/// window above Explorer covers the bar instead of the bar floating over that window.
/// </summary>
public sealed class OverlayWindow : Window
{
    private readonly IndexBarControl _bar;
    private IntPtr _hwnd;
    private int _lastLeft, _lastTop, _lastWidth, _lastHeight;

    public IndexBarControl Bar => _bar;
    public IntPtr Handle => _hwnd;

    public OverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Manual;
        Focusable = false;
        IsTabStop = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;
        Width = 46;
        Height = 240;

        _bar = new IndexBarControl
        {
            AvailableHeight = 720,
            ShowDragBubble = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _bar.SetTheme(IndexBarTheme.Light);
        Content = _bar;

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => Log.Info("overlay window loaded");
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.AddNoActivateStyles(_hwnd);
        var source = HwndSource.FromHwnd(_hwnd);
        source?.AddHook(WndProc);
        Log.Info($"overlay hwnd=0x{_hwnd.ToInt64():X}");
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    /// <summary>Create the HWND off-screen, apply styles, and hide until the controller attaches.</summary>
    public void CreateOffscreen()
    {
        // The window must be shown once so WPF creates its layered HWND and composition target.
        Show();
        UpdateLayout();
        if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.AddNoActivateStyles(_hwnd);
            NativeMethods.Hide(_hwnd);
        }
    }

    public void ApplyTheme(IndexBarTheme theme)
    {
        if (_bar.Theme != theme) _bar.SetTheme(theme);
    }

    public void ShowAt(int left, int top, int width, int height, bool activateBar, IntPtr ownerHwnd)
    {
        if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd == IntPtr.Zero) return;
        _lastLeft = left; _lastTop = top; _lastWidth = width; _lastHeight = height;
        NativeMethods.SetAboveOwner(_hwnd, ownerHwnd, left, top, width, height, show: true);
        if (!activateBar)
        {
            NativeMethods.ShowNoActivate(_hwnd);
        }
    }

    /// <summary>
    /// Move/resize an already visible bar without showing or activating it.  Used by the live
    /// window-follow path at screen refresh rate; <see cref="ShowAt"/> is the show/attach path.
    /// It is re-inserted directly above the attached Explorer window so it stays in Explorer's
    /// z-order layer and does not jump above other apps while the window is dragged.
    /// </summary>
    public void SetBounds(int left, int top, int width, int height, IntPtr ownerHwnd)
    {
        if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd == IntPtr.Zero) return;
        _lastLeft = left; _lastTop = top; _lastWidth = width; _lastHeight = height;
        NativeMethods.SetAboveOwner(_hwnd, ownerHwnd, left, top, width, height, show: false);
    }

    /// <summary>
    /// Re-insert the visible bar directly above the attached Explorer window, e.g. when Explorer
    /// just came back to the foreground and was raised over the bar. Does not move, resize, show or
    /// activate it, and does not raise it above other windows that sit above Explorer.
    /// </summary>
    public void RaiseAbove(IntPtr ownerHwnd)
    {
        if (_hwnd == IntPtr.Zero || !NativeMethods.IsShown(_hwnd)) return;
        NativeMethods.SetAboveOwner(_hwnd, ownerHwnd, _lastLeft, _lastTop, _lastWidth, _lastHeight, show: false);
    }

    public void HideBar()
    {
        if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd != IntPtr.Zero) NativeMethods.Hide(_hwnd);
    }
}
