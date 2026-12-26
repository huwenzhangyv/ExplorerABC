using ExplorerABC;
using Xunit;

namespace ExplorerABC.Tests;

/// <summary>
/// Unit tests for <see cref="NameOrder"/>: recognition of the two supported Name orderings.
/// Ascending = folders first, then files, each sorted naturally (StrCmpLogicalW, case-insensitive).
/// Descending = the whole ascending list reversed, i.e. files first (reversed), then folders
/// (reversed) — Windows does not keep folders on top when the Name sort is flipped. Anything else
/// (Type, Date, Size, transitional order) is <see cref="NameSort.None"/>. The controller only
/// reads this; it never re-sorts the view.
/// </summary>
public class NameOrderTests
{
    // Fictional showcase names, in natural ascending order:
    //   folders: AlphaFolder, BetaFolder, CharlieFolder
    //   files:   #hashtag.txt, 123-note.txt, apple-01.txt, apple-02.txt, banana-01.txt, zulu.txt
    private static readonly string[] AscendingView =
    {
        "AlphaFolder", "BetaFolder", "CharlieFolder",
        "#hashtag.txt", "123-note.txt", "apple-01.txt", "apple-02.txt", "banana-01.txt", "zulu.txt",
    };

    // The whole ascending list reversed: files first (reversed), then folders (reversed).
    private static readonly string[] DescendingView =
    {
        "zulu.txt", "banana-01.txt", "apple-02.txt", "apple-01.txt", "123-note.txt", "#hashtag.txt",
        "CharlieFolder", "BetaFolder", "AlphaFolder",
    };

    // A view sorted by another column: folders first, but the files are neither Name-ascending nor
    // the reverse of it (e.g. grouped by type or date).
    private static readonly string[] OtherColumnView =
    {
        "AlphaFolder", "BetaFolder", "CharlieFolder",
        "zulu.txt", "apple-02.txt", "banana-01.txt", "#hashtag.txt", "123-note.txt", "apple-01.txt",
    };

    private static Dictionary<string, bool> Folders(params string[] names)
    {
        var map = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (string name in names) map[name] = true;
        return map;
    }

    private static Dictionary<string, bool> DemoFolders() => Folders("AlphaFolder", "BetaFolder", "CharlieFolder");

    [Fact]
    public void EmptyOrSingleItem_IsNameAscending()
    {
        Assert.True(NameOrder.IsNameAscending(Array.Empty<string>(), null));
        Assert.True(NameOrder.IsNameAscending(new[] { "only.txt" }, null));
        Assert.True(NameOrder.IsNameAscending(new[] { "only.txt" }, Folders("only.txt")));
    }

    [Fact]
    public void FoldersThenFiles_SortedNaturally_IsNameAscending()
    {
        // Folders first, then files; '#' sorts before digits and letters in Explorer's natural order.
        Assert.True(NameOrder.IsNameAscending(AscendingView, DemoFolders()));
    }

    [Fact]
    public void OtherColumnSortedView_IsNotNameAscending()
    {
        Assert.False(NameOrder.IsNameAscending(OtherColumnView, DemoFolders()));
    }

    [Fact]
    public void NameSortedView_IsNameAscending()
    {
        Assert.True(NameOrder.IsNameAscending(AscendingView, DemoFolders()));
    }

    [Fact]
    public void FoldersAfterFiles_IsNotNameAscending()
    {
        var view = new[] { "#hashtag.txt", "AlphaFolder", "BetaFolder" };
        Assert.False(NameOrder.IsNameAscending(view, Folders("AlphaFolder", "BetaFolder")));
    }

    [Fact]
    public void FolderBetweenFiles_IsNotNameAscending()
    {
        var view = new[] { "apple-01.txt", "AlphaFolder", "banana-01.txt" };
        Assert.False(NameOrder.IsNameAscending(view, Folders("AlphaFolder")));
    }

    [Fact]
    public void NaturalNumericOrder_IsAccepted_LexicographicIsNot()
    {
        Assert.True(NameOrder.IsNameAscending(new[] { "file2.txt", "file10.txt" }, null));
        Assert.False(NameOrder.IsNameAscending(new[] { "file10.txt", "file2.txt" }, null));
    }

