namespace ExplorerABC.Tests;

/// <summary>
/// Unit tests for <see cref="ScrollMath"/>, the scroll model behind the letter-bar drag mapping.
/// <para>
/// The calibration used throughout is the real 96-DPI, 106-row fixture reported by a running
/// Explorer window: list top 474, list bottom 1221, header bottom 474, row height 24, pitch 28,
/// scale 1.0. That yields a top row at 480 (the 6 DIP gap) and a 2223 px scrollable range.
/// </para>
/// </summary>
public class ScrollMathTests
{
    // 96 DPI, 106 rows, as measured in the real window.
    private static ScrollMetrics Cal(int count = 106) => new(
        ListTop: 474, ListBottom: 1221, HeaderBottom: 474, RowHeight: 24, Pitch: 28, Scale: 1.0, Count: count);

    // The same window at 150% display scaling: every geometry value is 1.5x, pitch and row height
    // included, so all scroll percentages are scale-invariant.
    private static ScrollMetrics Cal150(int count = 106) => new(
        ListTop: 711, ListBottom: 1831.5, HeaderBottom: 711, RowHeight: 36, Pitch: 42, Scale: 1.5, Count: count);

    private static void AssertClose(double expected, double actual, double tolerance = 1e-9)
    {
        Assert.True(
            Math.Abs(expected - actual) <= tolerance,
            $"expected {expected:R}, actual {actual:R}, difference {Math.Abs(expected - actual):R} > {tolerance:R}");
    }

    // ---------------------------------------------------------------------------------------------
    // Constants and metrics helpers
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Constants_AreTheDocumentedDipValues()
    {
        Assert.Equal(6.0, ScrollMath.TopGapDip);
        Assert.Equal(27.0, ScrollMath.FallbackHeaderDip);
        Assert.Equal(28.0, ScrollMath.FallbackPitchDip);
        Assert.Equal(24.0, ScrollMath.FallbackRowHeightDip);
    }

    [Fact]
    public void Metrics_ListHeight_AndHeaderBottomDip_AreDerivedFromTheGeometry()
    {
        ScrollMetrics cal = Cal();
        Assert.Equal(747.0, cal.ListHeight);        // 1221 - 474
        Assert.Equal(474.0, cal.HeaderBottomDip);   // 474 / 1.0

        ScrollMetrics cal150 = Cal150();
        Assert.Equal(1120.5, cal150.ListHeight);    // 1831.5 - 711
        Assert.Equal(474.0, cal150.HeaderBottomDip); // 711 / 1.5
    }

    [Fact]
    public void Metrics_IsAValueType_WithWithSupport()
    {
        ScrollMetrics original = Cal();
        ScrollMetrics changed = original with { Count = 10, Pitch = 30 };

        Assert.Equal(106, original.Count);
        Assert.Equal(28, original.Pitch);
        Assert.Equal(10, changed.Count);
        Assert.Equal(30, changed.Pitch);
        Assert.Equal(original.ListBottom, changed.ListBottom);
        Assert.Equal(original, original with { });   // structural equality
    }

    // ---------------------------------------------------------------------------------------------
    // TopY / ScrollableRange
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void TopY_IsHeaderBottomPlusSixDipScaled()
    {
        Assert.Equal(480.0, ScrollMath.TopY(Cal()));       // 474 + 6 * 1.0
        Assert.Equal(720.0, ScrollMath.TopY(Cal150()));    // 711 + 6 * 1.5
        Assert.Equal(106.0, ScrollMath.TopY(new ScrollMetrics(0, 1000, 100, 20, 25, 1.0, 10)));
        Assert.Equal(109.0, ScrollMath.TopY(new ScrollMetrics(0, 1500, 100, 30, 37.5, 1.5, 10)));
    }

