using System.Text;

namespace ExplorerABC.Tests;

/// <summary>
/// Unit tests for <see cref="InitialClassifier"/>.
/// <para>
/// The classifier has two Windows Windows-collation backends: the NLS zh-CN table (when the process
/// opts into NLS) and the <c>StrCmpLogicalW</c> fallback used by default on Windows. The mappings
/// asserted unconditionally below are the ones the classifier's contract promises for both backends
/// (ASCII, fullwidth, accented Latin, the 23 zh-CN pinyin boundaries, the fixture's Chinese names and
/// common pinyin syllables). A few non-ASCII symbols / extension ideographs are routed by the active
/// collation region rather than by a script table; those are documented and asserted only when the
/// logical fallback is the active backend.
/// </para>
/// </summary>
public class InitialClassifierTests
{
    // ---------------------------------------------------------------------------------------------
    // Constants and backend contract
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Constants_MatchTheCanonicalBarContract()
    {
        Assert.Equal('#', InitialClassifier.Other);
        Assert.Equal("ABCDEFGHIJKLMNOPQRSTUVWXYZ", InitialClassifier.Letters);
        Assert.Equal("#ABCDEFGHIJKLMNOPQRSTUVWXYZ", InitialClassifier.ColumnOrder);
        Assert.Equal("ABCDEFGHJKLMNOPQRSTWXYZ", InitialClassifier.HanLetters);

        Assert.Equal(26, InitialClassifier.Letters.Length);
        Assert.Equal('#', InitialClassifier.ColumnOrder[0]);
        Assert.Equal(InitialClassifier.Letters, InitialClassifier.ColumnOrder.Substring(1));
        // Han pinyin initials: no I, U or V (no standard Mandarin syllable starts with them).
        Assert.Equal(23, InitialClassifier.HanLetters.Length);
        Assert.DoesNotContain('I', InitialClassifier.HanLetters);
        Assert.DoesNotContain('U', InitialClassifier.HanLetters);
        Assert.DoesNotContain('V', InitialClassifier.HanLetters);
        foreach (char c in InitialClassifier.HanLetters)
            Assert.Contains(c, InitialClassifier.Letters);
    }

    [Fact]
    public void ActiveComparer_IsAKnownBackend_AndIsSupportedAgreesWithIt()
    {
        string comparer = InitialClassifier.ActiveComparer;
        Assert.Contains(comparer, new[] { "nls", "logical", "none" });
        Assert.Equal(comparer != "none", InitialClassifier.IsSupported);

        if (OperatingSystem.IsWindows())
        {
            // The supported Windows backends are the NLS zh-CN table and the StrCmpLogicalW fallback.
            Assert.True(InitialClassifier.IsSupported, "InitialClassifier should support Windows");
            Assert.Contains(comparer, new[] { "nls", "logical" });
        }
        else
        {
            Assert.Equal("none", comparer);
            Assert.False(InitialClassifier.IsSupported);
        }
    }

    [Fact]
    public void GetInitial_AlwaysReturnsHashOrUppercaseAsciiLetter()
    {
        string[] names =
        {
            "Alpha", "a", "Z", "01-README", "2026计划", "3D模型", "#hashtag", "(草稿)说明", "_underscore",
            "Ａfullwidth", "Éclair", "Привет", "🚀launch", "报告", "阿", "八", "吖", "帀", "中文", "资料",
            "Æ", "ß", "Ø", "Ł", "Þ", "Œ", "İ", "ı", "Ğ", "Ş", "Ţ", "㐀", "𠀀", "𠮷", "々", "〇",
            "⺀", "〆", "™", "℡", "ﬁ", "α", "Ω", "Ж", "あ", "한", "①", "Ⅳ", "𝐀", "€",
            " ", "\u3000", "\u200B", "\u0301", "\u0301abc", "e\u0301clair", "", "~$报告.docx", "Thumbs.db",
            "desktop.ini", ".DS_Store", "～报告", "（草稿）", "０", "ｱ", "\u00A0", "~WRL0001.tmp",
        };

        foreach (string name in names)
        {
            char result = InitialClassifier.GetInitial(name);
            Assert.True(
                result == '#' || (result >= 'A' && result <= 'Z'),
                $"GetInitial(\"{name}\") returned U+{(int)result:X4} '{result}', expected '#' or 'A'..'Z'");
            // Every emitted initial must be a column the bar can show.
            Assert.Contains(result, InitialClassifier.ColumnOrder);
        }

        Assert.Equal('#', InitialClassifier.GetInitial((string?)null));
    }

