namespace ExplorerABC;

/// <summary>Physical-pixel rectangle of a top-level window (as returned by GetWindowRect).</summary>
public readonly record struct WindowRect(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;
}

/// <summary>Physical-pixel rectangle in screen coordinates (a UIA list/header rect).</summary>
public readonly record struct ScreenRect(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;
}

/// <summary>
/// Window-relative layout of the overlay, expressed in DIPs.  It is captured once, when the
/// bridge state is applied (the only time UIA geometry is read), and then re-used to follow the
/// Explorer window at 60 Hz while it is being moved/resized: the file list, scrollbar, empty
/// gutter and bar all move rigidly with the window, so the bar can be re-placed from the live
/// window rectangle without another expensive UIA round-trip.
/// </summary>
public sealed record ChromeCalibration
{
    /// <summary>List left edge relative to the window's left edge, in DIPs.</summary>
    public double ListLeft { get; init; }

    /// <summary>Distance from the list's right edge to the window's right edge, in DIPs.</summary>
    public double ListRight { get; init; }

    /// <summary>List top edge relative to the window's top edge, in DIPs.</summary>
    public double ListTop { get; init; }

    /// <summary>Distance from the list's bottom edge to the window's bottom edge, in DIPs.</summary>
    public double ListBottom { get; init; }

    /// <summary>Header bottom relative to the list top, in DIPs.</summary>
    public double HeaderOffset { get; init; }

    /// <summary>Right edge of the file rows relative to the window's left edge, in DIPs.</summary>
    public double RowRight { get; init; }

    /// <summary>Distance from the gutter's right edge to the window's right edge, in DIPs.</summary>
    public double GutterRight { get; init; }

    /// <summary>Distance from the bar window's left edge to the window's right edge, in DIPs.</summary>
    public double BarRightInset { get; init; }

    public double BarWidthDip { get; init; }
    public double PitchDip { get; init; }
    public double RowHeightDip { get; init; }
    public int ViewCount { get; init; }

    /// <summary>Horizontal distance between the gutter's right edge and the bar's left edge, in DIPs.</summary>
    public double BarGutterOffset => BarRightInset - GutterRight;
}

/// <summary>Result of re-computing the chrome placement for a live window rectangle.</summary>
public sealed record LiveLayout
{
    public bool Valid { get; init; }
    public string? InvalidReason { get; init; }
    public double Scale { get; init; }
    public double ListLeft { get; init; }
    public double ListTop { get; init; }
    public double ListWidth { get; init; }
    public double ListHeight { get; init; }
    public double ListHeightDip { get; init; }
    public double RowRight { get; init; }
    public double GutterRight { get; init; }
    public double Gap { get; init; }
    public double BarLeft { get; init; }
    public double BarTop { get; init; }
    public double BarWidth { get; init; }
    public double BarHeight { get; init; }
    public double BarHeightDip { get; init; }
    public ScrollMetrics? Metrics { get; init; }
}

/// <summary>
/// Pure geometry shared by the controller (live following), the QA scripts (via the controller's
/// QA state) and the unit tests.  Keeping it free of Win32/UIA makes the "does the bar stay glued
/// to the same spot of the window?" question testable without a desktop session.
/// </summary>
public static class OverlayLayout
{
    public const double MinGutterDip = 54.0;      // 46 DIP bar window + 8 DIP gap to the file columns
    public const double MinListHeightDip = 140.0; // below this the bar would be unusable
    public const double MinToastGutterDip = 322.0; // 50 (bar inset) + 8 + 256 toast + 8 margin
    public const double ToastGapDip = 8.0;
    public const double ToastEdgeDip = 8.0;
    public const double ToastWidthDip = 256.0;
    public const double ToastHeightDip = 36.0;
    public const double DefaultHeaderDip = 27.0;

    /// <summary>
    /// Capture the window-relative layout from a UIA state snapshot.  Returns null for degenerate
    /// input so the caller keeps the previous calibration instead of following nonsense.
    /// </summary>
    public static ChromeCalibration? TryCalibrate(
        WindowRect win,
        double scale,
        ScreenRect list,
        ScreenRect? header,
        double rowRight,
        double gutterRight,
        double barLeft,
        double barWidth,
        double pitch,
        double rowHeight,
        int viewCount)
    {
        if (scale < 0.5 || scale > 8.0) return null;
        if (win.W <= 0 || win.H <= 0) return null;
        if (list.W <= 0 || list.H <= 0) return null;
        if (barWidth <= 0 || pitch <= 0 || rowHeight <= 0) return null;
        if (viewCount <= 0) return null;

        double headerBottom = header is { } h ? h.Y + h.H : list.Y + DefaultHeaderDip * scale;
        return new ChromeCalibration
        {
            ListLeft = (list.X - win.X) / scale,
            ListRight = (win.Right - list.Right) / scale,
            ListTop = (list.Y - win.Y) / scale,
            ListBottom = (win.Bottom - list.Bottom) / scale,
            HeaderOffset = (headerBottom - list.Y) / scale,
            RowRight = (rowRight - win.X) / scale,
            GutterRight = (win.Right - gutterRight) / scale,
            BarRightInset = (win.Right - barLeft) / scale,
            BarWidthDip = barWidth / scale,
            PitchDip = pitch / scale,
            RowHeightDip = rowHeight / scale,
            ViewCount = viewCount,
        };
    }

