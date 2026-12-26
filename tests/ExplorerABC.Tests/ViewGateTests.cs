using ExplorerABC;
using Xunit;

namespace ExplorerABC.Tests;

/// <summary>
/// Unit tests for the 1.4.0 visibility contract: the index bar may exist only while the active
/// Explorer view is Details and sorted by Name (ascending or descending). Everything else hides
/// it, and the tool never forces a sort or view mode. These tests pin the two-stage decision:
/// stage 1 from view mode + column headers + sort indicator, stage 2 from the real row order.
/// </summary>
public class ViewGateTests
{
    private const string Name = ViewGate.NameSortColumn;   // System.ItemNameDisplay
    private const string Type = "System.ItemTypeText";
    private const string Date = "System.DateModified";
    private const string Size = "System.Size";

    // ---- IsDetails -------------------------------------------------------------------------

    [Theory]
    [InlineData(4, 4, true)]   // Details, four columns
    [InlineData(4, 2, true)]   // Details with fewer columns (window narrow / columns hidden)
    [InlineData(4, 1, false)]  // no proper header row -> not treatable as Details
    [InlineData(4, 0, false)]
    [InlineData(-1, 4, true)]  // CurrentViewMode unavailable: headers are the evidence
    [InlineData(-1, 0, false)]
    [InlineData(6, 4, false)]  // Tiles
    [InlineData(8, 4, false)]  // Content
    [InlineData(1, 4, false)]  // Extra large / large / medium icons
    [InlineData(2, 4, false)]  // Small icons
    [InlineData(3, 4, false)]  // List
    public void IsDetails_RequiresDetailsModeAndHeaderRow(int viewMode, int columns, bool expected)
    {
        Assert.Equal(expected, ViewGate.IsDetails(viewMode, columns));
    }

    // ---- PreView: view mode + headers ------------------------------------------------------

    [Fact]
    public void PreView_DetailsPlusName_IsIndexable_RegardlessOfDirection()
    {
        // The sort indicator distinguishes asc/desc; both Name directions are supported.
        Assert.Equal(ViewGateDecision.Indexable, ViewGate.PreView(4, 4, Name));
    }

    [Fact]
    public void PreView_DetailsWithSilentHeader_IsIndexable_ForStage2ToDecide()
    {
        // Some Explorer builds / accessibility states may not expose ItemStatus. Rather than
        // hiding a legitimate Name sort, stage 2 inspects the real row order.
        Assert.Equal(ViewGateDecision.Indexable, ViewGate.PreView(4, 4, ""));
        Assert.Equal(ViewGateDecision.Indexable, ViewGate.PreView(4, 4, null));
    }

    [Theory]
    [InlineData(Type)]
    [InlineData(Date)]
    [InlineData(Size)]
    public void PreView_DetailsSortedByOtherColumn_HidesAsNotNameSorted(string column)
    {
        Assert.Equal(ViewGateDecision.NotNameSorted, ViewGate.PreView(4, 4, column));
        Assert.Equal(ViewGate.NotNameSortedReason, ViewGate.Reason(ViewGateDecision.NotNameSorted));
    }

    [Theory]
    [InlineData(6, 0)]
    [InlineData(8, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 0)]
    [InlineData(4, 0)]
    public void PreView_NonDetailsView_HidesEvenIfSortIndicatorWouldSayName(int viewMode, int columns)
    {
        // Tiles/List/Content/icons have no column headers; even a stale "Name" indicator must not
        // make the bar appear outside Details.
        Assert.Equal(ViewGateDecision.NotDetails, ViewGate.PreView(viewMode, columns, Name));
        Assert.Equal(ViewGateDecision.NotDetails, ViewGate.PreView(viewMode, columns, ""));
        Assert.Equal(ViewGate.NotDetailsReason, ViewGate.Reason(ViewGateDecision.NotDetails));
    }

    // ---- PostView: actual row order --------------------------------------------------------

    [Theory]
    [InlineData(NameSort.Ascending)]
    [InlineData(NameSort.Descending)]
    public void PostView_NameOrdering_IsAccepted_WithOrWithoutIndicator(NameSort actual)
    {
        Assert.Equal(ViewGateDecision.Indexable, ViewGate.PostView(Name, actual));
        Assert.Equal(ViewGateDecision.Indexable, ViewGate.PostView("", actual));
        Assert.Equal(ViewGateDecision.Indexable, ViewGate.PostView(null, actual));
    }