    [Fact]
    public void ScrollableRange_106Rows_Is2223()
    {
        // Top row 480; the last row's top may travel from 480 (top) to 1221 - 24 = 1197 (bottom).
        // lastRowTopAtTop = 480 + 28 * 105 = 3420; 3420 - 1197 = 2223.
        Assert.Equal(2223.0, ScrollMath.ScrollableRange(Cal()));
        Assert.Equal(3334.5, ScrollMath.ScrollableRange(Cal150()));   // 1.5x at 150% DPI
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(26)]
    public void ScrollableRange_UpTo26Rows_IsZero_NoScrollingNeeded(int count)
    {
        // 106-row calibration list height: 26 rows are 26 * 28 = 728 <= 747, so the last row already
        // fits above the list bottom even with the top row at the top.
        Assert.Equal(0.0, ScrollMath.ScrollableRange(Cal(count)));
    }

    [Fact]
    public void ScrollableRange_JustOverTheFitThreshold_IsSmallButPositive()
    {
        // 27 * 28 = 756; 756 - 28 (last row's top at bottom) -> range = 756 - (24 + 6) = ... verify via formula:
        // lastRowTopAtTop = 480 + 28 * 26 = 1208; lastRowTopAtBottom = 1221 - 24 = 1197; range = 11.
        Assert.Equal(11.0, ScrollMath.ScrollableRange(Cal(27)));
        Assert.Equal(39.0, ScrollMath.ScrollableRange(Cal(28)));   // 480 + 756 - 1197
        Assert.Equal(67.0, ScrollMath.ScrollableRange(Cal(29)));
        Assert.Equal(95.0, ScrollMath.ScrollableRange(Cal(30)));
        Assert.Equal(375.0, ScrollMath.ScrollableRange(Cal(40)));  // 480 + 1092 - 1197
    }

    [Fact]
    public void ScrollableRange_IsClampedAtZero_ForShortLists()
    {
        // A 3-row list in a tall window would give a negative range; it is clamped to zero.
        var tall = new ScrollMetrics(0, 2000, 100, 20, 28, 1.0, 3);
        Assert.Equal(0.0, ScrollMath.ScrollableRange(tall));

        // A range that is merely tiny is not clamped by ScrollableRange itself: 0.5 and 0.4 are
        // returned as-is; it is PercentForViewIndex that treats range <= 0.5 as "not scrollable".
        // (HeaderBottom 474 -> TopY 480; ListBottom 531.5 -> last row at bottom = 507.5; range = 0.5.)
        Assert.Equal(0.5, ScrollMath.ScrollableRange(new ScrollMetrics(480, 531.5, 474, 24, 28, 1.0, 2)));
        AssertClose(0.4, ScrollMath.ScrollableRange(new ScrollMetrics(480, 531.6, 474, 24, 28, 1.0, 2)));
    }

    // ---------------------------------------------------------------------------------------------
    // PercentForViewIndex: the 96 DPI 106-row calibration
    // ---------------------------------------------------------------------------------------------

    [Theory]
    // row -> expected % = 28 * row / 2223 * 100, clamped to [0, 100]
    [InlineData(0, 0.0)]
    [InlineData(1, 1.2595591542959963)]
    [InlineData(8, 10.07647323436797)]
    [InlineData(15, 18.893387314439948)]
    [InlineData(48, 60.45883940620783)]
    [InlineData(63, 79.35222672064778)]
    [InlineData(78, 98.24561403508773)]
    [InlineData(79, 99.50517318938371)]
    [InlineData(80, 100.0)]     // past the last scrollable offset -> clamped
    [InlineData(100, 100.0)]
    [InlineData(102, 100.0)]
    [InlineData(105, 100.0)]
    public void PercentForViewIndex_106Rows_MatchesCalibration(int viewIndex, double expected)
    {
        AssertClose(expected, ScrollMath.PercentForViewIndex(Cal(), viewIndex));
    }

