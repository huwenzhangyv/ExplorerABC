namespace ExplorerABC;

/// <summary>Why the index bar may or may not be shown for the current Explorer state.</summary>
public enum ViewGateDecision
{
    /// <summary>Details view and (as far as known) sorted by the Name column.</summary>
    Indexable,
    /// <summary>Not the Details view (icons, tiles, list, content, Home...): no index bar.</summary>
    NotDetails,
    /// <summary>Details view, but sorted by another column (Type, Date, Size...): no index bar.</summary>
    NotNameSorted,
    /// <summary>Headers say Name, but the actual row order matches neither Name ascending nor descending.</summary>
    SortMismatch,
}

/// <summary>
/// Pure decision logic for the 1.4.0 visibility contract: the index bar exists only while the
/// active Explorer view is <b>Details</b> and sorted by <b>Name</b> (ascending or descending).
/// Everything else hides it. It is read-only: no auto-sort, no header clicks, no view changes —
/// the user stays in full control of both view mode and sort column.
/// <para>
/// Two stages: <see cref="PreView"/> decides from the COM/UIA state alone (view mode, column
/// headers and sort indicator), before any row list is fetched. <see cref="PostView"/> then
/// cross-checks the real row order against <see cref="NameOrder.GetNameSort"/> once the view names
/// are available, so a stale/unknown header can never produce a misleading index, and a Name
/// descending list is accepted as well as ascending.
/// </para>
/// </summary>
public static class ViewGate
{
    /// <summary>AutomationId of the Name column in Explorer's Details header (locale independent).</summary>
    public const string NameSortColumn = "System.ItemNameDisplay";

    public const string NotDetailsReason = "not-details";
    public const string NotNameSortedReason = "not-name-sorted";
    public const string SortMismatchReason = "sort-mismatch";

    /// <summary>
    /// Details means view mode 4 with at least two column headers. If COM's CurrentViewMode is
    /// unavailable (-1) the presence of the column headers is accepted as proof of Details.
    /// </summary>
    public static bool IsDetails(int viewMode, int columnCount) =>
        ((viewMode == 4) || viewMode < 0) && columnCount >= 2;

    /// <summary>Stage 1: decide from the state snapshot, before fetching the view rows.</summary>
    /// <param name="viewMode">Explorer CurrentViewMode (4 = Details; -1 = unknown).</param>
    /// <param name="columnCount">Number of <c>UIColumnHeader</c> children under the active list.</param>
    /// <param name="sortColumn">AutomationId of the sorted header, or empty when no header reports one.</param>
    public static ViewGateDecision PreView(int viewMode, int columnCount, string? sortColumn)
    {
        if (!IsDetails(viewMode, columnCount)) return ViewGateDecision.NotDetails;
        if (!string.IsNullOrEmpty(sortColumn) &&
            !string.Equals(sortColumn, NameSortColumn, StringComparison.Ordinal))
        {
            return ViewGateDecision.NotNameSorted;
        }
        // Empty sortColumn = the header did not expose a sort indicator; PostView decides from
        // the real row order (Name ascending/descending accepted, anything else hides).
        return ViewGateDecision.Indexable;
    }

    /// <summary>
    /// Stage 2: cross-check the actual row order. Only called when stage 1 returned Indexable.
    /// A Name-ascending or Name-descending row order is always accepted (the direction actually
    /// observed is what the user sees); no name order at all hides the bar.
    /// </summary>
    /// <param name="sortColumn">AutomationId of the sorted header; empty when the header was silent.</param>
    /// <param name="actual">Result of <see cref="NameOrder.GetNameSort"/> on the real view order.</param>
    public static ViewGateDecision PostView(string? sortColumn, NameSort actual)
    {
        // An explicit non-Name column can never be indexable, whatever the rows happen to look
        // like (stage 1 already rejects it; keeping this here makes the rule self-contained).
        if (!string.IsNullOrEmpty(sortColumn) &&
            !string.Equals(sortColumn, NameSortColumn, StringComparison.Ordinal))
        {
            return ViewGateDecision.NotNameSorted;
        }
        if (actual != NameSort.None) return ViewGateDecision.Indexable;
        // Headers explicitly claimed Name but rows are in another order (transitional/stale
        // state) → wait for the next poll. Headers were silent and rows are not Name-sorted
        // (Type/Date/Size with a missing indicator) → not a Name sort at all.
        return string.IsNullOrEmpty(sortColumn)
            ? ViewGateDecision.NotNameSorted
            : ViewGateDecision.SortMismatch;
    }

    /// <summary>Hide reason for a non-indexable decision; null for Indexable.</summary>
    public static string? Reason(ViewGateDecision decision) => decision switch
    {
        ViewGateDecision.NotDetails => NotDetailsReason,
        ViewGateDecision.NotNameSorted => NotNameSortedReason,
        ViewGateDecision.SortMismatch => SortMismatchReason,
        _ => null,
    };

    /// <summary>
    /// Direction to report in QA ("asc" / "desc"). The observed row order is authoritative when
    /// there are at least two rows (it is what the target mapping walks); for a single row the
    /// header's reported direction is kept. This only labels the sort — target resolution always
    /// follows the actual view order.
    /// </summary>
    public static string DirectionFor(string? reportedDir, NameSort actual, int viewCount)
    {
        if (viewCount < 2 && (reportedDir == "asc" || reportedDir == "desc")) return reportedDir!;
        return actual == NameSort.Descending ? "desc" : "asc";
    }
}
