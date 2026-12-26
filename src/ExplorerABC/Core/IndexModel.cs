namespace ExplorerABC;

/// <summary>One contiguous run of items (files or folders) that share an initial inside the Explorer view order.</summary>
public sealed class IndexRun
{
    public char Initial { get; init; }
    public int FirstViewIndex { get; init; }
    public string FirstName { get; init; } = string.Empty;

    /// <summary>How many rows in this run are files (not folders). 0 means the run is folder-only.</summary>
    public int FileCount { get; init; }

    /// <summary>View index of the first file in the run, or -1 when <see cref="FileCount"/> is 0.</summary>
    public int FirstFileViewIndex { get; init; } = -1;

    /// <summary>Name of the first file in the run, or empty when <see cref="FileCount"/> is 0.</summary>
    public string FirstFileName { get; init; } = string.Empty;
}

/// <summary>The row a letter jump selects: the first file of a run, or the run's first item when it is folder-only.</summary>
public readonly record struct IndexTarget(int RunIndex, int ViewIndex, string Name, bool IsFile);

/// <summary>A letter shown in the bar, plus every contiguous run of items carrying that initial.</summary>
public sealed class IndexGroup
{
    public char Letter { get; init; }

    /// <summary>View index (0-based, folders included) of the first item with this initial, in view order.</summary>
    public int FirstViewIndex { get; init; }

    public string FirstName { get; init; } = string.Empty;

    /// <summary>
    /// All contiguous runs, in view order. Extra runs exist only when Windows' own sort puts another
    /// initial between two items with the same initial (e.g. Latin B, then a Chinese B after the Han
    /// block), or when a folder block and a file block share a letter (e.g. <c>AlphaFolder</c> before
    /// <c>apple-01.txt</c>).
    /// </summary>
    public IReadOnlyList<IndexRun> Runs { get; init; } = Array.Empty<IndexRun>();

    /// <summary>
    /// Order in which runs are visited by successive clicks on the letter. It starts at the first run
    /// that contains a file (so the first click selects the first <em>file</em> of that initial) and
    /// wraps around in view order, so folder-only runs remain reachable by repeated clicks. When the
    /// letter has no files at all, this is simply 0, 1, …, Runs.Count-1.
    /// </summary>
    public IReadOnlyList<int> TargetRunOrder { get; init; } = Array.Empty<int>();

    /// <summary>Number of targets a click cycles through (at least 1 for a non-empty group).</summary>
    public int TargetCount => TargetRunOrder.Count > 0 ? TargetRunOrder.Count : Runs.Count;
}

/// <summary>
/// Builds the alphabetical index from the real, current Explorer view order.
/// <para>
/// All rows in the view are indexed by default — files <b>and folders</b> — so a folder like
/// A drive root (mostly directories) still gets every letter that is visibly present. Only initials
/// that actually occur are emitted, in bar order (<c>#</c>, then A–Z), with no blank slots. Initials
/// come from <see cref="InitialClassifier"/> and follow the Windows zh-CN collation order, so the
/// letters match the order Explorer itself displays for folder and file names.
/// </para>
/// <para>
/// Jump targets prefer files. For each letter the first target is the first <em>file</em> whose name
/// maps to that initial; if the letter only occurs on folders (e.g. <c>Projects</c> → P), the first
/// folder is the target instead. Repeated clicks cycle through the remaining runs (other file blocks
/// first, then folder-only blocks) so folders stay reachable. <see cref="ResolveTarget"/> is the
/// single source of truth for "what row does target position N point at".
/// </para>
/// <para>
/// The bar order and the list order can disagree at the edges of Windows' sort: rows whose names
/// start with digits, symbols, Cyrillic or emoji are classified as <c>#</c>; a <c>#</c> run can sit
/// after the Latin rows. The <c>#</c> group is always the first group in the bar and its target is
/// the first <c>#</c> file in the view; near-end targets are handled by the controller (scroll to
/// the bottom and show a target toast). Likewise a letter that occurs only on Han names appears at
/// its alphabetical slot even though the Han block sits after Latin names.
/// </para>
/// </summary>
public sealed class IndexModel
{
    public IReadOnlyList<IndexGroup> Groups { get; }
    public IReadOnlyList<char> Letters { get; }

    /// <summary>Number of rows that were indexed (folders included unless a filter excluded them).</summary>
    public int FileCount { get; }

    /// <summary>Number of rows in the view, including rows skipped by an <c>excludeFolders</c> filter.</summary>
    public int ViewCount { get; }

    private IndexModel(List<IndexGroup> groups, int fileCount, int viewCount)
    {
        Groups = groups;
        Letters = groups.Select(g => g.Letter).ToArray();
        FileCount = fileCount;
        ViewCount = viewCount;
    }

    private sealed class RunAccum
    {
        public char Initial;
        public int FirstViewIndex;
        public string FirstName = string.Empty;
        public int FileCount;
        public int FirstFileViewIndex = -1;
        public string FirstFileName = string.Empty;
    }