    // ---------------------------------------------------------------------------------------------
    // ASCII: case-insensitive; first visible character decides
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("A", 'A')]
    [InlineData("a", 'A')]
    [InlineData("Z", 'Z')]
    [InlineData("z", 'Z')]
    [InlineData("Alpha", 'A')]
    [InlineData("apple-notes", 'A')]
    [InlineData("Zulu", 'Z')]
    [InlineData("Beta Draft", 'B')]
    [InlineData("LICENSE", 'L')]
    [InlineData("README.md", 'R')]
    [InlineData("notes.txt", 'N')]
    [InlineData("desktop.ini", 'D')]
    [InlineData("Thumbs.db", 'T')]
    [InlineData("Mike.txt", 'M')]
    [InlineData("Delta.md", 'D')]
    [InlineData("Echo.txt", 'E')]
    [InlineData("Foxtrot.txt", 'F')]
    [InlineData("Golf.txt", 'G')]
    [InlineData("Hotel.txt", 'H')]
    [InlineData("India.txt", 'I')]
    [InlineData("Juliet.txt", 'J')]
    [InlineData("Kilo.txt", 'K')]
    [InlineData("Lima.txt", 'L')]
    [InlineData("November.txt", 'N')]
    [InlineData("Oscar.txt", 'O')]
    [InlineData("Papa.txt", 'P')]
    [InlineData("Quebec.txt", 'Q')]
    [InlineData("Romeo.txt", 'R')]
    [InlineData("Sierra.txt", 'S')]
    [InlineData("Tango.txt", 'T')]
    [InlineData("Uniform.txt", 'U')]
    [InlineData("Victor.txt", 'V')]
    [InlineData("Whiskey.txt", 'W')]
    [InlineData("Xray.txt", 'X')]
    [InlineData("Yankee.txt", 'Y')]
    [InlineData("A1", 'A')]
    [InlineData("a_b", 'A')]
    [InlineData("A B", 'A')]
    [InlineData("abc0", 'A')]
    [InlineData("Z_1", 'Z')]
    [InlineData("A-README.md", 'A')]
    public void Ascii_Names_UseTheFirstLetter_CaseInsensitively(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    // ---------------------------------------------------------------------------------------------
    // Digits, ASCII symbols and blank / whitespace names
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("01-README", '#')]
    [InlineData("2026计划", '#')]
    [InlineData("3D模型", '#')]
    [InlineData("0", '#')]
    [InlineData("9", '#')]
    [InlineData("42", '#')]
    [InlineData("0abc", '#')]
    [InlineData("2026", '#')]
    [InlineData("3D", '#')]
    [InlineData("1", '#')]
    public void Digits_AreNotIndexed_TheyMapToHash(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    [Theory]
    [InlineData("#hashtag", '#')]
    [InlineData("(草稿)说明", '#')]
    [InlineData("_underscore", '#')]
    [InlineData("$RECYCLE.BIN", '#')]
    [InlineData(".DS_Store", '#')]
    [InlineData("~$报告.docx", '#')]
    [InlineData("~WRL0001.tmp", '#')]
    [InlineData("~$预算.xlsx", '#')]
    [InlineData("~report", '#')]
    [InlineData("-dash", '#')]
    [InlineData("!bang", '#')]
    [InlineData("@at", '#')]
    [InlineData("＋plus", '#')]
    [InlineData(" A", '#')]
    [InlineData("\tA", '#')]
    [InlineData("  ", '#')]
    [InlineData("\t", '#')]
    [InlineData("\r\n", '#')]
    public void AsciiSymbols_BlankAndLeadingSpace_MapToHash(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    [Theory]
    [InlineData(null, '#')]
    [InlineData("", '#')]
    [InlineData(" ", '#')]
    [InlineData("   ", '#')]
    [InlineData("\t", '#')]
    [InlineData("\r\n", '#')]
    [InlineData("\u3000", '#')]   // ideographic space
    [InlineData("\u00A0", '#')]   // no-break space
    [InlineData("\u200B", '#')]   // zero-width space
    public void EmptyNullAndWhitespace_MapToHash(string? name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    // ---------------------------------------------------------------------------------------------
    // Fullwidth forms (U+FF00..U+FFEF)
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Ａfullwidth", 'A')]
    [InlineData("Ａ", 'A')]
    [InlineData("Ｚ", 'Z')]
    [InlineData("ａ", 'A')]
    [InlineData("ｚ", 'Z')]
    [InlineData("ＡＢＣ", 'A')]
    [InlineData("Ｂeta", 'B')]
    [InlineData("０", '#')]
    [InlineData("９", '#')]
    [InlineData("０１２", '#')]
    [InlineData("！", '#')]
    [InlineData("～", '#')]
    [InlineData("～报告", '#')]
    [InlineData("（草稿）", '#')]
    [InlineData("ｱ", '#')]
    [InlineData("ｶ", '#')]
    [InlineData("ﾊﾝｶｸ", '#')]
    [InlineData("　", '#')]
    public void FullwidthForms_FoldLatinLetters_AndMapEverythingElseToHash(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    // ---------------------------------------------------------------------------------------------
    // Accented / extended Latin: mapped through the zh-CN collation region, not NFKD stripping
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Éclair", 'E')]
    [InlineData("é", 'E')]
    [InlineData("e\u0301clair", 'E')]
    [InlineData("e\u0301", 'E')]
    [InlineData("Über", 'U')]
    [InlineData("Öl", 'O')]
    [InlineData("Ñandú", 'N')]
    [InlineData("Ça", 'C')]
    [InlineData("Ångström", 'A')]
    [InlineData("å", 'A')]
    [InlineData("Škoda", 'S')]
    [InlineData("Žižek", 'Z')]
    [InlineData("Řek", 'R')]
    [InlineData("Æther", 'A')]   // Æ collates as A + E
    [InlineData("æ", 'A')]
    [InlineData("ß", 'S')]       // ß collates as ss
    [InlineData("Øresund", 'O')]
    [InlineData("ø", 'O')]
    [InlineData("Łódź", 'L')]
    [InlineData("ł", 'L')]
    [InlineData("Þór", 'T')]     // Þ collates as th
    [InlineData("þ", 'T')]
    [InlineData("Ð", 'D')]
    [InlineData("ð", 'D')]
    [InlineData("Œuvre", 'O')]
    [InlineData("İstanbul", 'I')]
    [InlineData("ılık", 'I')]
    [InlineData("Ğ", 'G')]
    [InlineData("Ş", 'S')]
    [InlineData("Ţ", 'T')]
    [InlineData("Ǆ", 'D')]
    [InlineData("ǅ", 'D')]
    [InlineData("ǆ", 'D')]
    public void AccentedLatin_FollowsTheZhCnCollationRegion(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    // ---------------------------------------------------------------------------------------------
    // Leading combining marks are skipped; marks-only names are '#'
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("\u0301abc", 'A')]
    [InlineData("\u0301\u0302A", 'A')]
    [InlineData("\u0301A", 'A')]
    [InlineData("a\u0301", 'A')]
    [InlineData("\u0301中", 'Z')]
    [InlineData("\u0301", '#')]
    [InlineData("\u0301\u0302", '#')]
    public void LeadingCombiningMarks_AreSkipped_MarksOnlyIsHash(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    // ---------------------------------------------------------------------------------------------
    // Emoji, non-Latin scripts and symbols outside the Latin / Han regions
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("🚀launch", '#')]
    [InlineData("🚀", '#')]
    [InlineData("🚀A", '#')]
    [InlineData("😀abc", '#')]
    [InlineData("🎉", '#')]
    [InlineData("🐟file", '#')]
    public void Emoji_MapToHash(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    [Theory]
    [InlineData("Привет", '#')]
    [InlineData("Ж", '#')]
    [InlineData("я", '#')]
    [InlineData("α", '#')]        // U+03B1 is the upper edge of the Latin region, not a letter
    [InlineData("β", '#')]
    [InlineData("Ω", '#')]
    [InlineData("あ", '#')]
    [InlineData("ア", '#')]
    [InlineData("한", '#')]
    [InlineData("ㄱ", '#')]
    [InlineData("ع", '#')]
    [InlineData("א", '#')]
    [InlineData("अ", '#')]
    [InlineData("ก", '#')]
    [InlineData("€", '#')]
    [InlineData("£", '#')]
    [InlineData("¥", '#')]
    [InlineData("©", '#')]
    [InlineData("®", '#')]
    [InlineData("→", '#')]
    [InlineData("★", '#')]
    [InlineData("①", '#')]
    [InlineData("⑴", '#')]
    [InlineData("𝐀", '#')]
    [InlineData("𝐚", '#')]
    public void NonLatinScriptsAndSymbolsOutsideRegions_MapToHash(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    // ---------------------------------------------------------------------------------------------
    // Rune overload: agrees with the string overload for single-rune names
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("a", 'A')]
    [InlineData("Z", 'Z')]
    [InlineData("z", 'Z')]
    [InlineData("É", 'E')]
    [InlineData("Ａ", 'A')]
    [InlineData("中", 'Z')]
    [InlineData("文", 'W')]
    [InlineData("🚀", '#')]
    [InlineData("α", '#')]
    [InlineData("Ж", '#')]
    [InlineData("\u0301", '#')]
    [InlineData("0", '#')]
    public void RuneOverload_MatchesSingleRuneNames(string runeText, char expected)
    {
        Rune rune = runeText.EnumerateRunes().Single();
        Assert.Equal(expected, InitialClassifier.GetInitial(rune));
        // A single-rune name has no leading marks to skip, so both overloads must agree.
        Assert.Equal(InitialClassifier.GetInitial(rune), InitialClassifier.GetInitial(runeText));
    }

    [Fact]
    public void RuneOverload_CjkExtensionRunes_AreRoutedToTheHanRegion()
    {
        foreach (string runeText in new[] { "㐀", "㑇", "𠀀", "𠀁", "𰀀", "𠮷", "々", "〇" })
        {
            Rune rune = runeText.EnumerateRunes().Single();
            char result = InitialClassifier.GetInitial(rune);
            Assert.InRange(result, 'A', 'Z');
            Assert.Equal(result, InitialClassifier.GetInitial(runeText));
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Chinese: the real fixture names plus the single-character list from the product spec
    // ---------------------------------------------------------------------------------------------

    [Theory]
    // Fixture file names (research/fixture-order.json Chinese block)
    [InlineData("报告", 'B')]
    [InlineData("测试数据", 'C')]
    [InlineData("朝阳", 'C')]
    [InlineData("发票", 'F')]
    [InlineData("会议纪要", 'H')]
    [InlineData("简历", 'J')]
    [InlineData("客户名单", 'K')]
    [InlineData("论文", 'L')]
    [InlineData("年度总结", 'N')]
    [InlineData("苹果", 'P')]
    [InlineData("清单", 'Q')]
    [InlineData("日语", 'R')]
    [InlineData("厦门", 'S')]
    [InlineData("图片", 'T')]
    [InlineData("文档", 'W')]
    [InlineData("项目计划", 'X')]
    [InlineData("音乐", 'Y')]
    [InlineData("长度", 'Z')]
    [InlineData("照片", 'Z')]
    [InlineData("重庆", 'Z')]
    [InlineData("资料", 'Z')]
    [InlineData("中文", 'Z')]
    // Single characters from the product spec
    [InlineData("阿", 'A')]
    [InlineData("八", 'B')]
    [InlineData("测", 'C')]
    [InlineData("发", 'F')]
    [InlineData("哈", 'H')]
    [InlineData("接", 'J')]
    [InlineData("客", 'K')]
    [InlineData("论", 'L')]
    [InlineData("年", 'N')]
    [InlineData("苹", 'P')]
    [InlineData("清", 'Q')]
    [InlineData("日", 'R')]
    [InlineData("厦", 'S')]
    [InlineData("图", 'T')]
    [InlineData("文", 'W')]
    [InlineData("项", 'X')]
    [InlineData("音", 'Y')]
    [InlineData("长", 'Z')]
    [InlineData("照", 'Z')]
    [InlineData("重", 'Z')]
    [InlineData("资", 'Z')]
    // Other fixture Chinese names (not in the short list, but in the view)
    [InlineData("日程表", 'R')]
    [InlineData("日记", 'R')]
    [InlineData("日本語", 'R')]
    [InlineData("银行", 'Y')]
    [InlineData("预算", 'Y')]
    public void Chinese_Names_MapToPinyinInitials(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    // ---------------------------------------------------------------------------------------------
    // The 23 zh-CN collation boundaries, one per Han letter
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("吖", 'A')]
    [InlineData("八", 'B')]
    [InlineData("攃", 'C')]
    [InlineData("咑", 'D')]
    [InlineData("妸", 'E')]
    [InlineData("发", 'F')]
    [InlineData("旮", 'G')]
    [InlineData("哈", 'H')]
    [InlineData("丌", 'J')]
    [InlineData("咔", 'K')]
    [InlineData("垃", 'L')]
    [InlineData("呒", 'M')]
    [InlineData("拏", 'N')]
    [InlineData("噢", 'O')]
    [InlineData("帊", 'P')]
    [InlineData("七", 'Q')]
    [InlineData("冄", 'R')]
    [InlineData("仨", 'S')]
    [InlineData("他", 'T')]
    [InlineData("屲", 'W')]
    [InlineData("夕", 'X')]
    [InlineData("丫", 'Y')]
    [InlineData("帀", 'Z')]
    public void HanBoundaryCharacters_MapToTheirBoundaryLetter(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    [Fact]
    public void HanBoundaryCharacters_CoverExactlyTheHanLetters_InOrder()
    {
        // HanLetters is the contract for which pinyin initials exist; each boundary is the first
        // Han character that sorts under that letter. Verify the boundary set maps 1:1 and in order.
        string boundaries = "吖八攃咑妸发旮哈丌咔垃呒拏噢帊七冄仨他屲夕丫帀";
        Assert.Equal(InitialClassifier.HanLetters.Length, boundaries.Length);
        for (int i = 0; i < boundaries.Length; i++)
            Assert.Equal(InitialClassifier.HanLetters[i], InitialClassifier.GetInitial(boundaries[i].ToString()));
    }

    // ---------------------------------------------------------------------------------------------
    // Pinyin region membership: common syllables just inside each boundary (and either side of it)
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("啊", 'A')]   // A region, just before 八
    [InlineData("阿", 'A')]
    [InlineData("锕", 'A')]
    [InlineData("叭", 'B')]
    [InlineData("吧", 'B')]
    [InlineData("把", 'B')]
    [InlineData("巴", 'B')]
    [InlineData("擦", 'C')]
    [InlineData("才", 'C')]
    [InlineData("打", 'D')]
    [InlineData("大", 'D')]
    [InlineData("额", 'E')]
    [InlineData("饿", 'E')]
    [InlineData("法", 'F')]
    [InlineData("嘎", 'G')]
    [InlineData("喝", 'H')]
    [InlineData("鸡", 'J')]
    [InlineData("机", 'J')]
    [InlineData("家", 'J')]
    [InlineData("卡", 'K')]
    [InlineData("开", 'K')]
    [InlineData("拉", 'L')]
    [InlineData("来", 'L')]
    [InlineData("妈", 'M')]
    [InlineData("拿", 'N')]
    [InlineData("哦", 'O')]
    [InlineData("欧", 'O')]
    [InlineData("趴", 'P')]
    [InlineData("怕", 'P')]
    [InlineData("期", 'Q')]
    [InlineData("然", 'R')]
    [InlineData("撒", 'S')]
    [InlineData("他", 'T')]
    [InlineData("挖", 'W')]
    [InlineData("哇", 'W')]
    [InlineData("西", 'X')]
    [InlineData("压", 'Y')]
    [InlineData("杂", 'Z')]
    [InlineData("匝", 'Z')]
    [InlineData("最", 'Z')]
    [InlineData("昨", 'Z')]
    [InlineData("做", 'Z')]
    [InlineData("座", 'Z')]
    public void HanRegion_Syllables_StayInsideTheirLetterRegion(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    [Theory]
    [InlineData("长", 'Z')]      // cháng / zhǎng sorts under Z in zh-CN
    [InlineData("重", 'Z')]      // chóng / zhòng sorts under Z
    [InlineData("厦", 'S')]      // xià / shà sorts under S
    [InlineData("朝", 'C')]      // cháo / zhāo sorts under C
    [InlineData("乐", 'L')]      // lè / yuè sorts under L
    [InlineData("行", 'X')]      // xíng / háng sorts under X
    [InlineData("银", 'Y')]      // yín: Y region (not H for 行)
    [InlineData("银行", 'Y')]
    [InlineData("音乐", 'Y')]
    [InlineData("快乐", 'K')]
    [InlineData("长大", 'Z')]
    [InlineData("成长", 'C')]
    [InlineData("行业", 'X')]
    [InlineData("行走", 'X')]
    [InlineData("重复", 'Z')]
    [InlineData("重要", 'Z')]
    [InlineData("重庆", 'Z')]
    [InlineData("长沙", 'Z')]
    [InlineData("厦门", 'S')]
    [InlineData("朝阳", 'C')]
    public void Chinese_DuoyinAndCompounds_FollowTheWindowsSortOrder(string name, char expected)
        => Assert.Equal(expected, InitialClassifier.GetInitial(name));

    // ---------------------------------------------------------------------------------------------
    // Extension ideographs: CJK-like code points are routed to the pinyin region (never '#')
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void CjkExtensionIdeographs_AreInTheHanRegion_NotHash()
    {
        // Ext A, Ext B, Ext G, iteration mark, ideographic zero: all classify as a pinyin initial.
        foreach (string name in new[] { "㐀", "㑇", "𠀀", "𠀁", "𪜀", "𰀀", "𰀁", "𰻝", "𠮷", "々", "〇" })
        {
            char result = InitialClassifier.GetInitial(name);
            Assert.True(result >= 'A' && result <= 'Z', $"GetInitial(\"{name}\") = '{result}', expected A..Z");
        }

        // A supplementary ideograph at the start decides the initial; the rest of the name is ignored.
        Assert.Equal(InitialClassifier.GetInitial("𠮷"), InitialClassifier.GetInitial("𠮷野家"));
    }

    // ---------------------------------------------------------------------------------------------
    // Backend-specific quirks: non-ASCII symbols and odd Han code points that the collation region
    // places inside the Latin / Han range. These are asserted for the logical fallback (the default
    // backend on this machine); under NLS the region can legitimately differ.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void LogicalBackend_NonAsciiSymbolsAndQuirkyHan_FollowTheCollationRegion()
    {
        if (InitialClassifier.ActiveComparer != "logical") return;

        (string Name, char Expected)[] cases =
        {
            // Symbols that collate inside the Latin region: they follow the region, not '#'.
            ("™", 'T'),
            ("℡", 'T'),
            ("ﬁ", 'F'),
            ("ﬂ", 'F'),
            ("ﬀ", 'F'),
            ("Ⓐ", 'A'),
            ("ⓐ", 'A'),
            ("Ɂ", 'Z'),
            ("ɐ", 'A'),
            ("ə", 'E'),
            // Han-adjacent code points: some sort before 吖 (→ '#'), some inside the Han block.
            ("⺀", '#'),
            ("⺁", '#'),
            ("〆", '#'),
            ("Ⅳ", '#'),
            ("ⅳ", '#'),
            ("〇", 'L'),
            ("々", 'Z'),
            ("㐀", 'Q'),
            ("㑇", 'Z'),
            ("𠀀", 'H'),
            ("𠀁", 'Q'),
            ("𰻝", 'B'),
            ("𠮷", 'Z'),
            // Colloquial syllables and a name whose pronunciation is not its first reading.
            ("嗯", 'N'),
            ("呣", 'M'),
            ("唔", 'W'),
            ("腌", 'Y'),
        };

        foreach (var (name, expected) in cases)
        {
            char actual = InitialClassifier.GetInitial(name);
            Assert.True(expected == actual, $"GetInitial(\"{name}\"): expected '{expected}', actual '{actual}'");
        }
    }
}
