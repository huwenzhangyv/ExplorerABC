using ExplorerABC;

namespace ExplorerABC.Tests;

/// <summary>
/// Geometry of the "glued" overlay: the bar/toast must keep the same window-relative position
/// while the window is only moved, must track the right edge and stay vertically centred while it
/// is resized, must give up when the empty gutter/list gets too small, and must scale cleanly when
/// the window is moved to a monitor with a different DPI.
/// </summary>
public class OverlayLayoutTests
{
    // Calibration captured from a reference Explorer window at 96 DPI (1261x944, list 1051x774, gap 422):
    // win (600,300) 1261x944, list (802,436) 1051x774, bar (1786,738) 46x170, gap 422.
    private const int WinX = 600, WinY = 300, WinW = 1261, WinH = 944;
    private const double Scale = 1.0;

    private static ChromeCalibration Calib() => OverlayLayout.TryCalibrate(
        new WindowRect(WinX, WinY, WinW, WinH),
        Scale,
        list: new ScreenRect(802, 436, 1051, 774),
        header: new ScreenRect(802, 436, 1034, 27),
        rowRight: 1414,
        gutterRight: 1836,
        barLeft: 1786,
        barWidth: 46,
        pitch: 28,
        rowHeight: 24,
        viewCount: 66)!;

    private static double BarHeightFor(double listHeightDip) => 170;

    [Fact]
    public void Calibrate_CapturesWindowRelativeDipLayout()
    {
        var c = Calib();
        Assert.Equal(202, c.ListLeft, 3);
        Assert.Equal(8, c.ListRight, 3);
        Assert.Equal(136, c.ListTop, 3);
        Assert.Equal(34, c.ListBottom, 3);
        Assert.Equal(27, c.HeaderOffset, 3);
        Assert.Equal(814, c.RowRight, 3);
        Assert.Equal(25, c.GutterRight, 3);
        Assert.Equal(75, c.BarRightInset, 3);
        Assert.Equal(50, c.BarGutterOffset, 3);
        Assert.Equal(46, c.BarWidthDip, 3);
        Assert.Equal(66, c.ViewCount);
    }

    [Fact]
    public void ComputeLive_AtCalibrationWindow_ReproducesBarGeometry()
    {
        var live = OverlayLayout.ComputeLive(new WindowRect(WinX, WinY, WinW, WinH), Scale, Calib(), BarHeightFor);

        Assert.True(live.Valid);
        Assert.Equal(1786, live.BarLeft, 3);
        Assert.Equal(738, live.BarTop, 3);
        Assert.Equal(46, live.BarWidth, 3);
        Assert.Equal(170, live.BarHeight, 3);
        Assert.Equal(422, live.Gap, 3);
        Assert.Equal(774, live.ListHeight, 3);
        Assert.NotNull(live.Metrics);
        var metrics = live.Metrics!.Value;
        Assert.Equal(66, metrics.Count);
        Assert.Equal(28.0, metrics.Pitch, 3);
        Assert.Equal(24.0, metrics.RowHeight, 3);
    }

    [Fact]
    public void MoveOnly_KeepsBarAndToastGluedToTheWindow()
    {
        var calib = Calib();
        var before = OverlayLayout.ComputeLive(new WindowRect(WinX, WinY, WinW, WinH), Scale, calib, BarHeightFor);
        var moved = OverlayLayout.ComputeLive(new WindowRect(WinX + 180, WinY + 90, WinW, WinH), Scale, calib, BarHeightFor);

        Assert.True(moved.Valid);
        Assert.Equal(180, moved.BarLeft - before.BarLeft, 3);
        Assert.Equal(90, moved.BarTop - before.BarTop, 3);
        Assert.Equal(before.BarLeft - WinX, moved.BarLeft - (WinX + 180), 3);
        Assert.Equal(before.BarTop - WinY, moved.BarTop - (WinY + 90), 3);
        Assert.Equal(1966, moved.BarLeft, 3);
        Assert.Equal(828, moved.BarTop, 3);

        // Toast keeps its window-relative offset as well while the target letter is unchanged.
        var t0 = OverlayLayout.ComputeToast(before, rowCenterDip: 115.0);
        var t1 = OverlayLayout.ComputeToast(moved, rowCenterDip: 115.0);
        Assert.Equal(180, t1.Left - t0.Left, 3);
        Assert.Equal(90, t1.Top - t0.Top, 3);
        Assert.Equal(t0.Left - WinX, t1.Left - (WinX + 180), 3);
        Assert.Equal(t0.Top - WinY, t1.Top - (WinY + 90), 3);
    }

