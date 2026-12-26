
namespace ExplorerABC.Tests;

/// <summary>
/// Unit tests for <see cref="IndexModel"/>.
/// <para>
/// Contract under test (the canonical bar order):
/// <list type="bullet">
/// <item>Bar letters are emitted in canonical order <c>#</c> then A–Z, present letters only.</item>
/// <item>Each group targets its <b>first run in Explorer view order</b>
///   (<c>FirstViewIndex</c>/<c>FirstName</c> equal <c>Runs[0]</c>); <c>Runs</c> are in view order.</item>
/// <item><c>#</c> is always the first bar entry, even when its first run sorts after Z
///   (Cyrillic / emoji names); later <c>#</c> runs stay reachable through the group's <c>Runs</c>.</item>
/// <item>A letter that only occurs in the Han block still sits at its alphabetical slot, even though
///   its target view index is after the Latin files.</item>
/// <item>Folders are excluded from the index but keep their view positions; a folder between two
///   files with the same initial does not split their run.</item>
/// </list>
/// </para>
/// </summary>
public class IndexModelTests
{
    private static readonly string[] FixtureFolders = { "Projects", "照片集" };

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    private static IndexModel Build(string[] view, params string[] folders)
    {
        if (folders.Length == 0) return IndexModel.Build(view);
        var folderSet = new HashSet<string>(folders, StringComparer.Ordinal);
        return IndexModel.Build(view, folderSet.Contains);
    }

    private static string LettersOf(IndexModel model) => new(model.Letters.ToArray());

    private static void AssertTarget(IndexModel model, char letter, int expectedIndex, string expectedName, string[] view)
    {
        IndexGroup? group = model.Find(letter);
        Assert.True(group != null, $"expected a group for '{letter}'");
        Assert.Equal(letter, group!.Letter);
        Assert.Equal(expectedIndex, group.FirstViewIndex);
        Assert.Equal(expectedName, group.FirstName);
        Assert.Equal(view[expectedIndex], group.FirstName);
        Assert.NotEmpty(group.Runs);
        IndexRun first = group.Runs[0];
        Assert.Equal(letter, first.Initial);
        Assert.Equal(expectedIndex, first.FirstViewIndex);
        Assert.Equal(expectedName, first.FirstName);
    }

