using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace ExplorerABC;

/// <summary>
/// Orchestrates the overlay: tracks the foreground Explorer window, polls the bridge, builds the
/// alphabet index from the real view, positions the bar in the empty gutter to the right of the
/// columns, and turns clicks/drags into UIA scroll + select operations. By default the jump target
/// is selected as well (first file of the letter; folder-only letters select their first folder);
/// <c>--no-select</c> keeps the old scroll-only behaviour.
/// </summary>
public sealed class ExplorerController : IDisposable
{
    private const double BarWidthDip = 46.0;
    private const double MinGutterDip = 54.0; // 46 DIP bar window + 8 DIP gap to the file columns
    private const double MinListHeightDip = 140.0;
    private const int StateIntervalMs = 260;
    private const int StateIntervalAttachMs = 120;
    private const int TickMs = 90;
    private const int ViewRetryMs = 220;
    private const int ViewMaxAttempts = 3;

    private readonly BridgeClient _bridge;
    private readonly OverlayWindow _overlay;
    private readonly IndexBarControl _bar;
    private readonly TargetToastWindow _toast;
    private readonly long _forcedHwnd;
    private readonly string? _stateFile;
    private readonly Action<string>? _statusSink;

    private long _attachedHwnd;
    private bool _barShown;
    private string _hideReason = "startup";
    private string _lastLoggedHide = string.Empty;
    private IndexModel? _model;
    private List<string>? _view;
    private string _comSignature = string.Empty;
    private bool _viewUnsupported;
    private string _unsupportedReason = "unsupported-view";
    private int _viewAttempts;
    private DateTime _lastViewAttempt = DateTime.MinValue;
    private DateTime _lastStateAt = DateTime.MinValue;
    private bool _viewDirty = true;
    private ScrollMetrics? _metrics;
    private List<BridgeRow> _rows = new();
    private BridgeScrollInfo? _lastScrollInfo;
    private List<string> _selection = new();
    private int _tab;
    private string _tabName = string.Empty;
    private string _path = string.Empty;
    private double _barWindowLeft, _barWindowTop, _barWindowWidth, _barWindowHeight;
    private double _rowRight, _gutterRight, _gap;
    private double _listX, _listY, _listW, _listH;
    private char? _activeLetter;
    // Target-position cursor inside IndexGroup.TargetRunOrder: 0 = first file of the letter; later
    // positions cycle through the remaining runs (folder-only blocks included).
    private int _targetPos;
    // True between pressing the already-active multi-target letter and releasing without dragging.
    private bool _pendingCycle;
    // Default true: a letter jump also selects the target row. --no-select restores scroll-only.
    private readonly bool _autoSelect;
    private double _lastRequestedPct;
    private DateTime _lastScrollAt = DateTime.MinValue;
    private bool _scrollInFlight;
    private double? _pendingPct;
    private int _pendingScrollViewIndex;
    private string _pendingScrollName = string.Empty;
    private DateTime _lastQaWrite = DateTime.MinValue;
    private bool _qaDirty;
    private DateTime _lastThemeCheck = DateTime.MinValue;
    private IndexBarTheme _theme = IndexBarTheme.Light;
    private string _lastStatus = string.Empty;
    private bool _forceRefresh;
    private DateTime _lastShowLog = DateTime.MinValue;
    // Visibility gate (1.4.0): the bar exists only while the active view is Details and sorted
    // by Name (ascending or descending). Nothing is forced: no auto-sort, no header clicks and
    // no view changes. When the user picks another sort column or view mode the index hides
    // and the state poll brings it back once Details + Name sorting is active again.
    private bool _nameOrdered = true;
    private string _nameSort = string.Empty;
    private int _viewMode = -1;
    private bool _details;
    private string _sortColumn = string.Empty;
    private string _sortStatus = string.Empty;
    private string _sortDir = string.Empty;
    private bool _toastVisible;
    private string _toastText = string.Empty;
    private double _toastX, _toastY, _toastW, _toastH;
    private char? _toastLetter;
    private double _toastRowDip;

    // Live window following.  The WinEvent/timer tracker reports the Explorer window rectangle as
    // the user drags/resizes it; ApplyLiveChrome translates the cached DIP calibration to the new
    // rectangle without any UIA round-trip, so the bar and toast stay glued to the window at frame
    // rate instead of waiting for the next bridge state (which can block for the whole drag).
    private readonly WindowTracker _tracker = new();
    private ChromeCalibration? _calibration;
    private bool _liveValid;
    private long _chromeEpoch;
    private bool _disposed;

    public bool IsBarShown => _barShown;
    public long AttachedHwnd => _attachedHwnd;

    public ExplorerController(
        BridgeClient bridge,
        OverlayWindow overlay,
        TargetToastWindow toast,
        long forcedHwnd,
        string? stateFile,
        Action<string>? statusSink,
        bool autoSelect = true)
    {
        _bridge = bridge;
        _overlay = overlay;
        _bar = overlay.Bar;
        _toast = toast;
        _forcedHwnd = forcedHwnd;
        _stateFile = stateFile;
        _statusSink = statusSink;
        _autoSelect = autoSelect;
        _bar.LetterActivated += OnLetterActivated;
        _bar.DragStarted += OnDragStarted;
        _bar.DragCompleted += OnDragCompleted;
        _tracker.Moved += OnWindowMoved;
        _tracker.InteractionEnded += OnInteractionEnded;
        _tracker.SystemStateChanged += OnSystemStateChanged;
        _toast.Dismissed += OnToastDismissed;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tracker.Moved -= OnWindowMoved;
        _tracker.InteractionEnded -= OnInteractionEnded;
        _tracker.SystemStateChanged -= OnSystemStateChanged;
        _toast.Dismissed -= OnToastDismissed;
        _bar.LetterActivated -= OnLetterActivated;
        _bar.DragStarted -= OnDragStarted;
        _bar.DragCompleted -= OnDragCompleted;
        _tracker.Dispose();
    }