    [Fact]
    public void PercentForViewIndex_KeyFixtureTargets_M_And_A_And_ClampedZ()
    {
        ScrollMetrics cal = Cal();

        // The three figures the fixture/task refers to:
        double m = ScrollMath.PercentForViewIndex(cal, 63);   // M (Mike.txt)
        double a = ScrollMath.PercentForViewIndex(cal, 8);    // A (Ａfullwidth.txt)
        double z = ScrollMath.PercentForViewIndex(cal, 102);  // Z (Zulu.txt, Han-block first Z at 102)

        AssertClose(79.35, m, 0.01);
        AssertClose(10.08, a, 0.01);
        Assert.Equal(100.0, z);
        AssertClose(79.35222672064778, m);
        AssertClose(10.07647323436797, a);
    }

    [Fact]
    public void PercentForViewIndex_IsLinearForScrollableRows_ThenClampsAt100()
    {
        ScrollMetrics cal = Cal();

        // Rows 0..79 are reachable: 28 * i <= 2223 for i <= 79.39...
        foreach (int i in new[] { 1, 2, 3, 8, 15, 48, 63, 78, 79 })
            AssertClose(28.0 * i / 2223.0 * 100.0, ScrollMath.PercentForViewIndex(cal, i));

        foreach (int i in new[] { 80, 81, 90, 100, 102, 105, 106, 200 })
            Assert.Equal(100.0, ScrollMath.PercentForViewIndex(cal, i));

        // Monotonic non-decreasing across the whole range.
        double previous = -1;
        for (int i = 0; i <= 105; i++)
        {
            double pct = ScrollMath.PercentForViewIndex(cal, i);
            Assert.True(pct >= previous, $"percent must not decrease: row {i} gave {pct}, previous {previous}");
            Assert.InRange(pct, 0.0, 100.0);
            previous = pct;
        }
    }

    [Fact]
    public void PercentForViewIndex_ClampsAtZero_ForZeroAndNegativeIndices()
    {
        ScrollMetrics cal = Cal();

        Assert.Equal(0.0, ScrollMath.PercentForViewIndex(cal, 0));
        Assert.Equal(0.0, ScrollMath.PercentForViewIndex(cal, -1));
        Assert.Equal(0.0, ScrollMath.PercentForViewIndex(cal, -100));
        Assert.Equal(0.0, ScrollMath.PercentForViewIndex(cal, int.MinValue));

        // Index past the end is clamped to the last row's offset before computing (Count - 1).
        Assert.Equal(ScrollMath.PercentForViewIndex(cal, 105), ScrollMath.PercentForViewIndex(cal, 106));
        Assert.Equal(ScrollMath.PercentForViewIndex(cal, 105), ScrollMath.PercentForViewIndex(cal, int.MaxValue));
    }

