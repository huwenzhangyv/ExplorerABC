using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace ExplorerABC;

/// <summary>
/// Maps the first visible character of an Explorer item name to the overlay column's initial:
///   - ASCII A-Z / a-z, fullwidth Latin (Ａ-Ｚ, ａ-ｚ), and all other Latin letters (É, Æ, ß, Ł, ...) -> A-Z
///   - Han / CJK compatibility / Ext A-B / 々 〇 ... -> the pinyin-initial region the character occupies in
///     the real Windows 11 zh-CN (NLS) file order (so 重庆 -> Z, 长度 -> Z, 厦门 -> S, 朝阳 -> C).
///   - digits, punctuation, symbols, Cyrillic, Greek, kana, Hangul, emoji, ... -> '#'
/// The classification is *derived from the same comparator Explorer uses*, not from a pinyin dictionary:
/// a Han character gets the letter L iff  boundary[L] <= ch < boundary[next(L)]  under Windows zh-CN order.
/// That makes every group's rows sit in that letter's region in the actual list, and "click L -> scroll to
/// the first row of L" always lands on the first row of the group.
///
/// Backends (auto-selected, see <see cref="ActiveComparer"/>):
///   "nls"     - .NET NLS zh-CN CompareInfo. Only active when the process enabled NLS before any culture
///               was used:  AppContext.SetSwitch("System.Globalization.UseNls", true);  (first line of Main)
///               or env DOTNET_SYSTEM_GLOBALIZATION_USENLS=1. Plain .NET 8 on Windows defaults to ICU,
///               whose zh-CN order is NOT Explorer's (Han sorts before Latin, and 6.2% of Han chars land
///               in a different region), so ICU is never used for Han.
///   "logical" - StrCmpLogicalW (shlwapi.dll), the comparator Windows Explorer's logical sort uses.
///               Used automatically on Windows when NLS is not active; matches NLS on all 20,992 BMP Han,
///               7,129 extra CJK chars and 672 Latin chars measured (see FINDINGS.md). No switch needed.
///   "none"    - not Windows and NLS unavailable: Latin/ASCII still work, Han -> '#'; IsSupported == false.
///
/// Thread-safe: all state is static readonly; no per-call CompareInfo allocation; at most ~6 comparisons
/// per name (binary search). No NuGet dependencies, no data tables beyond the 23 boundary characters.
/// </summary>
public static class InitialClassifier
{
    /// <summary>Initial for digits, symbols, other scripts and anything unclassifiable.</summary>
    public const char Other = '#';

    /// <summary>Latin letters, column order (A-Z, all 26; Han never yields I, U or V).</summary>
    public const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>Full column order: '#' first, then A-Z.</summary>
    public const string ColumnOrder = "#ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>The initial letters a Han character can map to (no I, U, V in pinyin).</summary>
    public const string HanLetters = "ABCDEFGHJKLMNOPQRSTWXYZ";

    // First row of each pinyin-initial region in the real Windows zh-CN order among U+4E00..U+9FFF
    // (derived in research/algo/analyze.py + analyze2.py, see FINDINGS.md). Index i matches HanLetters[i];
    // the first entry ("吖") is the very first Han character, i.e. the start of the A region.
    // Note H = 哈 (not the DP-optimal 腂, which Windows places at the end of G: its readings are lei/guo/hua).
    private static readonly string[] HanBoundaryStrings =
    {
        "吖", "八", "攃", "咑", "妸", "发", "旮", "哈", "丌", "咔", "垃", "呒",
        "拏", "噢", "帊", "七", "冄", "仨", "他", "屲", "夕", "丫", "帀",
    };

    // Sentinel strings, all single BMP chars.
    private const string LatinFirst = "A";
    private const string AfterLatin = "\u03B1"; // α: first char after the whole Latin block in NLS order
    private const string FirstHan = "吖";      // = HanBoundaryStrings[0]

    private static readonly string[] LatinLetters = { "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z" };

    private static readonly CompareInfo ZhCompare = CultureInfo.GetCultureInfo("zh-CN").CompareInfo;