    public void Refresh()
    {
        Log.Info("manual refresh requested");
        _forceRefresh = true;
        _viewDirty = true;
        _viewUnsupported = false;
        _unsupportedReason = "unsupported-view";
        _viewAttempts = 0;
        _view = null;
        _model = null;
        _comSignature = string.Empty;
        _lastStateAt = DateTime.MinValue;
        _lastViewAttempt = DateTime.MinValue;
        _activeLetter = null;
        _bar.SetActive(null);
        ResetSortInfo();
        _pendingCycle = false;
        _targetPos = 0;
        _calibration = null;
        _liveValid = false;
        _chromeEpoch++;
        Hide("refreshing");
        _qaDirty = true;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        Log.Info($"controller start (forcedHwnd={_forcedHwnd}, qa={_stateFile != null})");
        _theme = ReadTheme();
        _overlay.ApplyTheme(_theme);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await TickAsync(ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Error("tick failed", ex);
                await Task.Delay(250, ct).ConfigureAwait(true);
            }
            try
            {
                await Task.Delay(TickMs, ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        Log.Info("controller stopped");
    }

    // ---------------------------------------------------------------------------------------------
    // Main loop
    // ---------------------------------------------------------------------------------------------

    private async Task TickAsync(CancellationToken ct)
    {
        DateTime now = DateTime.UtcNow;

        if (now - _lastThemeCheck > TimeSpan.FromMilliseconds(1500))
        {
            _lastThemeCheck = now;
            var theme = ReadTheme();
            if (theme != _theme)
            {
                _theme = theme;
                _overlay.ApplyTheme(theme);
                _toast.ApplyTheme(theme, _bar.AccentColor);
                _qaDirty = true;
            }
        }

        long target = ResolveTarget();
        if (target == 0)
        {
            if (_barShown || _hideReason != "not-foreground") Hide("not-foreground");
            if (_attachedHwnd != 0 && _forcedHwnd == 0) Detach("not-foreground");
            MaybeWriteQa(now, force: false);
            return;
        }

        if (target != _attachedHwnd)
        {
            Attach(target);
        }

        if (!NativeMethods.IsAlive(target) || NativeMethods.IsMinimized(target))
        {
            // Keep the two cases distinct in the QA state/log: a minimized Explorer is still attached and
            // will come back, while a closed window is truly gone.
            Hide(NativeMethods.IsAlive(target) ? "minimized" : "window-gone");
            MaybeWriteQa(now, force: false);
            return;
        }

        // While the user is dragging/resizing the window, bridge queries can block for the whole
        // drag and return geometry from before the move. Skip them; WindowTracker moves the chrome
        // live, and OnInteractionEnded schedules one fresh read once the gesture has settled.
        bool interacting = _tracker.IsInteracting;
        bool stateDue = !interacting &&
            (_forceRefresh || now - _lastStateAt >= TimeSpan.FromMilliseconds(_barShown ? StateIntervalMs : StateIntervalAttachMs));
        bool scrollBusy = _scrollInFlight || _pendingPct.HasValue;
        if (stateDue && !scrollBusy)
        {
            _forceRefresh = false;
            _lastStateAt = now;
            await ApplyStateAsync(target, now, ct).ConfigureAwait(true);
        }

        // Geometry can only be recomputed from fresh state; ApplyStateAsync is the only place that
        // shows the bar. If we're already shown and state was skipped due to a drag, keep it.
        MaybeWriteQa(now, force: false);
    }

    private long ResolveTarget()
    {
        if (_forcedHwnd != 0)
        {
            return NativeMethods.IsAlive(new IntPtr(_forcedHwnd)) ? _forcedHwnd : 0;
        }

        IntPtr fg = NativeMethods.GetForeground();
        if (fg == IntPtr.Zero) return 0;

        // Clicking the bar or its toast must not count as leaving Explorer.
        if (fg == _overlay.Handle || fg == _toast.Handle)
        {
            return _attachedHwnd != 0 && NativeMethods.IsAlive(new IntPtr(_attachedHwnd)) ? _attachedHwnd : 0;
        }

        if (NativeMethods.IsExplorerWindow(fg) && !NativeMethods.IsMinimized(fg))
        {
            return fg.ToInt64();
        }

        // Explorer-owned transient surfaces (right-click menu, address-bar suggestion popup, XAML
        // popup hosts) briefly take the foreground while the user interacts with them. Follow the
        // owning Explorer window instead of hiding the bar and flickering it back in. Deliberately
        // exclude #32770 dialogs (properties, security prompts, etc.): those are separate tasks.
        if (IsTransientExplorerPopup(fg))
        {
            for (IntPtr owner = NativeMethods.GetOwnerWindow(fg); owner != IntPtr.Zero; owner = NativeMethods.GetOwnerWindow(owner))
            {
                if (NativeMethods.IsExplorerWindow(owner))
                {
                    return NativeMethods.IsMinimized(owner) ? 0 : owner.ToInt64();
                }
            }
            IntPtr root = NativeMethods.GetRootWindow(fg);
            if (root != fg && NativeMethods.IsExplorerWindow(root) && !NativeMethods.IsMinimized(root))
            {
                return root.ToInt64();
            }
        }
        return 0;
    }

    private static bool IsTransientExplorerPopup(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        string cls = NativeMethods.GetWindowClass(hwnd);
        return cls is "#32768" or "AutoSuggestPopup" or "PopupHost" or "Windows.UI.Core.CoreWindow"
            or "Xaml_WindowedPopupClass" or "ForegroundStaging";
    }

    private static bool SameRect(in NativeMethods.RECT a, in NativeMethods.RECT b) =>
        a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

    private void Attach(long hwnd)
    {
        Log.Info($"attach hwnd={hwnd}");
        Hide("attaching");
        _attachedHwnd = hwnd;
        _tracker.Attach(new IntPtr(hwnd));
        _calibration = null;
        _liveValid = false;
        _chromeEpoch++;
        _pendingCycle = false;
        _toastLetter = null;
        _comSignature = string.Empty;
        _viewDirty = true;
        _viewUnsupported = false;
        _unsupportedReason = "unsupported-view";
        _viewAttempts = 0;
        _view = null;
        _model = null;
        _metrics = null;
        _rows = new List<BridgeRow>();
        _lastScrollInfo = null;
        _selection = new List<string>();
        _lastStateAt = DateTime.MinValue;
        _lastViewAttempt = DateTime.MinValue;
        _activeLetter = null;
        _bar.SetActive(null);
        _tab = 0;
        _tabName = string.Empty;
        _path = string.Empty;
        ResetSortInfo();
    }

    private void Detach(string hideReason = "detached")
    {
        Log.Info($"detach hwnd={_attachedHwnd} ({hideReason})");
        Hide(hideReason);
        _tracker.Detach();
        _attachedHwnd = 0;
        _calibration = null;
        _liveValid = false;
        _chromeEpoch++;
        _pendingCycle = false;
        _toastLetter = null;
        _comSignature = string.Empty;
        _view = null;
        _model = null;
        _metrics = null;
        _rows = new List<BridgeRow>();
        _activeLetter = null;
        _bar.SetActive(null);
        _lastScrollInfo = null;
        _selection = new List<string>();
        _tab = 0;
        _tabName = string.Empty;
        _path = string.Empty;
        ResetSortInfo();
        _qaDirty = true;
    }

    // ---------------------------------------------------------------------------------------------
    // Bridge state -> model -> show/hide
    // ---------------------------------------------------------------------------------------------

    private async Task ApplyStateAsync(long target, DateTime now, CancellationToken ct)
    {
        // A UIA/COM state query issued while the user is dragging the window can block for most of
        // the drag and then return a pre-move geometry.  Remember the epoch + window rectangle so
        // that such a stale answer is thrown away instead of yanking the bar back to the old spot.
        long epoch0 = _chromeEpoch;
        bool hadWinBefore = NativeMethods.TryGetWindowRect(new IntPtr(target), out NativeMethods.RECT winBefore);

        BridgeState st;
        try
        {
            st = await _bridge.StateAsync(target, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error("state call failed", ex);
            if (_chromeEpoch != epoch0 || _tracker.IsInteracting)
            {
                _forceRefresh = true;
                _lastStateAt = DateTime.MinValue;
                return;
            }
            Hide("bridge-error");
            return;
        }

        bool movedDuringQuery = _chromeEpoch != epoch0 || _tracker.IsInteracting || _attachedHwnd != target;
        if (!movedDuringQuery && NativeMethods.TryGetWindowRect(new IntPtr(target), out NativeMethods.RECT winAfter))
        {
            if (!hadWinBefore || !SameRect(winBefore, winAfter)) movedDuringQuery = true;
        }
        if (movedDuringQuery)
        {
            Log.Info("state result discarded: window moved while querying; will re-read after the move");
            _forceRefresh = true;
            _lastStateAt = DateTime.MinValue;
            return;
        }

        if (st.Id != 0 && st.Id != 0) { /* id echo is informational only */ }
        if (!st.Ok)
        {
            Log.Warn($"state not ok: code={st.Code} error={st.Error}");
            if (st.Code == "no-window")
            {
                // Explorer may be (re)starting; stay attached, retry on the next poll.
                Hide("no-window");
            }
            else
            {
                Hide("state:" + (st.Code ?? "error"));
            }
            return;
        }

        if (!st.UiaOk)
        {
            Hide("uia-unavailable");
            return;
        }

        if (!st.IsFs)
        {
            // Home / Gallery / This PC and other virtual roots have no folder to index. The bridge
            // also withholds the list for them, so never fall through to a stale view from the
            // previous tab: clear everything and hide until a real folder is active again.
            _path = string.Empty;
            _tab = st.Tab;
            _tabName = st.TabNames.Count > st.Tab && st.Tab >= 0 ? st.TabNames[st.Tab] : (st.TabNames.FirstOrDefault() ?? string.Empty);
            _model = null;
            _view = null;
            _viewDirty = true;
            _viewUnsupported = false;
            _unsupportedReason = "unsupported-view";
            _viewAttempts = 0;
            _comSignature = string.Empty;
            _rows.Clear();
            _selection = new List<string>();
            _lastScrollInfo = null;
            _activeLetter = null;
            _bar.SetActive(null);
            _viewMode = st.ViewMode;
            _details = false;
            _sortColumn = st.SortColumn ?? string.Empty;
            _sortStatus = st.SortStatus ?? string.Empty;
            _sortDir = st.SortDir ?? string.Empty;
            _nameOrdered = false;
            _nameSort = string.Empty;
            _calibration = null;
            _liveValid = false;
            _chromeEpoch++;
            Hide("non-filesystem");
            return;
        }

        // Visibility contract (1.4.0): show the index bar only while the active view is Details
        // and sorted by Name (ascending or descending). Stage 1 decides from the view mode,
        // column headers and sort indicator before any row list is fetched. Nothing is forced:
        // if the sort is Type/Date/Size or the view is Tiles/List/Content/icons, clear the index
        // and hide; Stage 2 below re-checks the real row order once the view names are read.
        _viewMode = st.ViewMode;
        _details = ViewGate.IsDetails(st.ViewMode, st.Columns.Count);
        _sortColumn = st.SortColumn ?? string.Empty;
        _sortStatus = st.SortStatus ?? string.Empty;
        _sortDir = st.SortDir ?? string.Empty;
        if (st.IsFs)
        {
            ViewGateDecision pre = ViewGate.PreView(st.ViewMode, st.Columns.Count, _sortColumn);
            if (pre != ViewGateDecision.Indexable)
            {
                HideForViewGate(ViewGate.Reason(pre)!, st);
                return;
            }
        }

        if (st.List == null || st.Rows.Count == 0)
        {
            if (st.Code == "no-list" || st.IsFs)
            {
                if (st.ComItems.Count == 0 && st.IsFs)
                {
                    // An empty folder has no index at all: clear the previous folder's model so QA
                    // state, letters and the (hidden) bar cannot show stale entries from before.
                    _path = st.Path ?? string.Empty;
                    _tab = st.Tab;
                    _tabName = st.TabNames.Count > st.Tab && st.Tab >= 0 ? st.TabNames[st.Tab] : (st.TabNames.FirstOrDefault() ?? string.Empty);
                    _model = null;
                    _rows.Clear();
                    _activeLetter = null;
                    _bar.SetActive(null);
                    _selection = new List<string>();
                    _lastScrollInfo = null;
                    _comSignature = string.Empty;
                    _viewDirty = true;
                    _viewUnsupported = false;
                    _unsupportedReason = "unsupported-view";
                    _viewAttempts = 0;
                    _view = null;
                    ResetSortInfo();
                    _viewMode = st.ViewMode;
                    _details = ViewGate.IsDetails(st.ViewMode, st.Columns.Count);
                    _sortColumn = st.SortColumn ?? string.Empty;
                    _sortStatus = st.SortStatus ?? string.Empty;
                    _sortDir = st.SortDir ?? string.Empty;
                    _nameOrdered = _details;
                    _nameSort = _details ? (_sortDir == "desc" ? "desc" : "asc") : string.Empty;
                    Hide("empty");
                }
                else
                {
                    Hide("list-not-ready");
                }
            }
            else
            {
                Hide("no-list");
            }
            return;
        }

        string sig = BuildComSignature(st);
        if (sig != _comSignature)
        {
            Log.Info($"view signature changed: path='{st.Path}' tab={st.Tab} items={st.ComItems.Count}");
            _comSignature = sig;
            _viewDirty = true;
            _viewUnsupported = false;
            _unsupportedReason = "unsupported-view";
            _viewAttempts = 0;
            _view = null;
            _model = null;
            _lastViewAttempt = DateTime.MinValue;
            _activeLetter = null;
            _bar.SetActive(null);
            Hide("directory-changed");
        }

        _path = st.Path ?? string.Empty;
        _tab = st.Tab;
        _tabName = st.TabNames.Count > st.Tab && st.Tab >= 0 ? st.TabNames[st.Tab] : (st.TabNames.FirstOrDefault() ?? string.Empty);
        _lastScrollInfo = st.Scroll;
        _selection = st.Selection ?? new List<string>();
        _rows = st.Rows;

        if (st.Scroll != null)
        {
            // Manual scroll while a letter is active clears the highlight once the scroll has settled
            // away from where we last put it.
            if (_activeLetter != null &&
                now - _lastScrollAt > TimeSpan.FromMilliseconds(700) &&
                !_scrollInFlight && !_pendingPct.HasValue &&
                Math.Abs(st.Scroll.Pct - _lastRequestedPct) > 1.5)
            {
                _activeLetter = null;
                _bar.SetActive(null);
                HideToast();
                _qaDirty = true;
            }
        }

        if (_viewUnsupported)
        {
            // A real view/rows mismatch, an unsupported layout or an over-large folder is not a
            // transient condition; retrying UIA every second would only burn CPU while the user is
            // looking at a view we cannot navigate. Stay hidden until the folder/refresh changes.
            Hide(_unsupportedReason);
            return;
        }

        if (_view == null || _viewDirty)
        {
            if (now - _lastViewAttempt < TimeSpan.FromMilliseconds(ViewRetryMs)) return;
            _lastViewAttempt = now;
            await FetchViewAsync(target, st, ct).ConfigureAwait(true);
            if (_view == null) return;
            _viewDirty = false;
        }

        if (_view == null || _view.Count == 0)
        {
            Hide(st.ComItems.Count == 0 ? "empty" : "view-empty");
            return;
        }

        // Rows and view must agree: a row name that ICP doesn't report means the view changed under
        // us or ICP is not reliable here; retry and eventually hide rather than jump to a wrong row.
        var viewSet = new HashSet<string>(_view, StringComparer.OrdinalIgnoreCase);
        if (_rows.Any(r => !viewSet.Contains(r.N)))
        {
            _viewAttempts++;
            Log.Warn($"view/rows mismatch (attempt {_viewAttempts}): rows={_rows.Count} view={_view.Count}");
            _view = null;
            _model = null;
            _viewDirty = true;
            _lastViewAttempt = DateTime.MinValue;
            if (_viewAttempts >= ViewMaxAttempts)
            {
                _viewUnsupported = true;
                _unsupportedReason = "view-mismatch";
                _lastViewAttempt = DateTime.UtcNow;
                Log.Warn("view/rows mismatch persisted; hiding index until the folder changes or refresh");
            }
            Hide("view-mismatch");
            return;
        }

        if (_model == null)
        {
            // The index mirrors what the user sees: files AND folders. Which names exist and in
            // what order is read from the live view; COM only supplies the folder flags needed
            // to verify the row order and to mark file-first targets.
            var folderMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in st.ComItems) folderMap[it.N] = it.F;

            // COM names are the primary source for folder flags. If a name is missing from COM
            // (hidden / system / a race with a file being created), fall back to the filesystem so
            // a folder can never be mistaken for a file and flip the sort check.
            bool IsFolderName(string n) =>
                folderMap.TryGetValue(n, out bool f) ? f : SafeIsDirectory(_path, n);

            // Stage 2 of the visibility contract: the column header says Name, now prove it with
            // the real row order. Name ascending (folders then files) and Name descending (the
            // whole list reversed: files first) are both supported; any other order means the
            // view is sorted by another column (or is in transition) and the bar must not show.
            // Strictly read-only: no header clicks, no re-sorting, no view changes.
            NameSort actualSort = NameOrder.GetNameSort(_view, folderMap, IsFolderName);
            ViewGateDecision post = ViewGate.PostView(_sortColumn, actualSort);
            if (post != ViewGateDecision.Indexable)
            {
                string reason = ViewGate.Reason(post)!;
                if (_hideReason != reason)
                {
                    Log.Warn($"sort check failed: sortColumn='{_sortColumn}' sortStatus='{_sortStatus}' actual={actualSort} path='{_path}'; hiding ({reason})");
                }
                _nameOrdered = false;
                _nameSort = string.Empty;
                Hide(reason);
                return;
            }

            string sortDir = ViewGate.DirectionFor(_sortDir, actualSort, _view.Count);
            _nameSort = sortDir;
            _nameOrdered = true;

            _model = IndexModel.Build(_view, excludeFolders: null, isFolder: IsFolderName);
            _bar.SetLetters(_model.Letters, animate: false);
            Log.Info($"model built: items={_model.FileCount} view={_model.ViewCount} letters={new string(_model.Letters.ToArray())} nameSort={sortDir} sortColumn='{_sortColumn}' sortStatus='{_sortStatus}'");
        }

        if (_model.FileCount == 0 || _model.Letters.Count == 0)
        {
            Hide("no-files");
            return;
        }

        // ---- geometry ----
        double scale = NativeMethods.GetDpiScale(new IntPtr(target));
        if (scale <= 0.1) scale = 1.0;
        if (!NativeMethods.TryGetWindowRect(new IntPtr(target), out NativeMethods.RECT winRect))
        {
            Hide("window-gone");
            return;
        }
        var win = new WindowRect(winRect.Left, winRect.Top, winRect.Width, winRect.Height);

        var list = st.List;
        double listTop = list.Y;
        double listHeight = list.H;
        double listBottom = list.Y + list.H;
        double headerBottom = st.Header != null
            ? st.Header.Y + st.Header.H
            : listTop + 27.0 * scale;

        double rowHeight = Median(_rows.Select(r => r.H).Where(v => v > 1).ToList());
        if (rowHeight <= 0 || rowHeight > 200 * scale) rowHeight = 24.0 * scale;

        var ys = _rows.Select(r => r.Y).OrderBy(v => v).ToList();
        var diffs = new List<double>();
        for (int i = 1; i < ys.Count; i++)
        {
            double d = ys[i] - ys[i - 1];
            if (d > 1) diffs.Add(d);
        }
        double pitch = Median(diffs);
        if (pitch <= 0 || pitch > 300 * scale) pitch = 28.0 * scale;
        if (pitch < rowHeight) pitch = rowHeight;

        // Grid / tiles / icons: rows no longer share the same x. The single-column index assumes a
        // details-style list, so hide rather than jump to the wrong visual position.
        double minX = _rows.Min(r => r.X);
        double maxX = _rows.Max(r => r.X);
        if (maxX - minX > 2.0 * scale)
        {
            _viewUnsupported = true;
            _unsupportedReason = "unsupported-view";
            Hide("unsupported-view");
            return;
        }

        double rowRight = _rows.Max(r => r.X + r.W);
        double gutterRight = list.X + list.W - 17.0 * scale;
        double gap = gutterRight - rowRight;
        double listHeightDip = listHeight / scale;

        _rowRight = rowRight;
        _gutterRight = gutterRight;
        _gap = gap;
        _listX = list.X;
        _listY = list.Y;
        _listW = list.W;
        _listH = list.H;

        // Compute the bar geometry even when it is about to be hidden for lack of room, so the live
        // follower can bring it back as soon as the user widens the window again. (Hide keeps the
        // calibration for the geometry-only reasons no-gutter / too-short.)
        _bar.AvailableHeight = listHeightDip;
        double barHeightDip = _bar.DesiredHeightFor(listHeightDip);
        double barHeight = Math.Round(barHeightDip * scale);
        double barWidth = Math.Round(BarWidthDip * scale);
        double windowLeft = Math.Round(gutterRight - 50.0 * scale);
        double windowTop = Math.Round(listTop + (listHeight - barHeight) / 2.0);

        _barWindowLeft = windowLeft;
        _barWindowTop = windowTop;
        _barWindowWidth = barWidth;
        _barWindowHeight = barHeight;

        int viewCount = Math.Max(_view.Count, _rows.Count);
        var metrics = new ScrollMetrics(listTop, listBottom, headerBottom, rowHeight, pitch, scale, viewCount);
        _metrics = metrics;

        ScreenRect? headerRect = st.Header != null
            ? new ScreenRect(st.Header.X, st.Header.Y, st.Header.W, st.Header.H)
            : null;
        _calibration = OverlayLayout.TryCalibrate(win, scale,
            new ScreenRect(list.X, list.Y, list.W, list.H), headerRect,
            rowRight, gutterRight, windowLeft, barWidth, pitch, rowHeight, viewCount);
        _liveValid = _calibration != null;
        if (!_liveValid)
        {
            Log.Warn("live-follow geometry could not be calibrated; the bar will only move on the next state read");
        }

        if (listHeightDip < MinListHeightDip)
        {
            Hide("too-short");
            return;
        }
        if (gap < MinGutterDip * scale)
        {
            Hide("no-gutter");
            return;
        }

        _overlay.ShowAt((int)windowLeft, (int)windowTop, (int)barWidth, (int)barHeight, activateBar: false,
            ownerHwnd: new IntPtr(target));
        if (_stateFile != null) _overlay.UpdateLayout();

        bool wasShown = _barShown;
        _barShown = true;
        if (_hideReason != string.Empty)
        {
            _hideReason = string.Empty;
            _qaDirty = true;
        }
        _lastLoggedHide = string.Empty;
        if (!wasShown || now - _lastShowLog > TimeSpan.FromSeconds(5))
        {
            _lastShowLog = now;
            Log.Info($"bar shown at {windowLeft},{windowTop} {barWidth}x{barHeight} " +
                     $"letters={new string(_model.Letters.ToArray())} path='{_path}' gap={gap:0}px");
        }
        UpdateStatus();
        _qaDirty = true;
    }

    private async Task FetchViewAsync(long target, BridgeState st, CancellationToken ct)
    {
        _lastViewAttempt = DateTime.UtcNow;
        try
        {
            // Pass the tab/path the COM snapshot was built from. The bridge answers with the pane it
            // actually read and rejects the call when the active tab changed in between, so a view
            // can never be combined with another folder's COM list, tab name or sort decision.
            var vr = await _bridge.ViewAsync(target, st.Tab, st.Path, ct).ConfigureAwait(true);
            if (!vr.Ok)
            {
                if (vr.Code == "context-changed")
                {
                    Log.Info($"view discarded: active tab/pane changed while reading (expected tab={st.Tab} path='{st.Path}')");
                    _forceRefresh = true;
                    _lastStateAt = DateTime.MinValue;
                    _viewDirty = true;
                    return;
                }
                Log.Warn($"view not ready: ok={vr.Ok} code={vr.Code} err={vr.Error}");
                return;
            }
            if (vr.Tab != st.Tab || !string.Equals(vr.Path ?? string.Empty, st.Path ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                Log.Info($"view discarded: belongs to tab={vr.Tab} path='{vr.Path}', expected tab={st.Tab} path='{st.Path}'");
                _forceRefresh = true;
                _lastStateAt = DateTime.MinValue;
                _viewDirty = true;
                return;
            }
            if (vr.ViewNames.Count == 0)
            {
                if (st.ComItems.Count == 0)
                {
                    // Empty folder: nothing to index.
                    _view = new List<string>();
                    _viewDirty = false;
                }
                else
                {
                    Log.Warn($"view not ready: empty names for a folder with {st.ComItems.Count} items");
                }
                return;
            }

            if (vr.Truncated)
            {
                // A partial order would silently mis-map every letter after the cut. Hide and do not
                // keep re-querying a folder that is beyond what this bridge can enumerate.
                _view = null;
                _viewDirty = true;
                _viewUnsupported = true;
                _unsupportedReason = "view-too-large";
                Log.Warn($"view enumeration truncated at {vr.ViewNames.Count} items; index hidden for this folder");
                return;
            }

            _view = vr.ViewNames;
            _viewDirty = false;
            if (vr.Fallback) Log.Warn("view names came from the COM fallback (may include hidden items)");
            _qaDirty = true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error("view call failed", ex);
        }
    }

    private static string BuildComSignature(BridgeState st)
    {
        // ComItems are the "what is in this folder" content snapshot (names + folder flags). When
        // files are added, removed or renamed, this changes and forces a fresh UIA view fetch. The
        // display order itself always comes from the UIA view, never from this list.
        var sb = new System.Text.StringBuilder(256);
        sb.Append(st.Path ?? st.Loc).Append('\u001f').Append(st.Tab).Append('\u001f').Append(st.IsFs ? '1' : '0');
        // View mode and sort indicators are part of the signature so switching Details <-> Tiles
        // or Name <-> Type invalidates the cached view even when the folder contents are unchanged.
        sb.Append('\u001f').Append(st.ViewMode).Append('\u001f').Append(st.Details ? '1' : '0')
          .Append('\u001f').Append(st.SortColumn ?? string.Empty)
          .Append('\u001f').Append(st.SortStatus ?? string.Empty)
          .Append('\u001f').Append(st.SortDir ?? string.Empty);
        foreach (var it in st.ComItems)
        {
            sb.Append('\u001e').Append(it.F ? 'd' : 'f').Append(it.N);
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------------------------------------
    // Scrolling
    // ---------------------------------------------------------------------------------------------

    private void OnLetterActivated(object? sender, IndexBarLetterEventArgs e)
    {
        if (!_barShown || _metrics == null || _model == null) return;
        var group = _model.Find(e.Letter);
        if (group == null || group.Runs.Count == 0) return;

        // One letter can own several runs: Explorer sorts folders before files, so a folder "Alpha"
        // and a file "apple-01.txt" both map to A but sit in different blocks (a Han file can add
        // yet another block after the Latin ones). Target order starts at the first run containing
        // a file, so the first click lands on and selects the first file of the letter; a letter
        // that only exists on folders falls back to its first folder. When the letter is already
        // active and has more than one target, the press is deferred: a plain click (no drag)
        // cycles to the next run on release, while a drag starting on the active letter still goes
        // to target 0 of every letter it reaches. A single-target letter re-activates its target.
        int total = group.TargetCount;
        bool sameActiveLetter = !e.IsDragging && _activeLetter == group.Letter;
        if (sameActiveLetter && total > 1)
        {
            _pendingCycle = true;
            _qaDirty = true;
            Log.Info($"letter {group.Letter}: press on active multi-target letter; cycle deferred (currently target {_targetPos + 1}/{total})");
            return;
        }

        _pendingCycle = false;
        int targetPos = sameActiveLetter ? Math.Clamp(_targetPos, 0, total - 1) : 0;
        _targetPos = targetPos;
        ActivateGroup(group, targetPos, e.IsDragging, "activate");
    }

    /// <summary>
    /// Jump to one target of a letter, select it, and remember which target is current. A target
    /// is the first file of the chosen run (or the run's first row when the run is folder-only), so
    /// the selected row is the first file of that initial and lands at the top of the list (or as
    /// close to the top as the scroll range allows; the toast then names the selected row).
    /// </summary>
    private void ActivateGroup(IndexGroup group, int targetPos, bool isDragging, string via)
    {
        if (_metrics == null || group.Runs.Count == 0) return;
        int total = group.TargetCount;
        if (total <= 0) return;
        targetPos = ((targetPos % total) + total) % total;
        IndexTarget target = IndexModel.ResolveTarget(group, targetPos);
        double pct = ScrollMath.PercentForViewIndex(_metrics.Value, target.ViewIndex);

        _targetPos = targetPos;
        _activeLetter = group.Letter;
        _bar.SetActive(group.Letter);
        _lastRequestedPct = pct;
        _lastScrollAt = DateTime.UtcNow;
        _qaDirty = true;
        Log.Info($"letter {group.Letter}: target='{target.Name}' viewIndex={target.ViewIndex} pct={pct:0.00} dragging={isDragging} targetPos={targetPos + 1}/{total} run={target.RunIndex + 1}/{group.Runs.Count} isFile={target.IsFile} select={_autoSelect} via={via}");

        QueueScroll(pct, target.ViewIndex, target.Name);
        string runPrefix = total > 1 ? $"({targetPos + 1}/{total}) " : string.Empty;
        ShowTargetToast(group.Letter, runPrefix + target.Name);
    }

    /// <summary>
    /// Show the "letter · target" toast next to the bar.  It only appears when the empty gutter is
    /// wide enough for both the bar and the toast, so it can never sit on top of file names.  This
    /// is what makes a near-end target unambiguous: the scroll is clamped at 100%, so the row is
    /// visible at the bottom rather than at the top, and the toast names the file that was targeted.
    /// </summary>
    private void ShowTargetToast(char letter, string targetName)
    {
        if (!_barShown || _model == null) return;
        double scale = CurrentScale();
        if (scale <= 0.1) scale = 1.0;
        double needed = (50.0 + 8.0 + TargetToastWindow.WidthDip + 8.0) * scale;
        if (_gap < needed || !_bar.TryGetRowCenter(letter, out Point p))
        {
            HideToast();
            return;
        }

        double toastW = Math.Round(TargetToastWindow.WidthDip * scale);
        double toastH = Math.Round(TargetToastWindow.HeightDip * scale);
        double rowCenter = _barWindowTop + p.Y * scale;
        double minTop = _listY + 8.0 * scale;
        double maxTop = _listY + _listH - toastH - 8.0 * scale;
        double top = rowCenter - toastH / 2.0;
        if (top < minTop) top = minTop;
        if (maxTop >= minTop && top > maxTop) top = maxTop;
        int left = (int)Math.Round(_barWindowLeft - (TargetToastWindow.WidthDip + 8.0) * scale);
        int topPx = (int)Math.Round(top);
        int wPx = (int)Math.Round(toastW);
        int hPx = (int)Math.Round(toastH);

        _toast.ShowToast(letter, targetName, left, topPx, wPx, hPx, _theme, _bar.AccentColor,
            ownerHwnd: new IntPtr(_attachedHwnd));
        _toastVisible = true;
        _toastText = $"{letter} · {targetName}";
        _toastLetter = letter;
        _toastRowDip = p.Y;
        _toastX = left;
        _toastY = topPx;
        _toastW = wPx;
        _toastH = hPx;
        _qaDirty = true;
    }

    private void HideToast()
    {
        _toast.HideToast();
        _toastLetter = null;
        if (!_toastVisible && string.IsNullOrEmpty(_toastText)) return;
        _toastVisible = false;
        _toastText = string.Empty;
        _qaDirty = true;
    }

    private void OnToastDismissed(object? sender, EventArgs e)
    {
        // The toast's own timer hid it. Keep controller/QA state in sync, otherwise QA would keep
        // reporting a visible toast (and a later live window move would try to reposition a hidden
        // toast window).
        _toastLetter = null;
        if (!_toastVisible && string.IsNullOrEmpty(_toastText)) return;
        _toastVisible = false;
        _toastText = string.Empty;
        _qaDirty = true;
    }

    // ---------------------------------------------------------------------------------------------
    // Live window following (WinEvent + timer; no UIA/bridge calls on this path)
    // ---------------------------------------------------------------------------------------------

    private void OnWindowMoved(object? sender, WindowMoveEventArgs e)
    {
        _chromeEpoch++;
        if (_attachedHwnd == 0 || _disposed) return;
        ApplyLiveChrome(e.Rect, e.Scale);
    }

    private void OnInteractionEnded(object? sender, EventArgs e)
    {
        if (_attachedHwnd == 0 || _disposed) return;
        Log.Info("window interaction settled; re-reading state");
        _forceRefresh = true;
        _lastStateAt = DateTime.MinValue;
        _qaDirty = true;
    }

    /// <summary>
    /// Reacts in the same turn as foreground switches and minimize/restore events instead of waiting
    /// for the next 90 ms tick. This is what prevents the bar from lingering over another app (or
    /// over a minimized Explorer) for a visible moment, and makes the bar appear promptly when
    /// Explorer comes back to the foreground.
    /// </summary>
    private void OnSystemStateChanged(object? sender, WindowSystemEventArgs e)
    {
        if (_disposed) return;
        if (e.Reason == "minimize-start")
        {
            // Only the attached window's own minimize matters; minimizing some other Explorer
            // window must not take the bar away from the one the user is looking at.
            if (_attachedHwnd != 0 && e.Hwnd == new IntPtr(_attachedHwnd)) Hide("minimized");
            _qaDirty = true;
            return;
        }

        long target = _forcedHwnd != 0 ? _forcedHwnd : ResolveTarget();
        if (target == 0)
        {
            if (_barShown || _toastVisible || _hideReason != "not-foreground")
            {
                Hide("not-foreground");
                _qaDirty = true;
            }
            return;
        }
        if (_attachedHwnd != 0 && NativeMethods.IsMinimized(target))
        {
            if (_barShown || _hideReason != "minimized") Hide("minimized");
            _qaDirty = true;
            return;
        }
        // Explorer just came back to the foreground and was raised above our non-topmost overlay.
        // Re-insert the bar/toast directly above Explorer now (same turn) so the bar does not stay
        // hidden behind Explorer's client area until the next bridge state arrives. The insertion
        // point is the Explorer window itself, so any other window that is still above Explorer
        // continues to cover the bar.
        RaiseChromeAbove(target);
        _forceRefresh = true;
        _lastStateAt = DateTime.MinValue;
        _qaDirty = true;
    }

    /// <summary>
    /// Put the visible bar (and a visible toast) back directly above the attached Explorer window
    /// in z-order. Never called with HWND_TOPMOST; windows above Explorer keep covering the bar.
    /// </summary>
    private void RaiseChromeAbove(long target)
    {
        if (target == 0 || _attachedHwnd != target) return;
        IntPtr owner = new IntPtr(target);
        if (_barShown) _overlay.RaiseAbove(owner);
        if (_toastVisible) _toast.RaiseAbove(owner);
    }

    private static bool SafeIsDirectory(string dir, string name)
    {
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) return false;
        try { return Directory.Exists(Path.Combine(dir, name)); }
        catch { return false; }
    }

    /// <summary>
    /// Re-position the bar (and a visible toast) for the window's current rectangle using the
    /// cached DIP calibration. Runs for every WinEvent/timer sample during a move or resize; it
    /// must stay allocation-light and must never touch UIA, COM or the bridge.
    /// </summary>
    private void ApplyLiveChrome(WindowRect win, double scale)
    {
        if (!_liveValid || _calibration == null || _model == null || _model.Letters.Count == 0) return;
        if (scale <= 0.1) scale = 1.0;

        var live = OverlayLayout.ComputeLive(win, scale, _calibration, h => _bar.DesiredHeightFor(h));
        if (!live.Valid)
        {
            string reason = live.InvalidReason ?? "layout";
            if (!_barShown && _hideReason == reason) return;
            Hide(reason);
            return;
        }
        if (live.Metrics == null) return;

        _metrics = live.Metrics;
        _listX = live.ListLeft;
        _listY = live.ListTop;
        _listW = live.ListWidth;
        _listH = live.ListHeight;
        _rowRight = live.RowRight;
        _gutterRight = live.GutterRight;
        _gap = live.Gap;
        _barWindowLeft = live.BarLeft;
        _barWindowTop = live.BarTop;
        _barWindowWidth = live.BarWidth;
        _barWindowHeight = live.BarHeight;
        _bar.AvailableHeight = live.ListHeightDip;

        int left = (int)Math.Round(live.BarLeft);
        int top = (int)Math.Round(live.BarTop);
        int width = (int)Math.Round(live.BarWidth);
        int height = (int)Math.Round(live.BarHeight);

        if (_barShown)
        {
            _overlay.SetBounds(left, top, width, height, new IntPtr(_attachedHwnd));
        }
        else if (_hideReason is "no-gutter" or "too-short")
        {
            // The window was too narrow/short a moment ago and now fits again: bring the bar back
            // immediately, without waiting for the next state query.
            _overlay.ShowAt(left, top, width, height, activateBar: false, ownerHwnd: new IntPtr(_attachedHwnd));
            _barShown = true;
            _hideReason = string.Empty;
            _lastLoggedHide = string.Empty;
            Log.Info($"bar shown (live resume) at {left},{top} {width}x{height}");
            UpdateStatus();
        }
        else
        {
            // Hidden for a state reason (sorting, directory change, ...): do not resurrect the bar
            // from stale geometry while the fresh state is still pending.
            _qaDirty = true;
            return;
        }

        if (_toastVisible)
        {
            double rowDip = _toastRowDip;
            if (_toastLetter is char l && _bar.TryGetRowCenter(l, out Point tp)) rowDip = tp.Y;
            if (OverlayLayout.ToastFits(live))
            {
                var (tx, ty) = OverlayLayout.ComputeToast(live, rowDip);
                int tw = (int)Math.Round(OverlayLayout.ToastWidthDip * scale);
                int th = (int)Math.Round(OverlayLayout.ToastHeightDip * scale);
                int txi = (int)Math.Round(tx);
                int tyi = (int)Math.Round(ty);
                _toast.Reposition(txi, tyi, tw, th, new IntPtr(_attachedHwnd));
                _toastX = txi;
                _toastY = tyi;
                _toastW = tw;
                _toastH = th;
            }
            else
            {
                HideToast();
            }
        }
        _qaDirty = true;
    }

    private void OnDragStarted(object? sender, IndexBarLetterEventArgs e)
    {
        Log.Info($"drag start at {e.Letter}");
        _qaDirty = true;
    }

    private void OnDragCompleted(object? sender, IndexBarDragCompletedEventArgs e)
    {
        Log.Info($"drag completed at {e.Letter} wasDrag={e.WasDrag}");
        // A press on the already-active multi-target letter was deferred (see OnLetterActivated).
        // Only a plain click advances to the next target; a real drag keeps target 0 of the last
        // letter it reached through LetterActivated.
        if (!e.WasDrag && _pendingCycle)
        {
            _pendingCycle = false;
            if (_barShown && _metrics != null && _model != null)
            {
                var group = _model.Find(e.Letter);
                if (group != null && group.TargetCount > 1)
                {
                    int next = (_targetPos + 1) % group.TargetCount;
                    _targetPos = next;
                    ActivateGroup(group, next, isDragging: false, via: "cycle");
                    _qaDirty = true;
                    return;
                }
            }
        }
        _pendingCycle = false;
        // The final position was already requested through LetterActivated; make sure the newest
        // value is the one in flight.
        _qaDirty = true;
    }

    private void QueueScroll(double pct, int viewIndex, string name)
    {
        _pendingPct = pct;
        _pendingScrollViewIndex = viewIndex;
        _pendingScrollName = name;
        if (_scrollInFlight) return;
        _ = PumpScrollAsync();
    }

    private async Task PumpScrollAsync()
    {
        if (_scrollInFlight) return;
        _scrollInFlight = true;
        try
        {
            while (_pendingPct is double pct && _attachedHwnd != 0)
            {
                _pendingPct = null;
                // Capture the target that belongs to THIS pending value: a second activation can
                // overwrite the coalesced target while the bridge call is in flight, and the log /
                // QA attribution must match the percentage that was actually sent.
                int viewIndex = _pendingScrollViewIndex;
                string name = _pendingScrollName;
                long hwnd = _attachedHwnd;
                _lastScrollAt = DateTime.UtcNow;
                try
                {
                    // One bridge round-trip: scroll to the target row and, when auto-select is on,
                    // select that same row with UIA SelectionItemPattern. The bridge aligns the
                    // scroll before selecting and restores the alignment if the provider nudged the
                    // scroll while selecting, so the selected row is visible at the target position.
                    var res = await _bridge.ScrollAsync(hwnd, pct, _autoSelect, viewIndex, name).ConfigureAwait(true);
                    if (res.Ok)
                    {
                        if (res.Pct is double actual)
                        {
                            _lastRequestedPct = actual;
                            // Keep the QA/scroll snapshot in step with the scroll result instead of
                            // waiting for the next state poll (which can be hundreds of ms later).
                            var previous = _lastScrollInfo;
                            _lastScrollInfo = new BridgeScrollInfo
                            {
                                Pct = actual,
                                View = previous?.View ?? 0,
                                Scrollable = previous?.Scrollable ?? true,
                            };
                        }
                        // Feed the selection from the command result too, so QA / logs see the new
                        // selection immediately rather than after the next state poll.
                        if (res.SelectOk == false)
                        {
                            Log.Warn($"selection not applied for viewIndex={viewIndex} ('{name}'): {res.SelectError}");
                        }
                        else if (res.Selection is { } selected)
                        {
                            _selection = selected;
                        }
                        _lastScrollAt = DateTime.UtcNow;
                        Log.Info($"scroll landed at {res.Pct:0.00} for viewIndex={viewIndex} ('{name}') select={_autoSelect} selection='{string.Join(", ", _selection)}'");
                    }
                    else
                    {
                        Log.Warn($"scroll not applied: code={res.Code} error={res.Error}");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"scroll failed for viewIndex={viewIndex}", ex);
                    Hide("bridge-error");
                    break;
                }
                _qaDirty = true;
            }
        }
        finally
        {
            _scrollInFlight = false;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Visibility, status, QA
    // ---------------------------------------------------------------------------------------------

    private void ResetSortInfo()
    {
        _nameOrdered = true;
        _nameSort = string.Empty;
        _viewMode = -1;
        _details = false;
        _sortColumn = string.Empty;
        _sortStatus = string.Empty;
        _sortDir = string.Empty;
    }

    /// <summary>
    /// Hide and clear the index because the active view is not Details or not sorted by Name.
    /// The user changed the view or sort; nothing is forced back. The next state poll re-shows
    /// the bar automatically once Details + Name sorting is active again.
    /// </summary>
    private void HideForViewGate(string reason, BridgeState st)
    {
        _path = st.Path ?? _path;
        _tab = st.Tab;
        _tabName = st.TabNames.Count > st.Tab && st.Tab >= 0 ? st.TabNames[st.Tab] : (st.TabNames.FirstOrDefault() ?? string.Empty);
        _lastScrollInfo = st.Scroll;
        _selection = st.Selection ?? new List<string>();
        _rows = st.Rows;
        _model = null;
        _view = null;
        _viewDirty = true;
        _viewUnsupported = false;
        _unsupportedReason = "unsupported-view";
        _viewAttempts = 0;
        _comSignature = BuildComSignature(st);
        _activeLetter = null;
        _bar.SetActive(null);
        _bar.SetLetters(Array.Empty<char>(), animate: false);
        _nameOrdered = false;
        _nameSort = string.Empty;
        Hide(reason);
    }

    private void Hide(string reason)
    {
        bool changed = false;
        bool geometryOnly = reason is "no-gutter" or "too-short";
        bool hadToast = _toastVisible || !string.IsNullOrEmpty(_toastText);
        // A toast is only meaningful together with the bar; never leave it floating over a folder
        // the bar is not attached to. Clear the controller flags BEFORE hiding the windows: hiding
        // the bar releases mouse capture inside WPF, which can synchronously raise DragCompleted;
        // the handler must already see _barShown=false so it cannot cycle/re-show a toast.
        _toastVisible = false;
        _toastText = string.Empty;
        _toastLetter = null;
        _toast.HideToast();
        if (!geometryOnly)
        {
            // State-driven hides invalidate the calibrated window-relative layout. Only the
            // geometry-only hides keep it, so a live resize can bring the bar back immediately
            // when the window becomes wide/tall enough again.
            _calibration = null;
            _liveValid = false;
            _pendingCycle = false;
        }
        if (_barShown)
        {
            _barShown = false;
            _metrics = null;
            _overlay.HideBar();
            changed = true;
            Log.Info($"bar hidden ({reason})");
        }
        else if (_metrics != null)
        {
            _metrics = null;
        }
        if (reason != _hideReason)
        {
            _hideReason = reason;
            changed = true;
        }
        // Even when the bar was already hidden, the hide reason (minimized / list-not-ready /
        // not-foreground) is part of the QA snapshot, so make sure it gets written.
        if (changed || hadToast) _qaDirty = true;
        if (reason != _lastLoggedHide && !_barShown && reason != "not-foreground" && reason != "attaching" && reason != "detached")
        {
            _lastLoggedHide = reason;
            Log.Info($"hide reason: {reason}");
        }
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_statusSink == null) return;
        string status;
        if (_barShown && !string.IsNullOrEmpty(_path))
        {
            string name = Path.GetFileName(_path.TrimEnd('\\'));
            if (string.IsNullOrEmpty(name)) name = _path;
            status = $"ExplorerABC · 已连接 {name}";
        }
        else
        {
            status = "ExplorerABC · 等待文件资源管理器";
        }
        if (status != _lastStatus)
        {
            _lastStatus = status;
            try { _statusSink(status); } catch { }
        }
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2.0;
    }

    private static IndexBarTheme ReadTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0 ? IndexBarTheme.Dark : IndexBarTheme.Light;
        }
        catch { }
        return IndexBarTheme.Light;
    }

    private void MaybeWriteQa(DateTime now, bool force)
    {
        if (_stateFile == null) return;
        if (!force && !_qaDirty) return;
        if (!force && now - _lastQaWrite < TimeSpan.FromMilliseconds(120)) return;
        _lastQaWrite = now;
        _qaDirty = false;
        WriteQaState();
    }

    private void WriteQaState()
    {
        if (_stateFile == null) return;
        try
        {
            var rowCenters = new Dictionary<string, double[]>();
            if (_barShown && _bar.TryGetRowCenter('A', out _))
            {
                foreach (char letter in _bar.Letters)
                {
                    if (_bar.TryGetRowCenter(letter, out var p))
                    {
                        rowCenters[letter.ToString()] = new[]
                        {
                            Math.Round(_barWindowLeft + p.X * CurrentScale(), 1),
                            Math.Round(_barWindowTop + p.Y * CurrentScale(), 1),
                        };
                    }
                }
            }

            var snapshot = new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["time"] = DateTime.Now.ToString("HH:mm:ss.fff"),
                ["attachedHwnd"] = _attachedHwnd,
                ["forcedHwnd"] = _forcedHwnd,
                ["overlayHwnd"] = _overlay.Handle.ToInt64(),
                ["toastHwnd"] = _toast.Handle.ToInt64(),
                ["window"] = WindowSnapshot(),
                ["live"] = _liveValid,
                ["calibrated"] = _calibration != null,
                ["interacting"] = _tracker.IsInteracting,
                ["barShown"] = _barShown,
                ["hideReason"] = _hideReason,
                ["path"] = _path,
                ["tab"] = _tab,
                ["tabName"] = _tabName,
                ["letters"] = _model == null ? string.Empty : new string(_model.Letters.ToArray()),
                ["autoSelect"] = _autoSelect,
                ["targetPos"] = _targetPos,
                ["groups"] = _model == null
                    ? Array.Empty<Dictionary<string, object?>>()
                    : _model.Groups.Select(g =>
                    {
                        IndexTarget t = IndexModel.ResolveTarget(g);
                        return new Dictionary<string, object?>
                        {
                            ["letter"] = g.Letter.ToString(),
                            ["firstIndex"] = g.FirstViewIndex,
                            ["firstFile"] = g.FirstName,
                            // Row the first click lands on and selects: first file of the letter, or
                            // the first folder when the letter has no files.
                            ["targetIndex"] = t.ViewIndex,
                            ["targetName"] = t.Name,
                            ["targetIsFile"] = t.IsFile,
                            ["targetOrder"] = g.TargetRunOrder.ToArray(),
                            ["runs"] = g.Runs.Select(r => new Dictionary<string, object?>
                            {
                                ["index"] = r.FirstViewIndex,
                                ["file"] = r.FirstName,
                                ["fileCount"] = r.FileCount,
                                ["fileIndex"] = r.FirstFileViewIndex,
                                ["fileName"] = r.FirstFileName,
                            }).ToArray(),
                        };
                    }).ToArray(),
                ["barWindow"] = new Dictionary<string, object?>
                {
                    ["x"] = _barWindowLeft, ["y"] = _barWindowTop,
                    ["w"] = _barWindowWidth, ["h"] = _barWindowHeight,
                },
                ["list"] = new Dictionary<string, object?>
                {
                    ["x"] = _listX, ["y"] = _listY, ["w"] = _listW, ["h"] = _listH,
                    ["top"] = _metrics?.ListTop, ["bottom"] = _metrics?.ListBottom,
                },
                ["rowRight"] = _rowRight,
                ["gutterRight"] = _gutterRight,
                ["gap"] = _gap,
                ["scale"] = CurrentScale(),
                ["pitch"] = _metrics?.Pitch ?? 0,
                ["rowHeight"] = _metrics?.RowHeight ?? 0,
                ["activeLetter"] = _activeLetter?.ToString(),
                ["lastRequestedPct"] = _lastRequestedPct,
                ["rows"] = _rows.Select(r => new Dictionary<string, object?>
                {
                    ["n"] = r.N, ["x"] = r.X, ["y"] = r.Y, ["w"] = r.W, ["h"] = r.H,
                }).ToArray(),
                ["selection"] = _selection,
                ["scroll"] = _lastScrollInfo == null ? null : new Dictionary<string, object?>
                {
                    ["pct"] = _lastScrollInfo.Pct, ["view"] = _lastScrollInfo.View, ["scrollable"] = _lastScrollInfo.Scrollable,
                },
                ["rowCenters"] = rowCenters,
                ["theme"] = _theme.ToString(),
                ["nameOrdered"] = _nameOrdered,
                ["nameSort"] = _nameSort,
                ["viewMode"] = _viewMode,
                ["details"] = _details,
                ["indexable"] = _model != null && _details && _nameOrdered,
                ["sortColumn"] = _sortColumn,
                ["sortStatus"] = _sortStatus,
                ["sortDir"] = _sortDir,
                ["toast"] = new Dictionary<string, object?>
                {
                    ["visible"] = _toastVisible,
                    ["text"] = _toastText,
                    ["x"] = _toastX, ["y"] = _toastY, ["w"] = _toastW, ["h"] = _toastH,
                },
            };
            string json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = false });
            string tmp = _stateFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _stateFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("QA state write failed", ex);
        }
    }

    private double CurrentScale() =>
        _attachedHwnd == 0 ? 1.0 : NativeMethods.GetDpiScale(new IntPtr(_attachedHwnd));

    private Dictionary<string, object?>? WindowSnapshot()
    {
        if (_attachedHwnd == 0 || !NativeMethods.TryGetWindowRect(new IntPtr(_attachedHwnd), out NativeMethods.RECT r))
        {
            return null;
        }
        return new Dictionary<string, object?>
        {
            ["x"] = r.Left, ["y"] = r.Top, ["w"] = r.Width, ["h"] = r.Height,
        };
    }
}