    /// <summary>
    /// Re-place the bar for the current window rectangle.  Horizontal placement follows the
    /// window's right edge (so the bar stays in the empty gutter next to the scrollbar); vertical
    /// placement keeps it centred on the list (so it stays put when only the window height changes).
    /// When the gutter becomes too narrow or the list too short, the result is invalid with a
    /// reason instead of a position that would cover file names.
    /// </summary>
    public static LiveLayout ComputeLive(
        WindowRect win,
        double scale,
        ChromeCalibration calib,
        Func<double, double> desiredBarHeightFor)
    {
        if (scale < 0.5 || scale > 8.0) return Invalid("scale", scale);
        if (win.W <= 0 || win.H <= 0) return Invalid("window", scale);

        double listLeft = win.X + calib.ListLeft * scale;
        double listRight = win.Right - calib.ListRight * scale;
        double listTop = win.Y + calib.ListTop * scale;
        double listBottom = win.Bottom - calib.ListBottom * scale;
        double listWidth = listRight - listLeft;
        double listHeight = listBottom - listTop;

        if (listWidth <= 0 || listHeight <= 0) return Invalid("list", scale);
        double listHeightDip = listHeight / scale;
        if (listHeightDip < MinListHeightDip) return Invalid("too-short", scale);

        double rowRight = win.X + calib.RowRight * scale;
        double gutterRight = win.Right - calib.GutterRight * scale;
        double gap = gutterRight - rowRight;
        if (gap < MinGutterDip * scale) return Invalid("no-gutter", scale);

        double barWidth = Math.Round(calib.BarWidthDip * scale);
        double barHeightDip = Math.Max(0, desiredBarHeightFor(listHeightDip));
        double barHeight = Math.Round(barHeightDip * scale);
        double barLeft = Math.Round(gutterRight - calib.BarGutterOffset * scale);
        double barTop = Math.Round(listTop + (listHeight - barHeight) / 2.0);

        double headerBottom = listTop + calib.HeaderOffset * scale;
        var metrics = new ScrollMetrics(
            ListTop: listTop,
            ListBottom: listBottom,
            HeaderBottom: headerBottom,
            RowHeight: calib.RowHeightDip * scale,
            Pitch: calib.PitchDip * scale,
            Scale: scale,
            Count: Math.Max(1, calib.ViewCount));

        return new LiveLayout
        {
            Valid = true,
            Scale = scale,
            ListLeft = listLeft,
            ListTop = listTop,
            ListWidth = listWidth,
            ListHeight = listHeight,
            ListHeightDip = listHeightDip,
            RowRight = rowRight,
            GutterRight = gutterRight,
            Gap = gap,
            BarLeft = barLeft,
            BarTop = barTop,
            BarWidth = barWidth,
            BarHeight = barHeight,
            BarHeightDip = barHeightDip,
            Metrics = metrics,
        };
    }

    /// <summary>
    /// Toast position for the current live layout.  Horizontally it hugs the bar's left side;
    /// vertically it is centred on the target letter's row and kept inside the list area.
    /// <paramref name="rowCenterDip"/> is the letter's centre relative to the bar window top.
    /// </summary>
    public static (double Left, double Top) ComputeToast(
        LiveLayout live,
        double rowCenterDip,
        double toastWidthDip = ToastWidthDip,
        double toastHeightDip = ToastHeightDip)
    {
        if (!live.Valid) return (0, 0);
        double scale = live.Scale;
        double width = Math.Round(toastWidthDip * scale);
        double height = Math.Round(toastHeightDip * scale);
        double left = Math.Round(live.BarLeft - (toastWidthDip + ToastGapDip) * scale);
        double rowCenter = live.BarTop + rowCenterDip * scale;
        double minTop = live.ListTop + ToastEdgeDip * scale;
        double maxTop = live.ListTop + live.ListHeight - height - ToastEdgeDip * scale;
        double top = Math.Round(rowCenter - height / 2.0);
        if (top < minTop) top = minTop;
        if (maxTop >= minTop && top > maxTop) top = maxTop;
        return (left, top);
    }

    /// <summary>True when there is enough empty gutter for both the bar and the toast.</summary>
    public static bool ToastFits(in LiveLayout live) =>
        live.Valid && live.Gap >= MinToastGutterDip * live.Scale;

    private static LiveLayout Invalid(string reason, double scale) => new()
    {
        Valid = false,
        InvalidReason = reason,
        Scale = scale,
    };
}