    /// <summary>
    /// Build the model.
    /// </summary>
    /// <param name="viewNames">All names in the current Explorer view order, folders included.</param>
    /// <param name="excludeFolders">
    /// Optional exclusion filter. The app passes <c>null</c>: every row (files and folders) is
    /// indexed. A non-null predicate keeps row positions but skips matching rows from the index
    /// (used by a few tests and available to callers that need a files-only index).
    /// </param>
    /// <param name="isFolder">
    /// Optional folder classifier used to decide which rows count as files for jump targets and
    /// target ordering. The app passes its real folder test (COM flags + filesystem fallback) with
    /// <paramref name="excludeFolders"/> left <c>null</c>. When omitted, every indexed row is treated
    /// as a file (so target order is plain view order — the historical behaviour for tests that do
    /// not model folders).
    /// </param>
    public static IndexModel Build(
        IReadOnlyList<string> viewNames,
        Func<string, bool>? excludeFolders = null,
        Func<string, bool>? isFolder = null)
    {
        var runsByInitial = new Dictionary<char, List<RunAccum>>();
        char? lastInitial = null;
        int fileCount = 0;

        for (int i = 0; i < viewNames.Count; i++)
        {
            string name = viewNames[i] ?? string.Empty;
            if (excludeFolders != null && excludeFolders(name)) continue;

            char initial = InitialClassifier.GetInitial(name);
            if (initial != '#' && (initial < 'A' || initial > 'Z')) initial = '#';
            fileCount++;

            bool folder = isFolder != null && isFolder(name);

            if (!runsByInitial.TryGetValue(initial, out var runs))
            {
                runs = new List<RunAccum>();
                runsByInitial[initial] = runs;
            }

            if (lastInitial != initial)
            {
                runs.Add(new RunAccum { Initial = initial, FirstViewIndex = i, FirstName = name });
            }

            if (!folder)
            {
                RunAccum cur = runs[^1];
                cur.FileCount++;
                if (cur.FirstFileViewIndex < 0)
                {
                    cur.FirstFileViewIndex = i;
                    cur.FirstFileName = name;
                }
            }

            lastInitial = initial;
        }

        // Canonical bar order: # first, then A–Z. Only initials that actually occur are emitted.
        var groups = new List<IndexGroup>();
        foreach (char letter in "#ABCDEFGHIJKLMNOPQRSTUVWXYZ")
        {
            if (!runsByInitial.TryGetValue(letter, out var accums) || accums.Count == 0) continue;

            var runs = accums.Select(a => new IndexRun
            {
                Initial = a.Initial,
                FirstViewIndex = a.FirstViewIndex,
                FirstName = a.FirstName,
                FileCount = a.FileCount,
                FirstFileViewIndex = a.FirstFileViewIndex,
                FirstFileName = a.FirstFileName,
            }).ToList();

            // Start at the first run that actually contains a file; wrap in view order so any
            // folder-only runs (which sort before the file block) stay reachable with extra clicks.
            int start = 0;
            for (int r = 0; r < runs.Count; r++)
            {
                if (runs[r].FileCount > 0) { start = r; break; }
            }
            var order = new List<int>(runs.Count);
            for (int k = 0; k < runs.Count; k++) order.Add((start + k) % runs.Count);

            groups.Add(new IndexGroup
            {
                Letter = letter,
                FirstViewIndex = runs[0].FirstViewIndex,
                FirstName = runs[0].FirstName,
                Runs = runs,
                TargetRunOrder = order,
            });
        }

        return new IndexModel(groups, fileCount, viewNames.Count);
    }

    /// <summary>
    /// Resolve target position <paramref name="targetPos"/> of a letter into the real row it points
    /// at. Positions wrap, so callers can pass <c>cyclePos</c> directly. A run that contains files
    /// resolves to its first file (even if a non-name sort put a folder before it); a folder-only run
    /// resolves to its first row.
    /// </summary>
    public static IndexTarget ResolveTarget(IndexGroup group, int targetPos = 0)
    {
        int runCount = group.Runs.Count;
        if (runCount == 0) return new IndexTarget(0, 0, string.Empty, false);

        int orderCount = group.TargetRunOrder.Count;
        int pos = orderCount > 0 ? ((targetPos % orderCount) + orderCount) % orderCount : 0;
        int runIndex = orderCount > 0 ? group.TargetRunOrder[pos] : Math.Clamp(pos, 0, runCount - 1);
        IndexRun run = group.Runs[runIndex];
        return run.FileCount > 0
            ? new IndexTarget(runIndex, run.FirstFileViewIndex, run.FirstFileName, true)
            : new IndexTarget(runIndex, run.FirstViewIndex, run.FirstName, false);
    }

    public IndexGroup? Find(char letter)
    {
        char upper = char.ToUpperInvariant(letter);
        foreach (var g in Groups)
        {
            if (g.Letter == upper) return g;
        }
        return null;
    }
}