    [Fact]
    public void ResizeWidth_KeepsBarAtRightEdgeAndGutterGapCorrect()
    {
        var calib = Calib();

        var narrow = OverlayLayout.ComputeLive(new WindowRect(780, 390, 1000, 944), Scale, calib, BarHeightFor);
        Assert.True(narrow.Valid);
        Assert.Equal(1705, narrow.BarLeft, 3);   // window right 1780 - 75
        Assert.Equal(29, 1780 - (narrow.BarLeft + narrow.BarWidth), 3);
        Assert.Equal(161, narrow.Gap, 3);

        var tooNarrow = OverlayLayout.ComputeLive(new WindowRect(780, 390, 800, 944), Scale, calib, BarHeightFor);
        Assert.False(tooNarrow.Valid);
        Assert.Equal("no-gutter", tooNarrow.InvalidReason);

        var wideAgain = OverlayLayout.ComputeLive(new WindowRect(780, 390, 1261, 944), Scale, calib, BarHeightFor);
        Assert.True(wideAgain.Valid);
        Assert.Equal(1966, wideAgain.BarLeft, 3);
        Assert.Equal(422, wideAgain.Gap, 3);
    }

    [Fact]
    public void ResizeHeight_KeepsBarCentredOnTheList()
    {
        var calib = Calib();
        // Same width, 200 px shorter: list shrinks from 774 to 574 DIP; bar stays centred on it.
        var shortWin = OverlayLayout.ComputeLive(new WindowRect(600, 300, 1261, 744), Scale, calib, BarHeightFor);

        Assert.True(shortWin.Valid);
        Assert.Equal(574, shortWin.ListHeight, 3);
        Assert.Equal(300 + 136 + (574 - 170) / 2.0, shortWin.BarTop, 3);
        Assert.Equal(574, shortWin.ListHeightDip, 3);
    }

    [Fact]
    public void TooShortList_IsRejected()
    {
        var calib = Calib();
        // list = H - 170; 140 DIP is the minimum, so H=250 gives 80 -> too-short.
        var tiny = OverlayLayout.ComputeLive(new WindowRect(600, 300, 1261, 250), Scale, calib, BarHeightFor);
        Assert.False(tiny.Valid);
        Assert.Equal("too-short", tiny.InvalidReason);
    }

    [Fact]
    public void Toast_ClampsInsideListAndHugsBar()
    {
        var live = OverlayLayout.ComputeLive(new WindowRect(WinX, WinY, WinW, WinH), Scale, Calib(), BarHeightFor);

        // Defensive top clamp: a row centre above the list would put the toast above the list.
        var top = OverlayLayout.ComputeToast(live, rowCenterDip: -500);
        Assert.Equal(live.BarLeft - 264, top.Left, 3);          // 256 toast + 8 gap
        Assert.Equal(live.ListTop + 8, top.Top, 3);             // clamped to list top + edge margin

        // A letter row near the bottom of the list (e.g. Z): the toast would overflow, so it is
        // clamped to the list bottom minus the 36 DIP toast height and the 8 DIP edge margin.
        var bottom = OverlayLayout.ComputeToast(live, rowCenterDip: 774);
        Assert.Equal(live.ListTop + live.ListHeight - 36 - 8, bottom.Top, 3);
    }