    // 0 = none, 1 = NLS CompareInfo, 2 = StrCmpLogicalW
    private static readonly int Backend = DetectBackend();

    /// <summary>"nls", "logical" or "none" — which comparator the classifier is actually using.</summary>
    public static string ActiveComparer => Backend == 1 ? "nls" : Backend == 2 ? "logical" : "none";

    /// <summary>True when Han classification is available (NLS active, or Windows StrCmpLogicalW fallback).</summary>
    public static bool IsSupported => Backend != 0;

    /// <summary>
    /// Initial for the first visible character of <paramref name="name"/>, or <see cref="Other"/>.
    /// Leading combining marks (e.g. a name that starts with U+0301) are skipped, so "e\u0301clair"
    /// and "\u0301abc" classify by their first base character; null/empty/whitespace/marks-only -> '#'.
    /// </summary>
    public static char GetInitial(string? name)
    {
        if (string.IsNullOrEmpty(name)) return Other;

        int i = 0, len = name.Length;
        while (i < len)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(name, i);
            if (cat == UnicodeCategory.NonSpacingMark || cat == UnicodeCategory.SpacingCombiningMark || cat == UnicodeCategory.EnclosingMark)
            {
                i += IsSurrogatePairAt(name, i) ? 2 : 1;
                continue;
            }
            break;
        }
        if (i >= len) return Other;

