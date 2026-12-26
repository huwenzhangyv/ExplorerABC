using System.Runtime.InteropServices;

namespace ExplorerABC;

/// <summary>How the current Explorer view is ordered relative to a Name sort.</summary>
public enum NameSort
{
    /// <summary>Not Name ascending and not Name descending (e.g. sorted by Type, Date or Size).</summary>
    None,
    /// <summary>Folders first, then files, each group sorted with Explorer's natural name order.</summary>
    Ascending,
    /// <summary>Exactly the reverse of <see cref="Ascending"/>: files first (reversed), then folders (reversed).</summary>
    Descending,
}

/// <summary>
/// Detects whether the items in an Explorer view are in Name ascending or Name descending order,
/// using the same natural, case-insensitive comparison Explorer uses (<c>StrCmpLogicalW</c>).
/// <para>
/// Since 1.4.0 this is a read-only check used as a fallback / cross-check for the sort indicators
/// reported by the view's column headers. The tool never re-sorts or clicks a header: it only
/// shows its index when the view is Details and sorted by Name, in either direction. Descending
/// is not "folders first, then files, each reversed" — Windows reverses the entire ascending list,
/// so files come before folders in descending order; both layouts are modelled here.
/// </para>
/// </summary>
public static class NameOrder
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string a, string b);

    /// <summary>
    /// Classifies <paramref name="view"/> as Name ascending, Name descending or neither.
    /// <paramref name="folderMap"/> (from Shell COM) is the primary folder source;
    /// <paramref name="folderFallback"/> is consulted only for a name missing from the map, so a
    /// folder that COM did not report can never be treated as a file. A view with zero or one
    /// item is trivially ascending (the caller may prefer the sort direction reported by Explorer).
    /// </summary>
    public static NameSort GetNameSort(
        IReadOnlyList<string> view,
        IReadOnlyDictionary<string, bool>? folderMap,
        Func<string, bool>? folderFallback = null)
    {
        if (view.Count < 2) return NameSort.Ascending;

        var folders = new List<string>();
        var files = new List<string>();
        foreach (string name in view)
        {
            bool isFolder = false;
            if (folderMap != null && folderMap.TryGetValue(name, out bool mapped))
            {
                isFolder = mapped;
            }
            else if (folderFallback != null)
            {
                isFolder = folderFallback(name);
            }
            if (isFolder) folders.Add(name);
            else files.Add(name);
        }

        folders.Sort(StrCmpLogicalW);
        files.Sort(StrCmpLogicalW);

        // Expected ascending order: folders, then files.
        var ascending = new List<string>(folders.Count + files.Count);
        ascending.AddRange(folders);
        ascending.AddRange(files);

        bool isAscending = true;
        for (int i = 0; i < ascending.Count; i++)
        {
            if (!string.Equals(view[i], ascending[i], StringComparison.Ordinal))
            {
                isAscending = false;
                break;
            }
        }
        if (isAscending) return NameSort.Ascending;

        // Expected descending order: the whole ascending list reversed (files first, then folders).
        for (int i = 0; i < ascending.Count; i++)
        {
            if (!string.Equals(view[i], ascending[ascending.Count - 1 - i], StringComparison.Ordinal))
            {
                return NameSort.None;
            }
        }
        return NameSort.Descending;
    }

    /// <summary>
    /// True when <paramref name="view"/> equals folders-then-files sorted by Explorer's natural
    /// name order. Kept as a convenience wrapper for existing callers/tests; the controller now
    /// uses <see cref="GetNameSort"/> and treats Descending as supported too.
    /// </summary>
    public static bool IsNameAscending(
        IReadOnlyList<string> view,
        IReadOnlyDictionary<string, bool>? folderMap,
        Func<string, bool>? folderFallback = null) =>
        GetNameSort(view, folderMap, folderFallback) == NameSort.Ascending;
}