    private static void AssertRuns(IndexGroup group, params (int Index, string Name)[] expected)
    {
        Assert.Equal(expected.Length, group.Runs.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(group.Letter, group.Runs[i].Initial);
            Assert.Equal(expected[i].Index, group.Runs[i].FirstViewIndex);
            Assert.Equal(expected[i].Name, group.Runs[i].FirstName);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Empty / all-folder views
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void EmptyView_ProducesEmptyModel()
    {
        IndexModel model = IndexModel.Build(Array.Empty<string>());

        Assert.Empty(model.Groups);
        Assert.Empty(model.Letters);
        Assert.Equal(0, model.FileCount);
        Assert.Equal(0, model.ViewCount);
        Assert.Null(model.Find('A'));
        Assert.Null(model.Find('Z'));
        Assert.Null(model.Find('#'));
    }

    [Fact]
    public void AllFolders_WithPredicate_EmitNoLetters()
    {
        string[] view = { "Projects", "照片集", "New Folder" };
        IndexModel model = Build(view, view);

        Assert.Empty(model.Groups);
        Assert.Empty(model.Letters);
        Assert.Equal(0, model.FileCount);
        Assert.Equal(3, model.ViewCount);
        Assert.Null(model.Find('P'));
        Assert.Null(model.Find('Z'));
        Assert.Null(model.Find('#'));
    }

    [Fact]
    public void AllFolders_WithoutPredicate_AreTreatedAsFiles()
    {
        // isFolder == null means "every row is a file"; folder names then classify like any name.
        IndexModel model = IndexModel.Build(new[] { "Projects", "照片集" });

        Assert.Equal("PZ", LettersOf(model));
        Assert.Equal(2, model.FileCount);
        Assert.Equal(2, model.ViewCount);
        AssertTarget(model, 'P', 0, "Projects", new[] { "Projects", "照片集" });
        AssertTarget(model, 'Z', 1, "照片集", new[] { "Projects", "照片集" });
    }

    // ---------------------------------------------------------------------------------------------
    // Canonical bar order (#, A–Z) vs. first appearance
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void CanonicalOrder_IsAlphabetical_NotFirstAppearance()
    {
        string[] view = { "Zulu", "Alpha" };
        IndexModel model = IndexModel.Build(view);

        // Bar order is alphabetical even though Zulu comes first in the view.
        Assert.Equal("AZ", LettersOf(model));
        Assert.Equal(new[] { 'A', 'Z' }, model.Groups.Select(g => g.Letter).ToArray());

        // The jump target is still the first run in view order.
        AssertTarget(model, 'A', 1, "Alpha", view);
        AssertTarget(model, 'Z', 0, "Zulu", view);
    }

    [Fact]
    public void CanonicalOrder_ReverseAlphabet_IsFullySorted()
    {
        string[] view = { "Zulu", "Yankee", "Xray", "Alpha", "Bravo", "Charlie" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("ABCXYZ", LettersOf(model));
        AssertTarget(model, 'A', 3, "Alpha", view);
        AssertTarget(model, 'B', 4, "Bravo", view);
        AssertTarget(model, 'C', 5, "Charlie", view);
        AssertTarget(model, 'X', 2, "Xray", view);
        AssertTarget(model, 'Y', 1, "Yankee", view);
        AssertTarget(model, 'Z', 0, "Zulu", view);
    }

    [Fact]
    public void HanOnlyLetter_SitsAtItsAlphabeticalSlot_EvenThoughItsTargetIsAfterLatin()
    {
        // A only occurs in the Han block (after the Latin files): it still leads the bar, and its
        // jump target is the Han file's real view index.
        string[] view = { "Beta", "Zulu", "阿" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("ABZ", LettersOf(model));
        AssertTarget(model, 'A', 2, "阿", view);
        AssertTarget(model, 'B', 0, "Beta", view);
        AssertTarget(model, 'Z', 1, "Zulu", view);
        AssertRuns(model.Find('A')!, (2, "阿"));
    }

    // ---------------------------------------------------------------------------------------------
    // '#' is always the first bar entry, whatever its view position
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Hash_IsAlwaysFirst_EvenWhenItsFirstRunSortsAfterZ()
    {
        // Cyrillic / emoji sort after Z in Explorer; both are '#', so '#' has no early run here.
        string[] view = { "Alpha", "Zulu", "Привет", "🚀launch" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("#AZ", LettersOf(model));
        Assert.Equal('#', model.Groups[0].Letter);
        AssertTarget(model, '#', 2, "Привет", view);
        AssertRuns(model.Find('#')!, (2, "Привет"));   // Привет + 🚀launch are contiguous
        AssertTarget(model, 'A', 0, "Alpha", view);
        AssertTarget(model, 'Z', 1, "Zulu", view);
    }

    [Fact]
    public void Hash_MultipleRuns_BeforeAndAfterZ_AreAllCollectedUnderTopHash()
    {
        // #hashtag(#), Alpha(A), Привет(#), Zulu(Z), 🚀launch(#), Éclair(E)
        string[] view = { "#hashtag", "Alpha", "Привет", "Zulu", "🚀launch", "Éclair" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("#AEZ", LettersOf(model));
        IndexGroup hash = model.Find('#')!;
        Assert.Equal(0, hash.FirstViewIndex);
        Assert.Equal("#hashtag", hash.FirstName);
        AssertRuns(hash, (0, "#hashtag"), (2, "Привет"), (4, "🚀launch"));
        AssertTarget(model, 'A', 1, "Alpha", view);
        AssertTarget(model, 'E', 5, "Éclair", view);
        AssertTarget(model, 'Z', 3, "Zulu", view);
    }

    [Fact]
    public void Hash_OnlyAfterZ_TargetsFirstRunAfterZ_AndKeepsEveryRun()
    {
        // Alpha(A), Привет(#), Zulu(Z), 🚀launch(#): '#' is first in the bar but targets view index 1
        // (its first run), and the later emoji run stays reachable in Runs[1].
        string[] view = { "Alpha", "Привет", "Zulu", "🚀launch" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("#AZ", LettersOf(model));
        IndexGroup hash = model.Find('#')!;
        Assert.Equal(1, hash.FirstViewIndex);
        Assert.Equal("Привет", hash.FirstName);
        AssertRuns(hash, (1, "Привет"), (3, "🚀launch"));
        AssertTarget(model, 'A', 0, "Alpha", view);
        AssertTarget(model, 'Z', 2, "Zulu", view);
    }

    [Fact]
    public void Hash_OnlyFiles_ProduceASingleGroup()
    {
        string[] view = { "01-README", "Привет", "🚀launch" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("#", LettersOf(model));
        Assert.Single(model.Groups);
        IndexGroup hash = model.Find('#')!;
        AssertTarget(model, '#', 0, "01-README", view);
        AssertRuns(hash, (0, "01-README"));   // all contiguous
        Assert.Equal(3, model.FileCount);
        Assert.Equal(3, model.ViewCount);
    }

    // ---------------------------------------------------------------------------------------------
    // Folders: excluded, but view positions preserved; never split a run
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void FolderExclusion_KeepsViewIndices_AndNeverBecomesTheTarget()
    {
        // Projects(F), banana-01(B), 照片集(F), 报告(B), Alpha(A)
        string[] view = { "Projects", "banana-01", "照片集", "报告", "Alpha" };
        IndexModel model = Build(view, FixtureFolders);

        Assert.Equal("AB", LettersOf(model));
        Assert.Equal(3, model.FileCount);
        Assert.Equal(5, model.ViewCount);

        // B's target is the first *file*, at its real view index 1, not the folder at 0.
        AssertTarget(model, 'B', 1, "banana-01", view);
        // The folder at index 2 is skipped before run detection, so banana-01 and 报告 are
        // consecutive files and share a single run — the target stays banana-01, not 报告.
        AssertRuns(model.Find('B')!, (1, "banana-01"));
        AssertTarget(model, 'A', 4, "Alpha", view);

        // Neither folder name is a group target or a run start.
        foreach (IndexGroup g in model.Groups)
            foreach (IndexRun r in g.Runs)
            {
                Assert.DoesNotContain(r.FirstName, FixtureFolders);
                Assert.False(r.FirstViewIndex == 0 || r.FirstViewIndex == 2);
            }
        Assert.Null(model.Find('P'));   // 'Projects' is a folder and is not indexed
    }

    [Fact]
    public void FolderBetweenSameInitial_DoesNotSplitTheRun()
    {
        // The run is contiguous in the file sequence; folders are skipped before run detection.
        string[] view = { "banana-01", "Projects", "Beta Draft" };
        IndexModel model = Build(view, FixtureFolders);

        Assert.Equal("B", LettersOf(model));
        AssertTarget(model, 'B', 0, "banana-01", view);
        AssertRuns(model.Find('B')!, (0, "banana-01"));   // single run: 0 and 2 are consecutive files
        Assert.Equal(2, model.FileCount);
        Assert.Equal(3, model.ViewCount);
    }

    [Fact]
    public void FolderOnlyView_WithPredicate_HasNoLetters_ButKeepsViewCount()
    {
        string[] view = { "Projects", "照片集" };
        IndexModel model = Build(view, FixtureFolders);

        Assert.Empty(model.Letters);
        Assert.Equal(0, model.FileCount);
        Assert.Equal(2, model.ViewCount);
    }

    // ---------------------------------------------------------------------------------------------
    // Runs: contiguous Latin-then-Han, interleaved initials, first file of each run
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void ContiguousRuns_LatinThenHan_ShareOneRunPerLetter()
    {
        // Explorer's Han block follows the Latin block, so B is contiguous [banana-01, 报告] and
        // C is contiguous [cat-photo, 测试数据].
        string[] view = { "banana-01", "cat-photo", "报告", "测试数据" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("BC", LettersOf(model));
        AssertTarget(model, 'B', 0, "banana-01", view);
        AssertRuns(model.Find('B')!, (0, "banana-01"), (2, "报告"));
        AssertTarget(model, 'C', 1, "cat-photo", view);
        AssertRuns(model.Find('C')!, (1, "cat-photo"), (3, "测试数据"));
    }

    [Fact]
    public void InterleavedInitial_StartsANewRun_FirstRunStillWins()
    {
        // banana-01(B), Beta Draft(B), cat-photo(C), 报告(B): the C file splits B into two runs.
        string[] view = { "banana-01", "Beta Draft", "cat-photo", "报告" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("BC", LettersOf(model));
        AssertTarget(model, 'B', 0, "banana-01", view);
        AssertRuns(model.Find('B')!, (0, "banana-01"), (3, "报告"));
        AssertTarget(model, 'C', 2, "cat-photo", view);
        AssertRuns(model.Find('C')!, (2, "cat-photo"));
    }

    [Fact]
    public void CyrillicHashBetweenLatinAndHan_SplitsTheHanRunIntoASecondRun()
    {
        // banana-01(B), Beta Draft(B), Привет(#), 报告(B): the '#' row splits B's run.
        string[] view = { "banana-01", "Beta Draft", "Привет", "报告" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("#B", LettersOf(model));
        AssertTarget(model, 'B', 0, "banana-01", view);
        AssertRuns(model.Find('B')!, (0, "banana-01"), (3, "报告"));
        AssertTarget(model, '#', 2, "Привет", view);
        AssertRuns(model.Find('#')!, (2, "Привет"));
    }

    [Fact]
    public void FirstFileOfEachRun_IsRecorded_NotTheLastOrTheLetter()
    {
        // banana-01, banana-02 (one B run), cat-photo (C run 1), 报告 (B run 2), 测试数据 (C run 2),
        // 资料 (Z). Runs start at the first file that follows a different initial, never at the
        // second same-initial file and never at the letter's later files.
        string[] view = { "banana-01", "banana-02", "cat-photo", "报告", "测试数据", "资料" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("BCZ", LettersOf(model));
        AssertTarget(model, 'B', 0, "banana-01", view);
        AssertRuns(model.Find('B')!, (0, "banana-01"), (3, "报告"));
        AssertTarget(model, 'C', 2, "cat-photo", view);
        AssertRuns(model.Find('C')!, (2, "cat-photo"), (4, "测试数据"));
        AssertTarget(model, 'Z', 5, "资料", view);
        AssertRuns(model.Find('Z')!, (5, "资料"));
    }

    [Fact]
    public void MixedRealisticSortOrder_ProducesCanonicalBar_AndViewOrderRuns()
    {
        // A slice of the real Explorer order: #, digits/emoji/Cyrillic '#' rows, Latin A/B/C, Han B/C/Z.
        string[] view =
        {
            "#hashtag", "2026计划", "Alpha", "banana-01", "Beta Draft",
            "Привет", "报告", "测试数据", "长度", "重庆",
        };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("#ABCZ", LettersOf(model));
        AssertTarget(model, '#', 0, "#hashtag", view);
        AssertRuns(model.Find('#')!, (0, "#hashtag"), (5, "Привет"));
        AssertTarget(model, 'A', 2, "Alpha", view);
        AssertTarget(model, 'B', 3, "banana-01", view);
        AssertRuns(model.Find('B')!, (3, "banana-01"), (6, "报告"));
        AssertTarget(model, 'C', 7, "测试数据", view);
        AssertTarget(model, 'Z', 8, "长度", view);
        AssertRuns(model.Find('Z')!, (8, "长度"));   // 长度 + 重庆 contiguous
    }

    // ---------------------------------------------------------------------------------------------
    // '#' presence, noise / temp names, single file, null entry
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void NoHash_WhenEveryFileStartsWithALetter()
    {
        string[] view = { "Alpha", "banana-01", "报告", "Zulu" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("ABZ", LettersOf(model));
        Assert.DoesNotContain('#', model.Letters);
        Assert.Null(model.Find('#'));
        Assert.Equal(4, model.FileCount);
        AssertTarget(model, 'A', 0, "Alpha", view);
        AssertTarget(model, 'B', 1, "banana-01", view);
        // banana-01 and 报告 are adjacent files with the same initial: one run, target banana-01.
        AssertRuns(model.Find('B')!, (1, "banana-01"));
        AssertTarget(model, 'Z', 3, "Zulu", view);
    }

    [Fact]
    public void NoiseAndTempNames_MapToHash_AndKeepTheirViewPositions()
    {
        string[] view =
        {
            "~$报告.docx", "~WRL0001.tmp", "Thumbs.db", "desktop.ini", "报告.tmp", "~$预算.xlsx",
        };
        IndexModel model = IndexModel.Build(view);

        // ~$报告 and ~WRL are contiguous '#' at 0..1; Thumbs.db=T(2), desktop.ini=D(3),
        // 报告.tmp=B(4), ~$预算=#(5) starts a second '#' run.
        Assert.Equal("#BDT", LettersOf(model));
        AssertTarget(model, '#', 0, "~$报告.docx", view);
        AssertRuns(model.Find('#')!, (0, "~$报告.docx"), (5, "~$预算.xlsx"));
        AssertTarget(model, 'B', 4, "报告.tmp", view);
        AssertTarget(model, 'D', 3, "desktop.ini", view);
        AssertTarget(model, 'T', 2, "Thumbs.db", view);
    }

    [Fact]
    public void SingleFile_ProducesOneGroup()
    {
        string[] view = { "Alpha" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("A", LettersOf(model));
        Assert.Single(model.Groups);
        AssertTarget(model, 'A', 0, "Alpha", view);
        Assert.Equal(1, model.FileCount);
        Assert.Equal(1, model.ViewCount);
        Assert.Null(model.Find('#'));
    }

    [Fact]
    public void NullViewEntry_IsTreatedAsAnEmptyNamedHashFile()
    {
        string[] view = { null!, "Alpha" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("#A", LettersOf(model));
        Assert.Equal(2, model.FileCount);
        IndexGroup hash = model.Find('#')!;
        Assert.Equal(0, hash.FirstViewIndex);
        Assert.Equal(string.Empty, hash.FirstName);
        Assert.Equal(string.Empty, hash.Runs[0].FirstName);
        AssertTarget(model, 'A', 1, "Alpha", view);
    }

    // ---------------------------------------------------------------------------------------------
    // Find(): case-insensitive, canonical group, absent letters (selection outside the model)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Find_IsCaseInsensitive_AndReturnsTheCanonicalGroup()
    {
        string[] view = { "banana-01", "cat-photo", "报告" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("BC", LettersOf(model));
        IndexGroup upperB = model.Find('B')!;
        IndexGroup lowerB = model.Find('b')!;
        Assert.Same(upperB, lowerB);
        Assert.Equal(0, upperB.FirstViewIndex);
        AssertRuns(upperB, (0, "banana-01"), (2, "报告"));
        Assert.Same(model.Find('C'), model.Find('c'));
        Assert.Equal(1, model.Find('c')!.FirstViewIndex);
    }

    [Fact]
    public void Find_AbsentLetter_ReturnsNull_SoSelectionOutsideTheModelIsIgnored()
    {
        // A letter with no files in the current view has no group: the bar never shows it and a
        // lookup (e.g. for a selection whose initial is absent) returns null; the caller skips it.
        string[] view = { "Alpha", "banana-01", "报告" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("AB", LettersOf(model));
        Assert.Null(model.Find('C'));
        Assert.Null(model.Find('Q'));
        Assert.Null(model.Find('q'));
        Assert.Null(model.Find('Z'));
        Assert.Null(model.Find('#'));
        Assert.Null(model.Find('@'));
        Assert.Null(model.Find('中'));
        Assert.NotNull(model.Find('A'));
        Assert.NotNull(model.Find('B'));
        Assert.NotNull(model.Find('b'));
    }

    [Fact]
    public void Find_HashGroup_WorksEvenWhenHashOnlyExistsAfterZ()
    {
        string[] view = { "Alpha", "Привет" };
        IndexModel model = IndexModel.Build(view);

        Assert.Equal("#A", LettersOf(model));
        IndexGroup hash = model.Find('#')!;
        Assert.Equal('#', hash.Letter);
        Assert.Equal(1, hash.FirstViewIndex);
        Assert.Equal("Привет", hash.FirstName);
        Assert.Equal(0, model.Find('a')!.FirstViewIndex);
    }

    [Fact]
    public void FoldersAreNotInTheModel_SoFindForAFolderInitialCanBeNull()
    {
        // A selected folder ("照片集" → Z, "Projects" → P) is not in the model at all.
        string[] view = { "Projects", "照片集", "banana-01" };
        IndexModel model = Build(view, FixtureFolders);

        Assert.Equal("B", LettersOf(model));
        Assert.Null(model.Find('P'));
        Assert.Null(model.Find('Z'));
        Assert.Equal(2, model.Find('B')!.FirstViewIndex);
    }

    [Fact]
    public void Build_IsDeterministic_AndDoesNotMutateTheInput()
    {
        var view = new List<string> { "Zulu", "Alpha", "报告", "banana-01", "Привет" };
        string[] snapshot = view.ToArray();

        IndexModel first = IndexModel.Build(view);
        IndexModel second = IndexModel.Build(view);

        Assert.Equal(snapshot, view);
        Assert.Equal(first.Letters, second.Letters);
        Assert.Equal(first.FileCount, second.FileCount);
        Assert.Equal(first.ViewCount, second.ViewCount);
        for (int i = 0; i < first.Groups.Count; i++)
        {
            Assert.Equal(first.Groups[i].Letter, second.Groups[i].Letter);
            Assert.Equal(first.Groups[i].FirstViewIndex, second.Groups[i].FirstViewIndex);
            Assert.Equal(first.Groups[i].FirstName, second.Groups[i].FirstName);
            Assert.Equal(
                first.Groups[i].Runs.Select(r => (r.Initial, r.FirstViewIndex, r.FirstName)),
                second.Groups[i].Runs.Select(r => (r.Initial, r.FirstViewIndex, r.FirstName)));
        }
    }

    // ---------------------------------------------------------------------------------------------
}
