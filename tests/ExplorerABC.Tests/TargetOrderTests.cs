using ExplorerABC;

namespace ExplorerABC.Tests;

/// <summary>
/// 1.3.0: letter targets prefer the first <b>file</b> of a letter; folder-only runs stay reachable
/// by cycling. These tests pin the target-order rules and the folder/file classification used by
/// the controller (all items indexed, folders recognised separately from files).
/// </summary>
public class TargetOrderTests
{
    private static IndexModel BuildMixed(string[] view, params string[] folders)
    {
        var folderSet = new HashSet<string>(folders, StringComparer.Ordinal);
        return IndexModel.Build(view, excludeFolders: null, isFolder: folderSet.Contains);
    }

    [Fact]
    public void FolderAndFileSameInitial_TargetsFileFirst_ThenFolder()
    {
        // Real Explorer view order: folders block first, files block second.
        string[] view = { "AlphaFolder", "BetaFolder", "apple-01.txt", "apple-02.txt", "banana-01.txt" };
        IndexModel model = BuildMixed(view, "AlphaFolder", "BetaFolder");

        IndexGroup a = model.Find('A')!;
        Assert.Equal(2, a.TargetCount);
        Assert.Equal(new[] { 1, 0 }, a.TargetRunOrder); // file block first, folder block second
        Assert.Equal("apple-01.txt", IndexModel.ResolveTarget(a, 0).Name);
        Assert.Equal(2, IndexModel.ResolveTarget(a, 0).ViewIndex);
        Assert.True(IndexModel.ResolveTarget(a, 0).IsFile);
        Assert.Equal("AlphaFolder", IndexModel.ResolveTarget(a, 1).Name);
        Assert.Equal(0, IndexModel.ResolveTarget(a, 1).ViewIndex);
        Assert.False(IndexModel.ResolveTarget(a, 1).IsFile);
        // position wraps
        Assert.Equal("apple-01.txt", IndexModel.ResolveTarget(a, 2).Name);

        IndexGroup b = model.Find('B')!;
        Assert.Equal("banana-01.txt", IndexModel.ResolveTarget(b, 0).Name);
        Assert.Equal("BetaFolder", IndexModel.ResolveTarget(b, 1).Name);
    }

    [Fact]
    public void FolderOnlyLetter_SelectsFirstFolder_AndHasSingleTarget()
    {
        string[] view = { "CharlieFolder", "DeltaFolder", "echo-01.txt" };
        IndexModel model = BuildMixed(view, "CharlieFolder", "DeltaFolder");

        IndexGroup c = model.Find('C')!;
        Assert.Equal(1, c.TargetCount);
        IndexTarget t = IndexModel.ResolveTarget(c, 0);
        Assert.Equal("CharlieFolder", t.Name);
        Assert.Equal(0, t.ViewIndex);
        Assert.False(t.IsFile);
        Assert.Equal(t, IndexModel.ResolveTarget(c, 5)); // single target wraps to itself
    }

    [Fact]
    public void FirstFileRunChosen_ThenRemainingRunsInViewOrder_WrapToFolder()
    {
        // Runs for B: [BetaFolder], [banana-01, banana-02], [报告, 北京] — cat.txt separates the
        // Latin B block from the Han B block. First file run is run 1; order = 1,2,0.
        string[] view = { "AlphaFolder", "BetaFolder", "apple-01.txt", "banana-01.txt", "banana-02.txt", "cat.txt", "报告.txt", "北京.txt" };
        IndexModel model = BuildMixed(view, "AlphaFolder", "BetaFolder");

        IndexGroup b = model.Find('B')!;
        Assert.Equal(3, b.Runs.Count);
        Assert.Equal(0, b.Runs[0].FileCount);
        Assert.Equal(2, b.Runs[1].FileCount);
        Assert.Equal(2, b.Runs[2].FileCount);
        Assert.Equal(new[] { 1, 2, 0 }, b.TargetRunOrder);
        Assert.Equal(3, b.TargetCount);
        Assert.Equal("banana-01.txt", IndexModel.ResolveTarget(b, 0).Name);
        Assert.Equal(1, IndexModel.ResolveTarget(b, 0).RunIndex);
        Assert.Equal("报告.txt", IndexModel.ResolveTarget(b, 1).Name);
        Assert.Equal("BetaFolder", IndexModel.ResolveTarget(b, 2).Name);
        Assert.Equal("banana-01.txt", IndexModel.ResolveTarget(b, 3).Name);
    }