        int step = IsSurrogatePairAt(name, i) ? 2 : 1;
        int cp = step == 2 ? char.ConvertToUtf32(name, i) : name[i];
        return Classify(name, i, step, cp);
    }

    /// <summary>Classify a single rune without the leading-mark skipping of <see cref="GetInitial(string)"/>.</summary>
    public static char GetInitial(Rune rune)
    {
        Span<char> buf = stackalloc char[2];
        int n = rune.EncodeToUtf16(buf);
        return n == 1 ? Classify(buf[0].ToString(), 0, 1, buf[0]) : Classify(new string(buf[..n]), 0, 2, rune.Value);
    }

    private static char Classify(string name, int index, int length, int cp)
    {
        // 1. ASCII: A-Z / a-z are the only letters; digits, punctuation, space, control -> '#'.
        if (cp < 0x80)
        {
            if (cp >= 'A' && cp <= 'Z') return (char)cp;
            if (cp >= 'a' && cp <= 'z') return (char)(cp - ('a' - 'A'));
            return Other;
        }

        // 2. Fullwidth/halfwidth forms (U+FF00..FFEF): fullwidth Latin maps to ASCII; fullwidth digits,
        //    fullwidth punctuation and halfwidth kana are '#'. (Ａfullwidth.txt sorts in the A region.)
        if (cp >= 0xFF00 && cp <= 0xFFEF)
        {
            if (cp >= 0xFF21 && cp <= 0xFF3A) return (char)('A' + (cp - 0xFF21));
            if (cp >= 0xFF41 && cp <= 0xFF5A) return (char)('A' + (cp - 0xFF41));
            return Other;
        }

        // 3. Latin block: everything that Windows sorts in [A, α) gets the region letter it sorts in.
        //    Covers accented/extended Latin (É, Ø, Ł, Ɂ, ɐ...), ligatures (ﬀ, ﬁ), Ⓐ, ℡, ª, º, fullwidth-styled.
        //    (No NFKD needed: the region is taken from the actual order, so Æ->A, ß->S, Þ->T, ... all agree.)
        if (CompareGrapheme(name, index, length, LatinFirst) >= 0)
        {
            if (CompareGrapheme(name, index, length, AfterLatin) < 0)
                return LatinRegion(name, index, length);
        }

        // 4. CJK-like block: Han, Ext A/B+, compatibility ideographs, CJK radicals, 々 〇 〻, enclosed CJK.
        //    Only chars at or after the first Han char (吖) are in the Han order; earlier CJK radicals
        //    (e.g. ⺀) sort in the gap before A, i.e. '#'.
        if (IsCjkLike(cp) && CompareGrapheme(name, index, length, FirstHan) >= 0)
            return HanRegion(name, index, length);

        // 5. Everything else: Cyrillic, Greek, kana, Hangul (even though Hangul sorts after Han), Arabic,
        //    emoji, symbols, math letters (𝐀), ① ⑴ Ⅳ, ... -> '#'.
        return Other;
    }

    /// <summary>Largest Latin letter L with grapheme >= L; caller has checked grapheme >= "A" and &lt; α.</summary>
    private static char LatinRegion(string name, int index, int length)
    {
        int lo = 0, hi = LatinLetters.Length - 1, best = 0;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (CompareGrapheme(name, index, length, LatinLetters[mid]) >= 0) { best = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return (char)('A' + best);
    }

    /// <summary>Largest boundary i with grapheme >= HanBoundaryStrings[i]; 帀 (Z) is the last, so >= 帀 -> Z.</summary>
    private static char HanRegion(string name, int index, int length)
    {
        int lo = 0, hi = HanBoundaryStrings.Length - 1, best = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (CompareGrapheme(name, index, length, HanBoundaryStrings[mid]) >= 0) { best = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return best < 0 ? Other : HanLetters[best];
    }

    /// <summary>Compare name[index..index+length] with a single-char boundary using the active backend.</summary>
    private static int CompareGrapheme(string name, int index, int length, string boundary)
    {
        if (Backend == 1)
            return ZhCompare.Compare(name, index, length, boundary, 0, boundary.Length, CompareOptions.None);
        if (Backend == 2)
            return StrCmpLogicalW(length == 1 ? name[index].ToString() : name.Substring(index, 2), boundary);
        // No backend: order only ASCII/known Latin so Latin classification still works without Han support.
        return string.CompareOrdinal(name.Substring(index, length), boundary);
    }

    private static int DetectBackend()
    {
        try
        {
            // NLS signature (zh-CN): Han after Latin; 懊 (A region) before 八 (first B row);
            // 娭 (X region) after 八. Under ICU: 阿 < Z, 懊 > 八, 娭 < 八.
            bool nls = ZhCompare.Compare("阿", "Z", CompareOptions.None) > 0
                       && ZhCompare.Compare("懊", "八", CompareOptions.None) < 0
                       && ZhCompare.Compare("娭", "八", CompareOptions.None) > 0;
            if (nls) return 1;
        }
        catch (CultureNotFoundException)
        {
            // fall through
        }
        if (OperatingSystem.IsWindows())
        {
            try
            {
                // Smoke-test the P/Invoke and the expected Explorer/NLS relationship.
                if (StrCmpLogicalW("阿", "Z") > 0 && StrCmpLogicalW("懊", "八") < 0 && StrCmpLogicalW("娭", "八") > 0)
                    return 2;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        return 0;
    }

    private static bool IsSurrogatePairAt(string s, int i)
        => char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]);

    /// <summary>CJK-like ranges that live in the Han collation order (or its tail).</summary>
    private static bool IsCjkLike(int cp)
        => (cp >= 0x2E80 && cp <= 0x2EFF)   // CJK Radicals Supplement (⺀ sorts before 阿 -> '#')
        || (cp >= 0x2F00 && cp <= 0x2FDF)   // Kangxi Radicals (⼀ -> tail)
        || (cp >= 0x3005 && cp <= 0x3007)   // 々 〆 〇
        || cp == 0x303B                      // 〻
        || (cp >= 0x3200 && cp <= 0x33FF)   // Enclosed CJK (㈠ -> Z)
        || (cp >= 0x3400 && cp <= 0x4DBF)   // CJK Ext A
        || (cp >= 0x4E00 && cp <= 0x9FFF)   // CJK Unified Ideographs
        || (cp >= 0xF900 && cp <= 0xFAFF)   // CJK Compatibility Ideographs
        || (cp >= 0x20000 && cp <= 0x2EE5F) // Ext B..I
        || (cp >= 0x30000 && cp <= 0x323AF);// Ext G/H

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string x, string y);
}