    [Fact]
    public void CaseInsensitiveOrder_IsAccepted_ReverseCaseIsNot()
    {
        Assert.True(NameOrder.IsNameAscending(new[] { "alpha.txt", "Beta.txt" }, null));
        Assert.False(NameOrder.IsNameAscending(new[] { "Beta.txt", "alpha.txt" }, null));
    }

    [Fact]
    public void MissingFolderFlags_AreTreatedAsFiles()
    {
        // With the folder flag, Projects must come first; without it both are treated as files and
        // natural order puts alpha.txt before Projects.
        var view = new[] { "alpha.txt", "Projects" };
        Assert.False(NameOrder.IsNameAscending(view, Folders("Projects")));
        Assert.True(NameOrder.IsNameAscending(view, null));
    }

    [Fact]
    public void UnknownItems_AreTreatedAsFiles_NotAsFolders()
    {
        // Only "Projects" is flagged as a folder; alpha.txt and zeta.txt are missing from the map
        // and must be treated as files (after the folders), not as unknown/folder items.
        var view = new[] { "Projects", "alpha.txt", "zeta.txt" };
        Assert.True(NameOrder.IsNameAscending(view, Folders("Projects")));
    }

    [Fact]
    public void EmptyOrSingleItem_IsNameSortAscending()
    {
        Assert.Equal(NameSort.Ascending, NameOrder.GetNameSort(Array.Empty<string>(), null));
        Assert.Equal(NameSort.Ascending, NameOrder.GetNameSort(new[] { "only.txt" }, Folders("only.txt")));
    }

    [Fact]
    public void NameDescending_IsTheWholeAscendingListReversed()
    {
        // Ascending would be: folders Alpha, Beta; then files alpha.txt, beta.txt, gamma.txt.
        // Windows reverses the entire list: files first (gamma, beta, alpha), then folders (Beta, Alpha).
        var view = new[] { "gamma.txt", "beta.txt", "alpha.txt", "Beta", "Alpha" };
        var folders = Folders("Alpha", "Beta");
        Assert.Equal(NameSort.Descending, NameOrder.GetNameSort(view, folders));
        Assert.False(NameOrder.IsNameAscending(view, folders));
    }

    [Fact]
    public void NameDescending_VerifiedOrder()
    {
        // The whole list reversed: files first in descending natural order, then folders in
        // descending order. This is the shape Explorer produces when Name is clicked a second time.
        Assert.Equal(NameSort.Descending, NameOrder.GetNameSort(DescendingView, DemoFolders()));
    }

    [Fact]
    public void FoldersFirstWithEachGroupReversed_IsNotNameDescending()
    {
        // A tempting wrong model: keep folders on top but reverse each group. Windows does NOT do
        // this — it reverses the whole list — so this must be reported as neither ordering.
        var view = new[] { "Beta", "Alpha", "gamma.txt", "beta.txt", "alpha.txt" };
        var folders = Folders("Alpha", "Beta");
        Assert.Equal(NameSort.None, NameOrder.GetNameSort(view, folders));
    }

    [Fact]
    public void OtherColumnSortedView_IsNameSortNone()
    {
        Assert.Equal(NameSort.None, NameOrder.GetNameSort(OtherColumnView, DemoFolders()));
    }

    [Fact]
    public void NameSortedView_IsNameSortAscending()
    {
        Assert.Equal(NameSort.Ascending, NameOrder.GetNameSort(AscendingView, DemoFolders()));
    }

    [Fact]
    public void FoldersAfterFiles_IsNeitherAscendingNorDescending()
    {
        // files then folders would be descending only if each group were reversed too; here the
        // groups are in ascending order inside, so it matches neither shape.
        var view = new[] { "alpha.txt", "beta.txt", "Alpha", "Beta" };
        Assert.Equal(NameSort.None, NameOrder.GetNameSort(view, Folders("Alpha", "Beta")));
    }
}