    [Fact]
    public void PercentForViewIndex_IsScaleInvariant_At150PercentDpi()
    {
        // All geometry and the pitch scale by 1.5, so the percentage is identical to 100% DPI.
        ScrollMetrics cal = Cal();
        ScrollMetrics cal150 = Cal150();

        foreach (int i in new[] { 1, 8, 15, 48, 63, 78, 79, 80, 100, 102, 105 })
        {
            AssertClose(
                ScrollMath.PercentForViewIndex(cal, i),
                ScrollMath.PercentForViewIndex(cal150, i),
                tolerance: 1e-9);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // PercentForViewIndex: degenerate views (0, 1, short lists, tiny range)
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void PercentForViewIndex_ZeroOrOneRow_IsAlwaysZero(int count)
    {
        ScrollMetrics m = Cal(count);

        Assert.Equal(0.0, ScrollMath.ScrollableRange(m));
        Assert.Equal(0.0, ScrollMath.PercentForViewIndex(m, 0));
        Assert.Equal(0.0, ScrollMath.PercentForViewIndex(m, 1));
        Assert.Equal(0.0, ScrollMath.PercentForViewIndex(m, 5));
        Assert.Equal(0.0, ScrollMath.PercentForViewIndex(m, -1));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(26)]
    public void PercentForViewIndex_ShortLists_RangeIsZero_SoEveryIndexIsZero(int count)
    {
        ScrollMetrics m = Cal(count);

        Assert.Equal(0.0, ScrollMath.ScrollableRange(m));
        for (int i = -1; i <= count + 2; i++)
            Assert.Equal(0.0, ScrollMath.PercentForViewIndex(m, i));
    }

    [Fact]
    public void PercentForViewIndex_ShortListWithSmallPositiveRange_StillMapsLinearly()
    {
        // 27 rows: range 11. Row 1 -> 28 / 11 * 100 = 254.5...%, clamped to 100; the last row too.
        ScrollMetrics m27 = Cal(27);
        Assert.Equal(11.0, ScrollMath.ScrollableRange(m27));
        Assert.Equal(0.0, ScrollMath.PercentForViewIndex(m27, 0));
        Assert.Equal(100.0, ScrollMath.PercentForViewIndex(m27, 1));
        Assert.Equal(100.0, ScrollMath.PercentForViewIndex(m27, 26));

        // 28 rows: range 39 -> row 1 is 28/39*100 = 71.79...%.
        ScrollMetrics m28 = Cal(28);
        AssertClose(2800.0 / 39.0, ScrollMath.PercentForViewIndex(m28, 1));
        Assert.Equal(100.0, ScrollMath.PercentForViewIndex(m28, 2));

        // 29 rows: range 67 -> row 1 is 28/67*100 = 41.79...%, row 2 is 56/67*100 = 83.58...%,
        // and row 3 (84 > 67) is the first clamped row.
        ScrollMetrics m29 = Cal(29);
        AssertClose(2800.0 / 67.0, ScrollMath.PercentForViewIndex(m29, 1));
        AssertClose(5600.0 / 67.0, ScrollMath.PercentForViewIndex(m29, 2));
        Assert.Equal(100.0, ScrollMath.PercentForViewIndex(m29, 3));

        // 30 rows: range 95 -> row 1 is 28/95*100 = 29.47...%.
        ScrollMetrics m30 = Cal(30);
        AssertClose(2800.0 / 95.0, ScrollMath.PercentForViewIndex(m30, 1));
        Assert.Equal(100.0, ScrollMath.PercentForViewIndex(m30, 4));   // 112/95 > 1
        AssertClose(2800.0 / 95.0, ScrollMath.PercentForViewIndex(m30, 1));   // row 1 only

        // 40 rows: range 375 -> row 1 is 28/375*100 = 7.466...%.
        ScrollMetrics m40 = Cal(40);
        AssertClose(2800.0 / 375.0, ScrollMath.PercentForViewIndex(m40, 1));
        AssertClose(28.0 * 13 / 375.0 * 100.0, ScrollMath.PercentForViewIndex(m40, 13));
        Assert.Equal(100.0, ScrollMath.PercentForViewIndex(m40, 14));   // 392/375 > 1
    }

    [Fact]
    public void PercentForViewIndex_RangeAtTheHalfPixelGuard_ReturnsZero_ButOnePixelRangeScrolls()
    {
        // HeaderBottom 474 -> TopY 480; Count 2 -> lastRowTopAtTop = 508.
        // ListBottom 531.5 -> last row at bottom = 507.5 -> range 0.5 (<= 0.5): guarded to 0.0.
        var half = new ScrollMetrics(480, 531.5, 474, 24, 28, 1.0, 2);
        Assert.Equal(0.5, ScrollMath.ScrollableRange(half));
        Assert.Equal(0.0, ScrollMath.PercentForViewIndex(half, 1));

        // ListBottom 531.6 -> range 0.4, also guarded.
        var under = new ScrollMetrics(480, 531.6, 474, 24, 28, 1.0, 2);
        AssertClose(0.4, ScrollMath.ScrollableRange(under));
        Assert.Equal(0.0, ScrollMath.PercentForViewIndex(under, 1));

        // ListBottom 531.0 -> range 1.0 (> 0.5): row 1 maps to 28/1*100, clamped to 100.
        var one = new ScrollMetrics(480, 531.0, 474, 24, 28, 1.0, 2);
        Assert.Equal(1.0, ScrollMath.ScrollableRange(one));
        Assert.Equal(100.0, ScrollMath.PercentForViewIndex(one, 1));
    }

    // ---------------------------------------------------------------------------------------------
    // RowTopAtPercent: target alignment (row lands exactly on the top gap line)
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(1, 1.2595591542959963)]
    [InlineData(8, 10.07647323436797)]
    [InlineData(15, 18.893387314439948)]
    [InlineData(48, 60.45883940620783)]
    [InlineData(63, 79.35222672064778)]
    [InlineData(78, 98.24561403508773)]
    [InlineData(79, 99.50517318938371)]
    public void RowTopAtPercent_ItsOwnPercent_PutsTheRowExactlyOnTheTopLine(int viewIndex, double percent)
    {
        ScrollMetrics cal = Cal();
        double pct = ScrollMath.PercentForViewIndex(cal, viewIndex);

        // Round-trip through the stored percentage (as the drag path does): row top == TopY (480).
        AssertClose(480.0, ScrollMath.RowTopAtPercent(cal, viewIndex, pct));
        AssertClose(480.0, ScrollMath.RowTopAtPercent(cal, viewIndex, percent));   // exact expected percent too
    }

    [Fact]
    public void RowTopAtPercent_Targets_M_A_Z_AlignToTheTopLine()
    {
        ScrollMetrics cal = Cal();

        // M (view index 63): 79.35% puts Mike.txt's row top at 480.
        AssertClose(480.0, ScrollMath.RowTopAtPercent(cal, 63, 79.35222672064778));
        // A (view index 8): 10.08% (rounded drag value) -> within a pixel of the top line.
        AssertClose(480.0, ScrollMath.RowTopAtPercent(cal, 8, 10.07647323436797));
        AssertClose(480.0, ScrollMath.RowTopAtPercent(cal, 8, 10.08), tolerance: 0.1);

        // Row 80 is already past the end at 100%: the list is at the bottom, top row at 480 - 2223.
        Assert.Equal(480.0 - 2223.0 + 28.0 * 80, ScrollMath.RowTopAtPercent(cal, 80, 100.0));
    }

    [Theory]
    [InlineData(80, 497.0)]     // row 80 at 100%: only reaches 480 + 28*80 - 2223 = 497 (can't reach 480)
    [InlineData(100, 1057.0)]
    [InlineData(102, 1113.0)]
    [InlineData(105, 1197.0)]   // last row at 100%: top = 480 + 28*105 - 2223 = 1197 = 1221 - 24
    public void RowTopAtPercent_At100Percent_PutsTheLastRowAtTheBottomOfTheList(int viewIndex, double expectedTop)
    {
        double top = ScrollMath.RowTopAtPercent(Cal(), viewIndex, 100.0);

        Assert.Equal(expectedTop, top);
        Assert.Equal(1221.0 - 24.0, ScrollMath.RowTopAtPercent(Cal(), 105, 100.0));
        Assert.True(top <= 1221.0 - 24.0 + 1e-9, "no row top may go below the last-row-at-bottom limit");
    }

    [Fact]
    public void RowTopAtPercent_AtZeroPercent_IsPlainRowArithmetic()
    {
        ScrollMetrics cal = Cal();

        foreach (int i in new[] { 0, 1, 2, 8, 15, 48, 63, 78, 100, 102, 105 })
            AssertClose(480.0 + 28.0 * i, ScrollMath.RowTopAtPercent(cal, i, 0.0));
    }

    [Fact]
    public void RowTopAtPercent_ClampsPercentBelow0AndAbove100()
    {
        ScrollMetrics cal = Cal();

        // Below 0 behaves as 0: rows stay at 480 + 28*i.
        AssertClose(480.0 + 28.0 * 8, ScrollMath.RowTopAtPercent(cal, 8, -5.0));
        AssertClose(480.0 + 28.0 * 63, ScrollMath.RowTopAtPercent(cal, 63, -500.0));

        // Above 100 behaves as 100: same as the bottom-of-list positions.
        Assert.Equal(ScrollMath.RowTopAtPercent(cal, 8, 100.0), ScrollMath.RowTopAtPercent(cal, 8, 150.0));
        AssertClose(-1519.0, ScrollMath.RowTopAtPercent(cal, 8, 150.0));   // 480 + 28*8 - 2223
        Assert.Equal(ScrollMath.RowTopAtPercent(cal, 102, 100.0), ScrollMath.RowTopAtPercent(cal, 102, 150.0));
    }

    [Fact]
    public void RowTopAtPercent_HandComputedExample()
    {
        // A different window: list 500..1000, header bottom 600, row 30, pitch 35, scale 1.25, 50 rows.
        // TopY = 600 + 6 * 1.25 = 607.5.
        // range = 607.5 + 35 * 49 - (1000 - 30) = 607.5 + 1715 - 970 = 1352.5.
        var m = new ScrollMetrics(500, 1000, 600, 30, 35, 1.25, 50);

        Assert.Equal(607.5, ScrollMath.TopY(m));
        Assert.Equal(1352.5, ScrollMath.ScrollableRange(m));
        AssertClose(280.0 / 1352.5 * 100.0, ScrollMath.PercentForViewIndex(m, 8));
        AssertClose(607.5, ScrollMath.RowTopAtPercent(m, 8, ScrollMath.PercentForViewIndex(m, 8)));
        AssertClose(607.5 + 35 * 8, ScrollMath.RowTopAtPercent(m, 8, 0.0));
        AssertClose(607.5 + 35 * 49 - 1352.5, ScrollMath.RowTopAtPercent(m, 49, 100.0));   // 970 = listBottom - rowHeight
        Assert.Equal(970.0, ScrollMath.RowTopAtPercent(m, 49, 100.0));
    }

    [Fact]
    public void RowTopAtPercent_ShortListAtZeroPercent_StaysAtRowArithmetic_AndAt100PercentClampsToZero()
    {
        // A 10-row list has range 0, so any percentage behaves like 0%: rows at TopY + pitch * i.
        ScrollMetrics m = Cal(10);
        for (int i = 0; i < 10; i++)
        {
            AssertClose(480.0 + 28.0 * i, ScrollMath.RowTopAtPercent(m, i, 0.0));
            AssertClose(480.0 + 28.0 * i, ScrollMath.RowTopAtPercent(m, i, 50.0));
            AssertClose(480.0 + 28.0 * i, ScrollMath.RowTopAtPercent(m, i, 100.0));
        }

        // 28-row list: range 39; row 39 at 100% (beyond the end) lands at 480 + 28*39 - 39 = 1533.
        ScrollMetrics m28 = Cal(28);
        Assert.Equal(39.0, ScrollMath.ScrollableRange(m28));
        AssertClose(480.0 + 28.0 * 39 - 39.0, ScrollMath.RowTopAtPercent(m28, 39, 100.0));
    }

    [Fact]
    public void RowTopAtPercent_IsScaleInvariant_At150PercentDpi()
    {
        ScrollMetrics cal = Cal();
        ScrollMetrics cal150 = Cal150();

        foreach (int i in new[] { 0, 8, 48, 63, 79, 100, 105 })
        {
            double pct = ScrollMath.PercentForViewIndex(cal, i);
            AssertClose(
                ScrollMath.RowTopAtPercent(cal, i, pct) * 1.5,
                ScrollMath.RowTopAtPercent(cal150, i, pct),
                tolerance: 1e-6);
        }
    }
}
