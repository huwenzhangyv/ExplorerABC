// ExplorerABC — IndexBarControl
// Self-contained, custom-drawn WPF letter index bar (net8.0-windows, no NuGet, no XAML, no external assets).
// Copy this single file into src/ExplorerABC/ and use namespace ExplorerABC.
//
// Design: one vertical capsule (pill) docked at the right edge of the file list. It shows only the letters
// passed in (no gaps, no blank slots), adapts pitch/font/padding to the available height, and is fully
// DPI-aware (all sizes are DIPs, all text is vector, FormattedText uses the visual's PixelsPerDip).
// Interaction: left click activates a letter; press + drag updates in real time (mouse capture, Y clamps to
// first/last letter); right click is never swallowed and is additionally surfaced via RightClicked.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ExplorerABC
{
    /// <summary>Visual theme for <see cref="IndexBarControl"/> (pick by the Windows app theme).</summary>
    public enum IndexBarTheme
    {
        Light = 0,
        Dark = 1,
    }

    /// <summary>Payload for <see cref="IndexBarControl.LetterActivated"/> and <see cref="IndexBarControl.DragStarted"/>.</summary>
    public sealed class IndexBarLetterEventArgs : EventArgs
    {
        public IndexBarLetterEventArgs(char letter, int index, bool isDragging)
        {
            Letter = letter;
            Index = index;
            IsDragging = isDragging;
        }

        /// <summary>The letter that was activated.</summary>
        public char Letter { get; }

        /// <summary>Zero-based index inside <see cref="IndexBarControl.Letters"/>.</summary>
        public int Index { get; }

        /// <summary>False for the initial press, true for letter changes while dragging.</summary>
        public bool IsDragging { get; }
    }

    /// <summary>Payload for <see cref="IndexBarControl.LetterHoverChanged"/>; Letter is null when the pointer leaves.</summary>
    public sealed class IndexBarHoverEventArgs : EventArgs
    {
        public IndexBarHoverEventArgs(char? letter, int index)
        {
            Letter = letter;
            Index = index;
        }

        public char? Letter { get; }

        /// <summary>Zero-based index, or -1 when nothing is hovered.</summary>
        public int Index { get; }
    }

    /// <summary>Payload for <see cref="IndexBarControl.DragCompleted"/> (also raised for a plain click).</summary>
    public sealed class IndexBarDragCompletedEventArgs : EventArgs
    {
        public IndexBarDragCompletedEventArgs(char letter, int index, bool wasDrag)
        {
            Letter = letter;
            Index = index;
            WasDrag = wasDrag;
        }

        /// <summary>The letter the bar settled on when the pointer was released.</summary>
        public char Letter { get; }

        public int Index { get; }

        /// <summary>True when the pointer moved to a different letter during the press.</summary>
        public bool WasDrag { get; }
    }

    /// <summary>Payload for <see cref="IndexBarControl.RightClicked"/>.</summary>
    public sealed class IndexBarRightClickEventArgs : EventArgs
    {
        public IndexBarRightClickEventArgs(Point position, char? letter, int index)
        {
            Position = position;
            Letter = letter;
            Index = index;
        }

        /// <summary>Pointer position in the control's coordinate space.</summary>
        public Point Position { get; }

        /// <summary>Letter under the pointer, or null when the right click landed in the pill padding.</summary>
        public char? Letter { get; }

        public int Index { get; }
    }

    /// <summary>
    /// A single vertical letter index bar (phone-contacts style) for an Explorer companion overlay.
    /// Custom-drawn <see cref="FrameworkElement"/>: no XAML, no resources, no external assets.
    /// </summary>
    /// <remarks>
    /// <para><b>Layout.</b> The bar is right-aligned inside whatever width the element is given: the pill sits at
    /// the right edge of the control (with a 4 DIP shadow margin built in). Give the control
    /// <see cref="DesiredWidth"/> (or let it measure) and the file-list height; the pill is vertically centered.
    /// The pill's height never exceeds <c>min(actualHeight, AvailableHeight) - 12</c>, so the bar always fits.
    /// </para>
    /// <para><b>Hit testing.</b> Only the pill rectangle is hit-testable. The 4 DIP shadow margin and the optional
    /// drag-bubble reserve to the left are transparent to mouse input (useful when the overlay window has no
    /// background brush, so clicks outside the pill fall through to Explorer).</para>
    /// </remarks>
    public class IndexBarControl : FrameworkElement
    {
        // ---------------------------------------------------------------------------------------------
        // Geometry constants (all DIPs; everything scales with DPI through WPF).
        // ---------------------------------------------------------------------------------------------

        /// <summary>Transparent horizontal margin kept inside BarWidth for the soft shadow / border stroke.</summary>
        private const double ShadowMargin = 4.0;

        /// <summary>Transparent vertical margin kept above and below the pill (inside the measured height).</summary>
        private const double OuterMarginY = 6.0;

        /// <summary>Side of the transient drag letter bubble (square, DIPs).</summary>
        private const double BubbleSize = 32.0;

        /// <summary>Gap between the drag bubble and the pill's left edge (DIPs).</summary>
        private const double BubbleGap = 10.0;

        /// <summary>Left shadow padding reserved for the bubble.</summary>
        private const double BubbleShadowPad = 6.0;

        // Adaptive metrics: pitch / inner padding / font size, chosen from the number of letters and height.
        private const double IdealPitchSparse = 23.0;   // <= 9 letters: airier
        private const double IdealPitchDense = 21.0;    // 10..27 letters
        private const double IdealPadSparse = 10.0;
        private const double IdealPadDense = 8.0;
        private const double IdealFontSparse = 14.5;
        private const double IdealFontDense = 13.5;
        private const double ShrinkPadSparse = 6.0;
        private const double ShrinkPadDense = 4.0;
        private const double ShrinkMinPitch = 11.5;
        private const double HardMinPitch = 5.0;

        private static readonly FontFamily GlyphFontFamily =
            new FontFamily("Segoe UI, Segoe UI Variable Text, Microsoft YaHei UI");

        // ---------------------------------------------------------------------------------------------
        // State
        // ---------------------------------------------------------------------------------------------

        private readonly List<char> _letters = new List<char>();
        private int _activeIndex = -1;
        private char? _activeLetter;
        private int _hoverIndex = -1;
        private bool _isPointerDown;
        private int _dragStartIndex = -1;
        private Point _dragStartPoint;
        private bool _dragMovedFar;
        private bool _dragEscaped;

        // A press belongs to the bar while the pointer stays within this many DIPs to the left/right of
        // the pill. Drifting sideways beyond it pauses the drag (leaving the bar cancels the current
        // target instead of selecting a letter under an unrelated column), and any sideways escape or
        // meaningful pointer travel marks the gesture as a drag so the host never mistakes a cancelled
        // gesture for a plain click (which would cycle a multi-run letter).
        private const double DragEscapeMarginX = 16.0;
        private const double DragMovementSlop = 6.0;

        private IndexBarTheme _theme = IndexBarTheme.Light;
        private Color _accentColor = Color.FromRgb(0x25, 0x63, 0xEB); // Explorer blue
        private double _availableHeight = 720.0;
        private double _barWidth = 46.0;
        private double _bubbleWidth = 44.0;
        private bool _showDragBubble = false;

        // Cached geometry for the current render pass / hit test (DIPs, control coordinates).
        private double _barX0;
        private double _pillX;
        private double _pillTop;
        private double _pillW;
        private double _pillH;
        private double _rowsTop;
        private double _rowsH;
        private double _pitch;
        private double _fontSize;

        // ---------------------------------------------------------------------------------------------
        // Events
        // ---------------------------------------------------------------------------------------------

        /// <summary>
        /// Raised on pointer-down on a letter and on every letter change while dragging.
        /// The host typically scrolls the Explorer list to the first item of the letter here.
        /// </summary>
        public event EventHandler<IndexBarLetterEventArgs>? LetterActivated;

        /// <summary>Raised when a press on the bar begins (before the first <see cref="LetterActivated"/>).</summary>
        public event EventHandler<IndexBarLetterEventArgs>? DragStarted;

        /// <summary>Raised when the pointer is released (also for a simple click) or capture is lost.</summary>
        public event EventHandler<IndexBarDragCompletedEventArgs>? DragCompleted;

        /// <summary>Raised when the hovered letter changes; <see cref="IndexBarHoverEventArgs.Letter"/> is null on leave.</summary>
        public event EventHandler<IndexBarHoverEventArgs>? LetterHoverChanged;

        /// <summary>
        /// Raised on right-button release inside the pill. Right-button events are NOT marked handled,
        /// so they also bubble to the host window / ContextMenu as usual.
        /// </summary>
        public event EventHandler<IndexBarRightClickEventArgs>? RightClicked;

        // ---------------------------------------------------------------------------------------------
        // Construction / properties
        // ---------------------------------------------------------------------------------------------

        public IndexBarControl()
        {
            Focusable = false;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            Cursor = Cursors.Hand;
            // Keep grayscale AA explicit so the bar looks the same over a layered (transparent) host window
            // and in offscreen RenderTargetBitmap captures.
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        }

        /// <summary>Light or dark preset (the app picks this from the Windows app theme). Default: Light.</summary>
        public IndexBarTheme Theme
        {
            get => _theme;
            set
            {
                if (_theme == value) return;
                _theme = value;
                InvalidateVisual();
            }
        }

        /// <summary>
        /// Accent colour for the active pill and the drag bubble. Any alpha is ignored. Default: #2563EB.
        /// Set to the system accent (e.g. UISettings.GetColorValue(UIColorType.Accent)) if desired.
        /// </summary>
        public Color AccentColor
        {
            get => _accentColor;
            set
            {
                var opaque = Color.FromRgb(value.R, value.G, value.B);
                if (_accentColor == opaque) return;
                _accentColor = opaque;
                InvalidateVisual();
            }
        }

        /// <summary>
        /// Vertical space (DIPs) the bar is laid out for — normally the height of the file-list area.
        /// Default 720. The layout uses <c>min(actual control height, AvailableHeight)</c>, so a stretched
        /// control can still be sized for the list rather than for the whole window.
        /// </summary>
        public double AvailableHeight
        {
            get => _availableHeight;
            set
            {
                if (double.IsNaN(value) || double.IsInfinity(value)) value = 720.0;
                value = Math.Clamp(value, 40.0, 10000.0);
                if (Math.Abs(_availableHeight - value) < 0.001) return;
                _availableHeight = value;
                InvalidateMeasure();
                InvalidateVisual();
            }
        }

        /// <summary>
        /// Width of the bar zone in DIPs: the pill plus a 4 DIP shadow margin on each side. Default 46.
        /// The pill itself is <c>BarWidth - 8</c> DIP wide (38 at the default). Minimum 24.
        /// </summary>
        public double BarWidth
        {
            get => _barWidth;
            set
            {
                value = Math.Clamp(value, 24.0, 80.0);
                if (Math.Abs(_barWidth - value) < 0.001) return;
                _barWidth = value;
                InvalidateMeasure();
                InvalidateVisual();
            }
        }

        /// <summary>
        /// Opt-in: show a small letter bubble to the left of the bar while the pointer is pressed/dragging.
        /// Default false (the product is a single bar, 46 DIP footprint). When enabled, give the control
        /// <see cref="DesiredWidth"/> (BarWidth + BubbleWidth = 90 DIP at defaults) so there is room; if the
        /// control is narrower, the bubble is simply suppressed (the bar is unaffected).
        /// </summary>
        public bool ShowDragBubble
        {
            get => _showDragBubble;
            set
            {
                if (_showDragBubble == value) return;
                _showDragBubble = value;
                InvalidateMeasure();
                InvalidateVisual();
            }
        }

        /// <summary>Extra width (DIPs) reserved to the left of the bar zone for the drag bubble. Default 44.</summary>
        public double BubbleWidth
        {
            get => _bubbleWidth;
            set
            {
                value = Math.Clamp(value, 0.0, 120.0);
                if (Math.Abs(_bubbleWidth - value) < 0.001) return;
                _bubbleWidth = value;
                InvalidateMeasure();
                InvalidateVisual();
            }
        }

        /// <summary>Preferred total control width in DIPs: <c>BarWidth</c>, plus <c>BubbleWidth</c> when ShowDragBubble is on.</summary>
        public double DesiredWidth => _barWidth + (_showDragBubble ? _bubbleWidth : 0.0);

        /// <summary>Preferred control height for the current <see cref="AvailableHeight"/> (pill + 12 DIP outer margins).</summary>
        public double DesiredBarHeight => DesiredHeightFor(_availableHeight);

        /// <summary>The letters currently shown, in display order (normalized uppercase; max 27).</summary>
        public IReadOnlyList<char> Letters => _letters;

        /// <summary>Currently active letter, or null when none is active.</summary>
        public char? ActiveLetter => _activeLetter;

        /// <summary>Index of the active letter, or -1.</summary>
        public int ActiveIndex => _activeIndex;

        /// <summary>True while a press/drag is in progress (mouse captured).</summary>
        public bool IsPointerDown => _isPointerDown;

        // ---------------------------------------------------------------------------------------------
        // Public API
        // ---------------------------------------------------------------------------------------------

        /// <summary>
        /// Replace the displayed letters. Order is preserved; letters are uppercased, de-duplicated and filtered
        /// to '#' + A–Z (invalid characters are dropped; at most 27 kept). No blank slots are ever displayed.
        /// Pass the letters present in the list, in display order, e.g. <c>['#','A','C','F','M','Z']</c>.
        /// The current active letter is kept if it is still present, otherwise cleared.
        /// </summary>
        /// <param name="letters">Letters to display, in order.</param>
        /// <param name="animate">Reserved. No animation is implemented; the bar redraws immediately.</param>
        public void SetLetters(IReadOnlyList<char> letters, bool animate = false)
        {
            var normalized = NormalizeLetters(letters);

            if (_isPointerDown)
            {
                _isPointerDown = false;
                if (IsMouseCaptured) ReleaseMouseCapture();
            }

            _letters.Clear();
            _letters.AddRange(normalized);
            _hoverIndex = -1;
            _dragStartIndex = -1;

            if (_activeLetter.HasValue)
            {
                _activeIndex = _letters.IndexOf(_activeLetter.Value);
                if (_activeIndex < 0) _activeLetter = null;
            }
            else
            {
                _activeIndex = -1;
            }

            InvalidateMeasure();
            InvalidateVisual();
        }

        /// <summary>
        /// Set the active (highlighted) letter from code, without raising <see cref="LetterActivated"/>.
        /// Pass null to clear. A letter that is not in <see cref="Letters"/> clears the active state.
        /// </summary>
        public void SetActive(char? letter)
        {
            int index = -1;
            if (letter.HasValue)
            {
                char c = char.ToUpperInvariant(letter.Value);
                index = _letters.IndexOf(c);
            }

            if (index == _activeIndex && ((index < 0 && !_activeLetter.HasValue) || (index >= 0 && _activeLetter == _letters[index])))
                return;

            _activeIndex = index;
            _activeLetter = index >= 0 ? _letters[index] : (char?)null;
            InvalidateVisual();
        }

        /// <summary>Select the light or dark visual preset.</summary>
        public void SetTheme(IndexBarTheme theme) => Theme = theme;

        /// <summary>Set the accent colour used for the active pill and drag bubble (e.g. system accent).</summary>
        public void SetAccentColor(Color color) => AccentColor = color;

        /// <summary>
        /// Get the centre of a letter's row in this control's coordinate space (DIPs) — e.g. to position an
        /// external annotation, or for automation/tests. Returns false when the letter is not displayed or the
        /// control has not been laid out yet (pass the point through <c>PointToScreen</c> to get screen pixels).
        /// </summary>
        public bool TryGetRowCenter(char letter, out Point center)
        {
            center = default;
            EnsureGeometry();
            if (_letters.Count == 0 || _pitch <= 0.0 || _pillW <= 0.0) return false;

            int index = _letters.IndexOf(char.ToUpperInvariant(letter));
            if (index < 0) return false;

            center = new Point(_pillX + _pillW / 2.0, _rowsTop + (index + 0.5) * _pitch);
            return true;
        }

        /// <summary>
        /// Compute the preferred control height (DIPs) for a given available height — the height the pill needs
        /// including its 12 DIP outer margins, never more than <paramref name="availableHeight"/> (except for
        /// degenerate heights below 12 DIP). This is a pure function of the letters and the height; it does not
        /// depend on the control's current size. Pass the file-list height.
        /// </summary>
        public double DesiredHeightFor(double availableHeight)
        {
            if (_letters.Count == 0) return 0.0;
            if (double.IsNaN(availableHeight) || double.IsInfinity(availableHeight) || availableHeight <= 0)
                availableHeight = _availableHeight;

            ComputePill(_letters.Count, availableHeight, out _, out _, out _, out double pillHeight);
            return Math.Min(availableHeight, pillHeight + 2.0 * OuterMarginY);
        }

        // ---------------------------------------------------------------------------------------------
        // WPF layout
        // ---------------------------------------------------------------------------------------------

        protected override Size MeasureOverride(Size availableSize)
        {
            double boundedHeight = double.IsInfinity(availableSize.Height)
                ? _availableHeight
                : Math.Min(availableSize.Height, _availableHeight);

            double height = DesiredHeightFor(boundedHeight);
            if (!double.IsInfinity(availableSize.Height)) height = Math.Min(height, availableSize.Height);

            double width = DesiredWidth;
            if (!double.IsInfinity(availableSize.Width)) width = Math.Min(width, availableSize.Width);

            return new Size(Math.Max(0.0, width), Math.Max(0.0, height));
        }

        // ---------------------------------------------------------------------------------------------
        // Hit testing: only the pill is clickable; shadow margin & bubble reserve pass through.
        // ---------------------------------------------------------------------------------------------

        protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
        {
            EnsureGeometry();
            if (_letters.Count > 0 && InPill(hitTestParameters.HitPoint))
                return new PointHitTestResult(this, hitTestParameters.HitPoint);
            return null;
        }

        // ---------------------------------------------------------------------------------------------
        // Pointer interaction
        // ---------------------------------------------------------------------------------------------

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            EnsureGeometry();
            if (_letters.Count == 0 || !InPill(e.GetPosition(this))) return;

            int index = IndexAtY(e.GetPosition(this).Y, clamp: true);
            if (index < 0) return;

            e.Handled = true;

            _isPointerDown = true;
            _dragStartIndex = index;
            _dragStartPoint = e.GetPosition(this);
            _dragMovedFar = false;
            _dragEscaped = false;
            SetHover(-1);

            CaptureMouse();

            // DragStarted first (press began), then the initial activation. LetterActivated always follows
            // DragStarted for the same press; DragCompleted closes the gesture.
            DragStarted?.Invoke(this, new IndexBarLetterEventArgs(_letters[index], index, false));
            ActivateIndex(index, isDragging: false, force: true);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            EnsureGeometry();
            if (_letters.Count == 0) return;

            Point p = e.GetPosition(this);

            if (_isPointerDown)
            {
                // During a press/drag, X is only used to decide whether the pointer has left the bar
                // sideways. Inside the horizontal band, Y is clamped to the first/last letter, so
                // dragging above or below the bar keeps scrolling to the nearest end. Leaving the
                // band pauses activation; each letter still only fires when the pointer reaches it.
                if (IsHorizontallyEscaped(p))
                {
                    // Latch the escape: sliding sideways out of the pill cancels the gesture. Moving
                    // back over the pill while still holding the button must not resurrect it and
                    // jump to whatever row happens to be under the pointer.
                    _dragEscaped = true;
                    _dragMovedFar = true;
                    SetHover(-1);
                    return;
                }
                if (_dragEscaped)
                {
                    // Still outside the pill's horizontal band, or re-entered after leaving it:
                    // ignore the whole gesture until the button is released.
                    SetHover(-1);
                    return;
                }
                if (Math.Abs(p.X - _dragStartPoint.X) > DragMovementSlop ||
                    Math.Abs(p.Y - _dragStartPoint.Y) > DragMovementSlop)
                {
                    _dragMovedFar = true;
                }
                int index = IndexAtY(p.Y, clamp: true);
                if (index >= 0) ActivateIndex(index, isDragging: true, force: false);
                return;
            }

            int hover = HoverIndexAt(p);
            SetHover(hover);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!_isPointerDown) return;

            EnsureGeometry();
            e.Handled = true;

            Point p = e.GetPosition(this);
            // Use the latched flag as well as the release position: a gesture that left the pill
            // sideways and came back before release is still a cancelled drag, not a click.
            bool escaped = _dragEscaped || IsHorizontallyEscaped(p);
            int index = escaped ? -1 : IndexAtY(p.Y, clamp: true);
            if (index >= 0) ActivateIndex(index, isDragging: true, force: false);

            int dragStart = _dragStartIndex;
            bool wasDrag = _dragEscaped || _dragMovedFar || index != dragStart;
            _isPointerDown = false;
            _dragStartIndex = -1;
            _dragEscaped = false;
            _dragMovedFar = false;

            if (IsMouseCaptured) ReleaseMouseCapture();

            SetHover(escaped ? -1 : HoverIndexAt(p));

            // Always close a gesture that began with DragStarted. When the pointer was released
            // outside the bar's horizontal band, report the last active row with wasDrag=true so the
            // host neither cycles nor jumps to an unrelated letter.
            int eventIndex = index >= 0 ? index : (_activeIndex >= 0 ? _activeIndex : dragStart);
            if (eventIndex >= 0 && eventIndex < _letters.Count)
            {
                DragCompleted?.Invoke(this, new IndexBarDragCompletedEventArgs(
                    _letters[eventIndex], eventIndex, wasDrag || eventIndex != dragStart));
            }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (!_isPointerDown) return;

            // Capture lost without a left-button-up (window deactivated, Alt+Tab, system dialog, ...).
            // This is a cancelled gesture, never a click: report wasDrag=true so the host does not
            // cycle a multi-run letter or treat it as a completed selection. Finish cleanly so the
            // host always gets a matching DragCompleted.
            int start = _dragStartIndex;
            int index = _activeIndex >= 0 ? _activeIndex : start;
            _isPointerDown = false;
            _dragStartIndex = -1;
            _dragEscaped = false;
            _dragMovedFar = false;
            SetHover(-1);

            if (index >= 0 && index < _letters.Count)
            {
                DragCompleted?.Invoke(this, new IndexBarDragCompletedEventArgs(
                    _letters[index], index, wasDrag: true));
            }
        }

        private bool IsHorizontallyEscaped(Point p)
        {
            return _pillW > 0.0 &&
                (p.X < _pillX - DragEscapeMarginX || p.X > _pillX + _pillW + DragEscapeMarginX);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_isPointerDown) return; // captured drag keeps running outside the bar
            SetHover(-1);
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            // Deliberately NOT handled: the event bubbles to the host window / ContextMenu as usual.
            // RightClicked is raised first so the host log order is RightClicked → bubbled MouseRightButtonUp.
            EnsureGeometry();
            Point p = e.GetPosition(this);
            int index = HoverIndexAt(p);
            RightClicked?.Invoke(this, new IndexBarRightClickEventArgs(
                p, index >= 0 ? _letters[index] : (char?)null, index));
            base.OnMouseRightButtonUp(e);
        }

        // Mouse wheel / right-button-down / preview events are not handled: they bubble to the host.
        // Keyboard is not handled (the control is not focusable, so Explorer keeps keyboard focus).

        // ---------------------------------------------------------------------------------------------
        // State helpers
        // ---------------------------------------------------------------------------------------------

        private void SetHover(int index)
        {
            if (index == _hoverIndex) return;
            _hoverIndex = index;
            InvalidateVisual();
            LetterHoverChanged?.Invoke(this, new IndexBarHoverEventArgs(
                index >= 0 && index < _letters.Count ? _letters[index] : (char?)null, index));
        }

        private void ActivateIndex(int index, bool isDragging, bool force)
        {
            if (index < 0 || index >= _letters.Count) return;

            bool changed = index != _activeIndex;
            _activeIndex = index;
            _activeLetter = _letters[index];
            InvalidateVisual();

            if (force || changed)
                LetterActivated?.Invoke(this, new IndexBarLetterEventArgs(_letters[index], index, isDragging));
        }

        // ---------------------------------------------------------------------------------------------
        // Geometry
        // ---------------------------------------------------------------------------------------------

        private static List<char> NormalizeLetters(IReadOnlyList<char>? source)
        {
            var result = new List<char>(27);
            if (source == null) return result;

            for (int i = 0; i < source.Count && result.Count < 27; i++)
            {
                char c = char.ToUpperInvariant(source[i]);
                if (c != '#' && (c < 'A' || c > 'Z')) continue;
                if (!result.Contains(c)) result.Add(c);
            }
            return result;
        }

        /// <summary>Choose pitch / inner padding / font size / pill height for n letters in availableHeight.</summary>
        private static void ComputePill(int n, double availableHeight, out double pitch, out double pad, out double fontSize, out double pillHeight)
        {
            double usable = Math.Max(1.0, availableHeight - 2.0 * OuterMarginY);

            double idealPitch = n <= 9 ? IdealPitchSparse : IdealPitchDense;
            double idealPad = n <= 9 ? IdealPadSparse : IdealPadDense;
            double idealFont = n <= 9 ? IdealFontSparse : IdealFontDense;
            double preferred = n * idealPitch + 2.0 * idealPad;

            if (preferred <= usable)
            {
                pitch = idealPitch;
                pad = idealPad;
                fontSize = idealFont;
                pillHeight = preferred;
                return;
            }

            double shrinkPad = n <= 9 ? ShrinkPadSparse : ShrinkPadDense;
            double candidate = (usable - 2.0 * shrinkPad) / n;

            if (candidate >= ShrinkMinPitch)
            {
                pad = shrinkPad;
                pitch = Math.Min(candidate, idealPitch);
                fontSize = Math.Clamp(pitch * 0.66, 8.5, idealFont);
            }
            else
            {
                // Extreme short height: drop inner padding and let pitch go below the normal floor so that
                // all letters still fit. Font follows (never below 6 DIP).
                pad = 2.0;
                pitch = Math.Max(HardMinPitch, (usable - 2.0 * pad) / n);
                fontSize = Math.Clamp(pitch * 0.66, 6.0, idealFont);
            }

            pillHeight = Math.Min(usable, n * pitch + 2.0 * pad);
        }

        /// <summary>Compute the pill/row geometry for the current RenderSize and cache it in the fields.</summary>
        private void EnsureGeometry()
        {
            int n = _letters.Count;
            _pillW = 0.0;
            _pillH = 0.0;
            _pillX = 0.0;
            _pillTop = 0.0;
            _rowsTop = 0.0;
            _rowsH = 0.0;
            _pitch = 0.0;
            _fontSize = 0.0;
            _barX0 = 0.0;

            if (n == 0) return;

            double w = RenderSize.Width;
            double h = RenderSize.Height;
            if (w <= 0.0 || h <= 0.0) return;

            double available = Math.Min(h, _availableHeight);
            ComputePill(n, available, out _pitch, out _, out _fontSize, out _pillH);
            _rowsH = n * _pitch;

            _barX0 = Math.Max(0.0, w - _barWidth);
            double barZoneWidth = Math.Min(_barWidth, w);
            _pillW = Math.Max(8.0, barZoneWidth - 2.0 * ShadowMargin);
            _pillX = _barX0 + (barZoneWidth - _pillW) / 2.0;
            _pillTop = (h - _pillH) / 2.0;
            _rowsTop = _pillTop + (_pillH - _rowsH) / 2.0;
        }

        /// <summary>True when <paramref name="p"/> (control coordinates, DIPs) is inside the visible pill.
        /// The overlay host calls this from WM_NCHITTEST so clicks on the transparent shadow margin
        /// fall through to Explorer while clicks on the pill are handled by the bar.</summary>
        public bool IsPointInPill(Point p) => InPill(p);

        private bool InPill(Point p)
        {
            return _pillW > 0.0 && _pillH > 0.0
                && p.X >= _pillX && p.X <= _pillX + _pillW
                && p.Y >= _pillTop && p.Y <= _pillTop + _pillH;
        }

        /// <summary>Map a Y coordinate to a letter row. With clamp=true the ends are clamped (drag semantics).</summary>
        private int IndexAtY(double y, bool clamp)
        {
            int n = _letters.Count;
            if (n == 0 || _pitch <= 0.0) return -1;

            if (y < _rowsTop) return clamp ? 0 : -1;
            if (y >= _rowsTop + _rowsH) return clamp ? n - 1 : -1;

            int index = (int)((y - _rowsTop) / _pitch);
            if (index < 0) index = 0;
            if (index >= n) index = n - 1;
            return index;
        }

        /// <summary>Hover mapping: pointer must be inside the pill and vertically inside the rows (padding = none).</summary>
        private int HoverIndexAt(Point p)
        {
            if (!InPill(p)) return -1;
            return IndexAtY(p.Y, clamp: false);
        }

        // ---------------------------------------------------------------------------------------------
        // Rendering
        // ---------------------------------------------------------------------------------------------

        private readonly struct Palette
        {
            public Color SurfaceTop { get; init; }
            public Color SurfaceBottom { get; init; }
            public Color Border { get; init; }
            public Color Letter { get; init; }
            public Color LetterHover { get; init; }
            public Color HoverFill { get; init; }
            public Color Shadow { get; init; }
            public double ShadowStrength { get; init; }
            public Color AccentTop { get; init; }
            public Color AccentBottom { get; init; }
            public Color AccentHoverTop { get; init; }
            public Color AccentHoverBottom { get; init; }
            public Color OnAccent { get; init; }
        }

        private Palette BuildPalette()
        {
            Color accent = _accentColor;
            Color accentTop = Lerp(accent, Colors.White, 0.13);
            Color accentHover = Lerp(accent, Colors.Black, 0.10);
            Color accentHoverTop = Lerp(accentTop, Colors.Black, 0.10);

            if (_theme == IndexBarTheme.Light)
            {
                return new Palette
                {
                    // Translucent frosted white capsule; sits over a white/light Explorer list and reads as
                    // "white glass" with a hairline border + soft shadow.
                    SurfaceTop = Color.FromArgb(0xF7, 0xFF, 0xFF, 0xFF),
                    SurfaceBottom = Color.FromArgb(0xEA, 0xFF, 0xFF, 0xFF),
                    Border = Color.FromArgb(0x24, 0x00, 0x00, 0x00),
                    Letter = Color.FromRgb(0x1C, 0x1C, 0x1C),
                    LetterHover = Lerp(accent, Colors.Black, 0.08),
                    HoverFill = Color.FromArgb(0x12, 0x00, 0x00, 0x00),
                    Shadow = Colors.Black,
                    ShadowStrength = 0.95,
                    AccentTop = accentTop,
                    AccentBottom = accent,
                    AccentHoverTop = accentHoverTop,
                    AccentHoverBottom = accentHover,
                    OnAccent = Colors.White,
                };
            }

            return new Palette
            {
                // Dark glass capsule over a dark Explorer list (#202020-ish): slightly lighter than the
                // background, with a light hairline border so the capsule edge stays readable.
                SurfaceTop = Color.FromArgb(0xF2, 0x33, 0x33, 0x36),
                SurfaceBottom = Color.FromArgb(0xEA, 0x28, 0x28, 0x2B),
                Border = Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF),
                Letter = Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF),
                LetterHover = Color.FromRgb(0x9C, 0xC7, 0xFF),
                HoverFill = Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF),
                Shadow = Colors.Black,
                ShadowStrength = 2.6,
                AccentTop = accentTop,
                AccentBottom = accent,
                AccentHoverTop = accentHoverTop,
                AccentHoverBottom = accentHover,
                OnAccent = Colors.White,
            };
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            int n = _letters.Count;
            if (n == 0) return;

            EnsureGeometry();
            if (_pillW <= 0.0 || _pillH <= 0.0) return;

            Palette pal = BuildPalette();
            double ppd = GetPixelsPerDip();

            var pillRect = new Rect(_pillX, _pillTop, _pillW, _pillH);
            double pillRadius = Math.Min(_pillW, _pillH) / 2.0;

            // 1) Soft shadow under the pill (drawn as a few expanding, low-alpha rounded rects — no Effect,
            //    no extra visual, stays inside the 4 DIP shadow margin).
            DrawSoftShadow(dc, pillRect, pillRadius, pal.Shadow, pal.ShadowStrength, 1.3);

            // 2) Optional drag bubble (left of the bar). Only when there is reserved room to the left.
            bool showBubble = _showDragBubble && _isPointerDown && _activeIndex >= 0 && _activeIndex < n;
            double bubbleX = _pillX - BubbleGap - BubbleSize;
            if (showBubble && bubbleX >= 4.0)
            {
                double rowCenter = _rowsTop + (_activeIndex + 0.5) * _pitch;
                double bubbleY = Math.Clamp(rowCenter - BubbleSize / 2.0, 4.0, Math.Max(4.0, RenderSize.Height - BubbleSize - 5.0));
                var bubbleRect = new Rect(bubbleX, bubbleY, BubbleSize, BubbleSize);

                DrawSoftShadow(dc, bubbleRect, 11.0, pal.Shadow, pal.ShadowStrength * 1.5, 2.0);

                var bubbleFill = new LinearGradientBrush(pal.AccentTop, pal.AccentBottom, 90.0);
                bubbleFill.Freeze();
                dc.DrawRoundedRectangle(bubbleFill, null, bubbleRect, 11.0, 11.0);

                var bubbleEdge = new Pen(new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)), 1.0);
                bubbleEdge.Freeze();
                dc.DrawRoundedRectangle(null, bubbleEdge,
                    new Rect(bubbleRect.X + 0.5, bubbleRect.Y + 0.5, bubbleRect.Width - 1.0, bubbleRect.Height - 1.0), 10.5, 10.5);

                DrawGlyph(dc, _letters[_activeIndex].ToString(), new Point(bubbleRect.X + BubbleSize / 2.0, bubbleRect.Y + BubbleSize / 2.0),
                    17.0, Brushes.White, FontWeights.SemiBold, ppd);
            }

            // 3) Capsule surface + hairline border.
            var surface = new LinearGradientBrush(pal.SurfaceTop, pal.SurfaceBottom, 90.0);
            surface.Freeze();
            dc.DrawRoundedRectangle(surface, null, pillRect, pillRadius, pillRadius);

            var borderPen = new Pen(new SolidColorBrush(pal.Border), 1.0);
            borderPen.Freeze();
            var borderRect = new Rect(pillRect.X + 0.5, pillRect.Y + 0.5, pillRect.Width - 1.0, pillRect.Height - 1.0);
            double borderRadius = Math.Max(0.5, Math.Min(borderRect.Width, borderRect.Height) / 2.0);
            dc.DrawRoundedRectangle(null, borderPen, borderRect, borderRadius, borderRadius);

            // Highlight geometry shared by hover and active pill: a compact capsule inset 4 DIP from the
            // bar's sides (30 x min(pitch-2, 22) at defaults), so letters breathe and rows never touch.
            double highlightW = Math.Max(4.0, _pillW - 8.0);
            double highlightH = Math.Clamp(_pitch - 2.0, 6.0, 22.0);
            highlightH = Math.Min(highlightH, Math.Max(6.0, _pillH - 4.0));
            double highlightX = _pillX + (_pillW - highlightW) / 2.0;
            double highlightRadius = Math.Min(highlightW, highlightH) / 2.0;

            // 4) Hover highlight (only when not pressed and not on the active row; the active pill wins).
            if (!_isPointerDown && _hoverIndex >= 0 && _hoverIndex < n && _hoverIndex != _activeIndex)
            {
                double cy = _rowsTop + (_hoverIndex + 0.5) * _pitch;
                var hoverBrush = new SolidColorBrush(pal.HoverFill);
                hoverBrush.Freeze();
                dc.DrawRoundedRectangle(hoverBrush, null,
                    new Rect(highlightX, cy - highlightH / 2.0, highlightW, highlightH),
                    highlightRadius, highlightRadius);
            }

            // 5) Active letter: accent pill with white glyph.
            if (_activeIndex >= 0 && _activeIndex < n)
            {
                double cy = _rowsTop + (_activeIndex + 0.5) * _pitch;
                bool activeHover = !_isPointerDown && _hoverIndex == _activeIndex;
                var activeBrush = new LinearGradientBrush(
                    activeHover ? pal.AccentHoverTop : pal.AccentTop,
                    activeHover ? pal.AccentHoverBottom : pal.AccentBottom,
                    90.0);
                activeBrush.Freeze();
                dc.DrawRoundedRectangle(activeBrush, null,
                    new Rect(highlightX, cy - highlightH / 2.0, highlightW, highlightH),
                    highlightRadius, highlightRadius);
            }

            // 6) Letters, one per row, centred on the row (cap-height centred, not line-box centred).
            for (int i = 0; i < n; i++)
            {
                double cy = _rowsTop + (i + 0.5) * _pitch;
                bool isActive = i == _activeIndex;
                bool isHover = !_isPointerDown && i == _hoverIndex;

                Color color = isActive ? pal.OnAccent : (isHover ? pal.LetterHover : pal.Letter);
                var brush = new SolidColorBrush(color);
                brush.Freeze();

                DrawGlyph(dc, _letters[i].ToString(), new Point(_pillX + _pillW / 2.0, cy),
                    _fontSize, brush, FontWeights.SemiBold, ppd);
            }
        }

        private double GetPixelsPerDip()
        {
            try
            {
                double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                return ppd > 0.0 ? ppd : 1.0;
            }
            catch
            {
                return 1.0;
            }
        }

        /// <summary>Draw one glyph centred on <paramref name="center"/> by its cap height (Segoe UI cap ≈ 0.70 em).</summary>
        private static void DrawGlyph(DrawingContext dc, string text, Point center, double fontSize, Brush brush,
            FontWeight weight, double pixelsPerDip)
        {
            var typeface = new Typeface(GlyphFontFamily, FontStyles.Normal, weight, FontStretches.Normal);
            var formatted = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                fontSize,
                brush,
                pixelsPerDip);

            double capHeight = fontSize * 0.70;
            double baselineY = center.Y + capHeight * 0.5;
            double x = center.X - formatted.Width / 2.0;
            double y = baselineY - formatted.Baseline;
            dc.DrawText(formatted, new Point(x, y));
        }

        /// <summary>Layered low-alpha rounded rects approximating a soft drop shadow inside a small margin.</summary>
        private static void DrawSoftShadow(DrawingContext dc, Rect rect, double radius, Color color, double strength, double offsetY)
        {
            // grow (DIP), alpha weight. Max grow 3.6 fits the 4 DIP ShadowMargin horizontally; vertically the
            // 6 DIP OuterMarginY absorbs 3.6 + offsetY (1.3..2.0).
            double[] grows = { 3.6, 2.7, 1.8, 0.9 };
            double[] weights = { 0.048, 0.056, 0.066, 0.078 };

            for (int i = 0; i < grows.Length; i++)
            {
                int alpha = (int)Math.Round(255.0 * weights[i] * strength);
                if (alpha <= 0) continue;
                if (alpha > 255) alpha = 255;

                var brush = new SolidColorBrush(Color.FromArgb((byte)alpha, color.R, color.G, color.B));
                brush.Freeze();

                double g = grows[i];
                var r = new Rect(rect.X - g, rect.Y - g + offsetY, rect.Width + 2.0 * g, rect.Height + 2.0 * g);
                double rr = Math.Min(radius + g, Math.Min(r.Width, r.Height) / 2.0);
                dc.DrawRoundedRectangle(brush, null, r, rr, rr);
            }
        }

        private static Color Lerp(Color from, Color to, double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            return Color.FromRgb(
                (byte)Math.Round(from.R + (to.R - from.R) * t),
                (byte)Math.Round(from.G + (to.G - from.G) * t),
                (byte)Math.Round(from.B + (to.B - from.B) * t));
        }
    }
}
