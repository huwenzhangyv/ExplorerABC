namespace ExplorerABC;

/// <summary>Measured geometry of the Explorer file list, in physical screen pixels.</summary>
public readonly record struct ScrollMetrics(
    double ListTop,
    double ListBottom,
    double HeaderBottom,
    double RowHeight,
    double Pitch,
    double Scale,
    int Count)
{
    public double ListHeight => ListBottom - ListTop;

    /// <summary>DIP value of the header bottom, for debugging.</summary>
    public double HeaderBottomDip => HeaderBottom / Scale;
}

/// <summary>
/// Converts a view index into Explorer's UIA vertical scroll percentage.
/// <para>
/// Explorer lays the list out in uniform rows. From measurements on this machine (106-row fixture,
/// 96 DPI, Details view): the first row's top sits 6 DIP below the header; row pitch is 28 DIP; row
/// height is 24 DIP; at scroll 0 the first row is at y=480 (header bottom 474 + 6); at scroll 100 the
/// last row is flush with the list bottom (list bottom 1221, last row 1197..1221). That gives a
/// scrollable range R = topY + pitch*(n-1) - (listBottom - rowH) = 2223 px for that fixture, and the
/// observed percent -> offset mapping is linear within <=5 px. Percent for row i to land on topY is
/// therefore pitch*i/R*100, clamped to 100 (the last rows cannot reach the top).
/// </para>
/// <para>
/// All inputs are physical pixels, so the same formula works at any monitor DPI; the 6 DIP top gap,
/// 28 DIP pitch and 24 DIP row height are scaled by <see cref="ScrollMetrics.Scale"/> (or replaced by
/// measured values from UIA).
/// </para>
/// </summary>
public static class ScrollMath
{
    public const double TopGapDip = 6.0;
    public const double FallbackHeaderDip = 27.0;
    public const double FallbackPitchDip = 28.0;
    public const double FallbackRowHeightDip = 24.0;

    /// <summary>Y of the first row's top when the list is scrolled to 0 (physical px).</summary>
    public static double TopY(in ScrollMetrics m) => m.HeaderBottom + TopGapDip * m.Scale;

    /// <summary>Total scrollable distance in pixels (0 when the list does not need to scroll).</summary>
    public static double ScrollableRange(in ScrollMetrics m)
    {
        if (m.Count <= 1) return 0.0;
        double lastRowTopAtTop = TopY(in m) + m.Pitch * (m.Count - 1);
        double lastRowTopAtBottom = m.ListBottom - m.RowHeight;
        return Math.Max(0.0, lastRowTopAtTop - lastRowTopAtBottom);
    }

    /// <summary>
    /// Scroll percent (0..100) that puts the row at <paramref name="viewIndex"/> at the top of the
    /// list, or as close as Explorer allows. Rows near the end clamp to 100 but remain visible.
    /// </summary>
    public static double PercentForViewIndex(in ScrollMetrics m, int viewIndex)
    {
        if (m.Count <= 1 || viewIndex <= 0) return 0.0;
        if (viewIndex >= m.Count) viewIndex = m.Count - 1;
        double range = ScrollableRange(in m);
        if (range <= 0.5) return 0.0;
        double targetOffset = m.Pitch * viewIndex; // row i on topY when scrolled by pitch*i
        return Math.Clamp(targetOffset / range * 100.0, 0.0, 100.0);
    }

    /// <summary>Predicted y of a row's top for a given UIA scroll percent (used by unit tests/QA).</summary>
    public static double RowTopAtPercent(in ScrollMetrics m, int viewIndex, double percent)
    {
        double range = ScrollableRange(in m);
        double offset = Math.Clamp(percent, 0.0, 100.0) / 100.0 * range;
        return TopY(in m) + m.Pitch * viewIndex - offset;
    }
}