    [Fact]
    public void MultipleFileRuns_NoFolders_StartAtFirstRun()
    {
        // cat.txt splits the two Latin-starting B blocks from the Han-starting B block.
        string[] view = { "banana-01.txt", "banana-02.txt", "cat.txt", "报告.txt", "北京.txt", "zulu.txt" };
        IndexModel model = BuildMixed(view, Array.Empty<string>());

        IndexGroup b = model.Find('B')!;
        Assert.Equal(new[] { 0, 1 }, b.TargetRunOrder);
        Assert.Equal("banana-01.txt", IndexModel.ResolveTarget(b, 0).Name);
        Assert.Equal("报告.txt", IndexModel.ResolveTarget(b, 1).Name);
        Assert.Equal(3, IndexModel.ResolveTarget(b, 1).ViewIndex);
        Assert.Equal("banana-01.txt", IndexModel.ResolveTarget(b, 2).Name);
    }

    [Fact]
    public void FolderAdjacentToSameLetterFiles_MixedRun_ResolvesFirstFile()
    {
        // The only folder is AlphaFolder, so it sits immediately before the A files: one A run
        // that contains both a folder and files. The target is the first *file* (apple-01),
        // while FirstViewIndex/FirstName keep the first row (AlphaFolder) for compatibility.
        string[] view = { "AlphaFolder", "apple-01.txt", "apple-02.txt" };
        IndexModel model = BuildMixed(view, "AlphaFolder");

        IndexGroup a = model.Find('A')!;
        Assert.Single(a.Runs);
        Assert.Equal(2, a.Runs[0].FileCount);
        Assert.Equal(1, a.Runs[0].FirstFileViewIndex);
        Assert.Equal("apple-01.txt", a.Runs[0].FirstFileName);
        Assert.Equal(1, a.TargetCount);
        Assert.Equal("AlphaFolder", a.FirstName);
        Assert.Equal(0, a.FirstViewIndex);

        IndexTarget first = IndexModel.ResolveTarget(a, 0);
        Assert.Equal("apple-01.txt", first.Name);
        Assert.Equal(1, first.ViewIndex);
        Assert.Equal(0, first.RunIndex);
        Assert.True(first.IsFile);
        Assert.Equal("apple-01.txt", IndexModel.ResolveTarget(a, 5).Name);
    }

    [Fact]
    public void HashGroup_PrefersFirstHashFile_AndKeepsHashFolderReachable()
    {
        // A.txt separates #Folder (run 0) from the #hashtag/123 file block (run 1).
        string[] view = { "#Folder", "A.txt", "#hashtag.txt", "123.txt", "Zulu.txt" };
        IndexModel model = BuildMixed(view, "#Folder");

        IndexGroup hash = model.Find('#')!;
        Assert.Equal(2, hash.Runs.Count);
        Assert.Equal(0, hash.Runs[0].FileCount);
        Assert.Equal(2, hash.Runs[1].FileCount);
        Assert.Equal(new[] { 1, 0 }, hash.TargetRunOrder);
        Assert.Equal("#hashtag.txt", IndexModel.ResolveTarget(hash, 0).Name);
        Assert.Equal(2, IndexModel.ResolveTarget(hash, 0).ViewIndex);
        Assert.True(IndexModel.ResolveTarget(hash, 0).IsFile);
        Assert.Equal("#Folder", IndexModel.ResolveTarget(hash, 1).Name);
        Assert.Equal(0, IndexModel.ResolveTarget(hash, 1).ViewIndex);
        Assert.False(IndexModel.ResolveTarget(hash, 1).IsFile);
    }

