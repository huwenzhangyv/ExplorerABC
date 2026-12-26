using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ExplorerABC;

/// <summary>
/// A small, non-activating, click-through toast that tells the user where a letter jump landed.
/// <para>
/// It exists because a letter whose first item sits near the end of the list cannot be scrolled to
/// the top: Explorer clamps the scroll at 100%, so the target row is visible but not at the top edge.
/// The toast shows <c>letter · target name</c> next to the bar so the jump is still unambiguous.
/// It is a separate top-level window with WS_EX_NOACTIVATE | WS_EX_TRANSPARENT, so it never takes
/// focus, never blocks a click or drag, and never covers the file-name columns (it is only shown
/// when the empty gutter is wide enough for it).
/// </para>
/// </summary>
public sealed class TargetToastWindow : Window
{
    public const double WidthDip = 256.0;
    public const double HeightDip = 36.0;

    private readonly Border _card;
    private readonly Border _badge;
    private readonly TextBlock _letterText;
    private readonly TextBlock _nameText;
    private readonly DispatcherTimer _timer;
    private IntPtr _hwnd;
    private bool _visible;
    private int _lastLeft, _lastTop, _lastWidth, _lastHeight;

    public IntPtr Handle => _hwnd;

    /// <summary>Raised when the toast hides itself because its display time elapsed.</summary>
    public event EventHandler? Dismissed;

    public TargetToastWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        // Not topmost: the controller inserts the toast directly above the attached Explorer window
        // in z-order, so other windows above Explorer cover it (same layer as the bar).
        Topmost = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Manual;
        Focusable = false;
        IsTabStop = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;
        Width = WidthDip;
        Height = HeightDip;

        _letterText = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        _badge = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(7),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)),
            Child = _letterText,
        };
        _nameText = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6)),
        };

        var grid = new Grid { Margin = new Thickness(8, 0, 11, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_badge, 0);
        Grid.SetColumn(_nameText, 1);
        grid.Children.Add(_badge);
        grid.Children.Add(_nameText);

        _card = new Border
        {
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x2A, 0x2C, 0x31)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x3F, 0x46)),
            Child = grid,
        };
        Content = _card;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2400) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            bool wasVisible = _visible;
            HideToast();
            if (wasVisible)
            {
                try { Dismissed?.Invoke(this, EventArgs.Empty); }
                catch { }
            }
        };

        SourceInitialized += OnSourceInitialized;
        Closed += (_, _) => _timer.Stop();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.AddClickThroughStyles(_hwnd);
    }

    /// <summary>Create the HWND off-screen and hide it until the first toast is shown.</summary>
    public void CreateOffscreen()
    {
        // Showing once is required for WPF to create the layered HWND; it is at -32000 and never
        // activates (ShowActivated = false, WS_EX_NOACTIVATE, plus ShowNoActivate below).
        Show();
        UpdateLayout();
        if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.AddClickThroughStyles(_hwnd);
            NativeMethods.Hide(_hwnd);
        }
    }

    public void ApplyTheme(IndexBarTheme theme, Color accent)
    {
        var accentOpaque = Color.FromRgb(accent.R, accent.G, accent.B);
        _badge.Background = new SolidColorBrush(accentOpaque);
        if (theme == IndexBarTheme.Dark)
        {
            _card.Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x2A, 0x2C, 0x31));
            _card.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x3F, 0x46));
            _nameText.Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6));
        }
        else
        {
            _card.Background = new SolidColorBrush(Color.FromArgb(0xF7, 0xFF, 0xFF, 0xFF));
            _card.BorderBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD7, 0xDE));
            _nameText.Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x28));
        }
    }

    public void ShowToast(char letter, string targetName, int left, int top, int widthPx, int heightPx,
        IndexBarTheme theme, Color accent, IntPtr ownerHwnd)
    {
        if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd == IntPtr.Zero) return;
        _letterText.Text = letter.ToString();
        _nameText.Text = targetName;
        ApplyTheme(theme, accent);
        _lastLeft = left; _lastTop = top; _lastWidth = widthPx; _lastHeight = heightPx;
        NativeMethods.SetAboveOwner(_hwnd, ownerHwnd, left, top, widthPx, heightPx, show: true);
        NativeMethods.ShowNoActivate(_hwnd);
        _visible = true;
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>
    /// Move an already visible toast without resetting its remaining display time (used while the
    /// Explorer window is dragged).  Does nothing when the toast is hidden.
    /// </summary>
    public void Reposition(int left, int top, int widthPx, int heightPx, IntPtr ownerHwnd)
    {
        if (!_visible || _hwnd == IntPtr.Zero) return;
        _lastLeft = left; _lastTop = top; _lastWidth = widthPx; _lastHeight = heightPx;
        NativeMethods.SetAboveOwner(_hwnd, ownerHwnd, left, top, widthPx, heightPx, show: true);
    }

    /// <summary>Re-insert a visible toast directly above the attached Explorer window (after Explorer is raised).</summary>
    public void RaiseAbove(IntPtr ownerHwnd)
    {
        if (!_visible || _hwnd == IntPtr.Zero) return;
        NativeMethods.SetAboveOwner(_hwnd, ownerHwnd, _lastLeft, _lastTop, _lastWidth, _lastHeight, show: false);
    }

    public void HideToast()
    {
        _timer.Stop();
        if (_hwnd == IntPtr.Zero) return;
        if (!_visible) { NativeMethods.Hide(_hwnd); return; }
        _visible = false;
        NativeMethods.Hide(_hwnd);
    }
}