    [Fact]
    public void ToastFits_NeedsRoomForToastPlusBar()
    {
        var calib = Calib();
        var fine = OverlayLayout.ComputeLive(new WindowRect(WinX, WinY, WinW, WinH), Scale, calib, BarHeightFor);
        Assert.True(OverlayLayout.ToastFits(fine));              // gap 422 >= 322

        var tight = OverlayLayout.ComputeLive(new WindowRect(WinX, WinY, 1161, WinH), Scale, calib, BarHeightFor);
        Assert.True(tight.Valid);                                // gap 322 exactly
        Assert.Equal(322, tight.Gap, 3);
        Assert.True(OverlayLayout.ToastFits(tight));

        var narrower = OverlayLayout.ComputeLive(new WindowRect(WinX, WinY, 1100, WinH), Scale, calib, BarHeightFor);
        Assert.True(narrower.Valid);                             // gap 261, bar still fits
        Assert.False(OverlayLayout.ToastFits(narrower));
    }

    [Fact]
    public void HighDpi_MoveToSecondMonitor_ScalesBarToastAndMetrics()
    {
        var calib = Calib();
        // 200% monitor: same DIP layout => 2522x1888 physical at (1200,600).
        const double s = 2.0;
        var win = new WindowRect(1200, 600, 2522, 1888);
        var live = OverlayLayout.ComputeLive(win, s, calib, BarHeightFor);

        Assert.True(live.Valid);
        Assert.Equal(1200 + 202 * 2, live.ListLeft, 3);
        Assert.Equal(1548, live.ListHeight, 3);
        Assert.Equal(92, live.BarWidth, 3);
        Assert.Equal(340, live.BarHeight, 3);
        Assert.Equal(win.Right - 75 * 2, live.BarLeft, 3);
        Assert.Equal(win.Y + 136 * 2 + (1548 - 340) / 2.0, live.BarTop, 3);
        Assert.Equal(844, live.Gap, 3);                         // 422 DIP * 2
        Assert.True(OverlayLayout.ToastFits(live));
        Assert.Equal(56, live.Metrics!.Value.Pitch, 3);
        Assert.Equal(48, live.Metrics.Value.RowHeight, 3);
        // TopY = headerBottom + 6 DIP = (872 + 27*2) + 12 = 938.
        Assert.Equal(938, ScrollMath.TopY(live.Metrics.Value), 3);

        var toast = OverlayLayout.ComputeToast(live, rowCenterDip: 100);
        Assert.Equal(live.BarLeft - (256 + 8) * 2, toast.Left, 3);
        Assert.True(toast.Top >= live.ListTop + 8 * 2);
        Assert.True(toast.Top <= live.ListTop + live.ListHeight - 36 * 2 - 8 * 2);

        // Moving one DIP at 200% (2 physical px) only shifts everything by 2 physical px.
        var moved = OverlayLayout.ComputeLive(new WindowRect(1202, 602, 2522, 1888), s, calib, BarHeightFor);
        Assert.Equal(2, moved.BarLeft - live.BarLeft, 3);
        Assert.Equal(2, moved.BarTop - live.BarTop, 3);
    }

    [Fact]
    public void TryCalibrate_RejectsDegenerateInput()
    {
        var win = new WindowRect(0, 0, 1000, 800);
        var list = new ScreenRect(0, 100, 900, 600);
        Assert.Null(OverlayLayout.TryCalibrate(win, 0.2, list, null, 800, 900, 850, 46, 28, 24, 10));
        Assert.Null(OverlayLayout.TryCalibrate(new WindowRect(0, 0, 0, 800), 1, list, null, 800, 900, 850, 46, 28, 24, 10));
        Assert.Null(OverlayLayout.TryCalibrate(win, 1, new ScreenRect(0, 100, 0, 600), null, 800, 900, 850, 46, 28, 24, 10));
        Assert.Null(OverlayLayout.TryCalibrate(win, 1, list, null, 800, 900, 850, 46, 28, 24, 0));
        Assert.NotNull(OverlayLayout.TryCalibrate(win, 1, list, null, 800, 900, 850, 46, 28, 24, 10));
    }
}