    [Fact]
    public void LegacyExclusionFilter_StillWorks_AndTargetsFirstRemainingRun()
    {
        // Existing 1.0/1.1 call style: second argument excludes folders.
        string[] view = { "AlphaFolder", "BetaFolder", "apple-01.txt", "banana-01.txt" };
        var folders = new HashSet<string>(StringComparer.Ordinal) { "AlphaFolder", "BetaFolder" };
        IndexModel model = IndexModel.Build(view, folders.Contains);

        Assert.Equal("AB", new string(model.Letters.ToArray()));
        IndexGroup a = model.Find('A')!;
        Assert.Single(a.Runs);
        // No isFolder predicate => every indexed (remaining) row is treated as a file.
        Assert.Equal(1, a.Runs[0].FileCount);
        Assert.Equal(new[] { 0 }, a.TargetRunOrder);
        Assert.Equal("apple-01.txt", IndexModel.ResolveTarget(a, 0).Name);
        Assert.Equal(2, IndexModel.ResolveTarget(a, 0).ViewIndex);
    }

    [Fact]
    public void AllItemsIndexed_FileAndFolderCountsAndFirstTargetSeparate()
    {
        string[] view = { "Projects", "照片集", "#hashtag.txt", "apple-01.txt", "zulu.txt" };
        IndexModel model = BuildMixed(view, "Projects", "照片集");

        Assert.Equal(5, model.ViewCount);
        Assert.Equal(5, model.FileCount); // indexed rows (folders + files); 1.3.0 app indexes all rows
        Assert.Equal("#APZ", new string(model.Letters.ToArray()));

        IndexGroup p = model.Find('P')!;
        Assert.Equal("Projects", p.FirstName);       // first row in view order (compat)
        Assert.Equal(0, p.FirstViewIndex);
        Assert.Equal("Projects", IndexModel.ResolveTarget(p, 0).Name); // folder-only → fallback
        Assert.False(IndexModel.ResolveTarget(p, 0).IsFile);

        IndexGroup z = model.Find('Z')!;
        Assert.Equal(1, z.FirstViewIndex); // 照片集 (first row in view order, kept for compat)
        Assert.Equal(2, z.TargetCount);
        Assert.Equal("zulu.txt", IndexModel.ResolveTarget(z, 0).Name);   // first Z file wins
        Assert.True(IndexModel.ResolveTarget(z, 0).IsFile);
        Assert.Equal("照片集", IndexModel.ResolveTarget(z, 1).Name);     // folder block reachable by cycle
        Assert.False(IndexModel.ResolveTarget(z, 1).IsFile);
    }

    [Fact]
    public void ResolveTarget_NegativeAndLargePositions_Wrap()
    {
        // BetaFolder separates AlphaFolder (A run 0) from apple-01 (A run 1): order = [1, 0].
        string[] view = { "AlphaFolder", "BetaFolder", "apple-01.txt" };
        IndexModel model = BuildMixed(view, "AlphaFolder", "BetaFolder");
        IndexGroup a = model.Find('A')!;

        Assert.Equal(new[] { 1, 0 }, a.TargetRunOrder);
        Assert.Equal("apple-01.txt", IndexModel.ResolveTarget(a, 0).Name);
        Assert.Equal("AlphaFolder", IndexModel.ResolveTarget(a, 1).Name);
        Assert.Equal("AlphaFolder", IndexModel.ResolveTarget(a, -1).Name);   // -1 → position 1
        Assert.Equal("apple-01.txt", IndexModel.ResolveTarget(a, -2).Name);  // -2 → position 0
        Assert.Equal("apple-01.txt", IndexModel.ResolveTarget(a, 100).Name);
    }
}