    [Fact]
    public void PostView_TypeSortedRowsWithNameIndicator_IsSortMismatch()
    {
        // Headers claim Name but rows are still in Type order (e.g. the click just landed or a
        // filter is re-sorting): wait for the next poll instead of trusting a stale indicator.
        Assert.Equal(ViewGateDecision.SortMismatch, ViewGate.PostView(Name, NameSort.None));
        Assert.Equal(ViewGate.SortMismatchReason, ViewGate.Reason(ViewGateDecision.SortMismatch));
    }

    [Fact]
    public void PostView_NonNameRowsWithSilentHeader_IsNotNameSorted()
    {
        // No indicator and rows match neither Name ordering -> sorted by another column.
        Assert.Equal(ViewGateDecision.NotNameSorted, ViewGate.PostView("", NameSort.None));
        Assert.Equal(ViewGateDecision.NotNameSorted, ViewGate.PostView(null, NameSort.None));
    }

    [Fact]
    public void PostView_OtherColumnIndicatorWithNameRows_IsNotIndexable()
    {
        // Stage 1 already rejects this, but PostView must not accept it either if called directly.
        Assert.Equal(ViewGateDecision.NotNameSorted, ViewGate.PostView(Type, NameSort.None));
    }

    // ---- Combined two-stage flows ----------------------------------------------------------

    [Fact]
    public void Flow_DetailsTypeSort_IsRejectedBeforeRowsAreRead()
    {
        var pre = ViewGate.PreView(4, 4, Type);
        Assert.Equal(ViewGateDecision.NotNameSorted, pre);
        Assert.Equal(ViewGate.NotNameSortedReason, ViewGate.Reason(pre));
    }

    [Fact]
    public void Flow_TilesWithNameIndicator_HiddenByViewModeEvenBeforeRows()
    {
        var pre = ViewGate.PreView(6, 0, Name);
        Assert.Equal(ViewGateDecision.NotDetails, pre);
        Assert.Equal(ViewGate.NotDetailsReason, ViewGate.Reason(pre));
    }

    [Fact]
    public void Flow_DetailsNameDescending_AcceptedEndToEnd()
    {
        var pre = ViewGate.PreView(4, 4, Name);
        Assert.Equal(ViewGateDecision.Indexable, pre);
        var folders = new Dictionary<string, bool> { ["Alpha"] = true, ["Beta"] = true };
        var view = new[] { "gamma.txt", "beta.txt", "alpha.txt", "Beta", "Alpha" };
        var sort = NameOrder.GetNameSort(view, folders);
        Assert.Equal(NameSort.Descending, sort);
        var post = ViewGate.PostView(Name, sort);
        Assert.Equal(ViewGateDecision.Indexable, post);
        Assert.Equal("desc", ViewGate.DirectionFor("desc", sort, view.Length));
    }

    [Fact]
    public void Flow_DetailsTypeSortedRows_RejectedByStage2()
    {
        var pre = ViewGate.PreView(4, 4, ""); // silent header: let stage 2 decide
        Assert.Equal(ViewGateDecision.Indexable, pre);
        var folders = new Dictionary<string, bool> { ["Alpha"] = true };
        var view = new[] { "Alpha", "zeta.txt", "alpha.txt" }; // neither Name ordering
        var sort = NameOrder.GetNameSort(view, folders);
        Assert.Equal(NameSort.None, sort);
        var post = ViewGate.PostView("", sort);
        Assert.Equal(ViewGateDecision.NotNameSorted, post);
        Assert.Equal(ViewGate.NotNameSortedReason, ViewGate.Reason(post));
    }

    // ---- DirectionFor ----------------------------------------------------------------------

    [Theory]
    [InlineData("desc", NameSort.Descending, 5, "desc")]
    [InlineData("asc", NameSort.Ascending, 5, "asc")]
    [InlineData("asc", NameSort.Descending, 5, "desc")]  // observed order wins with >= 2 rows
    [InlineData("desc", NameSort.Ascending, 5, "asc")]
    [InlineData("desc", NameSort.Ascending, 1, "desc")]  // single row: keep the header's direction
    [InlineData("asc", NameSort.Descending, 1, "asc")]
    [InlineData("", NameSort.Descending, 1, "desc")]     // silent header, single row: actual
    [InlineData("", NameSort.Ascending, 1, "asc")]
    [InlineData(null, NameSort.Ascending, 0, "asc")]
    [InlineData(null, NameSort.Descending, 2, "desc")]
    public void DirectionFor_PrefersObservedOrderWhenThereAreAtLeastTwoRows(
        string? reported, NameSort actual, int count, string expected)
    {
        Assert.Equal(expected, ViewGate.DirectionFor(reported, actual, count));
    }

    [Fact]
    public void Reason_Indexable_IsNull()
    {
        Assert.Null(ViewGate.Reason(ViewGateDecision.Indexable));
    }
}
