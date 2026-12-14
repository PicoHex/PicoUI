namespace PicoMermaid.Tests;

/// <summary>
/// The hard gate for the one-pass rewrite (P4): the current renderer must return
/// exactly what <see cref="OldRenderer"/> returned — same rows in the same order,
/// same width, same warnings in the same order — for every corpus case at every
/// width, and the width helpers must agree with the old ones code point by code
/// point.
/// </summary>
public sealed class Equivalence_OldRenderer
{
    [Test]
    public async Task EveryCorpusCase_RendersIdenticallyToTheOldRenderer()
    {
        var cases = 0;
        var mismatches = 0;
        foreach (var (name, source) in EquivalenceCorpus.Cases)
        {
            foreach (var width in EquivalenceCorpus.Widths)
            {
                cases++;
                var expected = OldRenderer.Render(source, width);
                var actual = Mermaid.Render(source, width);
                var detail = Difference(name, width, expected, actual);
                if (detail.Length == 0)
                    continue;
                mismatches++;
                Console.WriteLine(detail);
            }
        }

        await Assert
            .That(cases)
            .IsEqualTo(EquivalenceCorpus.Cases.Length * EquivalenceCorpus.Widths.Length);
        await Assert.That(mismatches).IsEqualTo(0);
    }

    /// <summary>
    /// One code point at a time over the whole Unicode range, through the same
    /// single-rune string: the ASCII/Latin early exit, the wide and combining
    /// range chains and the ill-formed surrogate fallback (U+FFFD) must all
    /// answer what the pre-rewrite implementation answered.
    /// </summary>
    [Test]
    public async Task DisplayWidthOf_MatchesTheOldImplementationForEveryCodePoint()
    {
        var mismatches = 0;
        for (var codePoint = 0; codePoint <= 0x10FFFF; codePoint++)
        {
            var text = SingleCodePoint(codePoint);
            var expected = OldWidth.Of(text);
            var actual = DisplayWidth.Of(text);
            if (expected == actual)
                continue;
            mismatches++;
            if (mismatches <= 20)
                Console.WriteLine($"U+{codePoint:X4}: old {expected}, new {actual}");
        }
        await Assert.That(mismatches).IsEqualTo(0);
    }

    [Test]
    public async Task DisplayWidthTruncate_MatchesTheOldImplementationForEveryCodePoint()
    {
        var mismatches = 0;
        foreach (var max in new[] { 0, 1, 2, 3 })
        {
            for (var codePoint = 0; codePoint <= 0x10FFFF; codePoint++)
            {
                var text = SingleCodePoint(codePoint);
                var expected = OldWidth.Truncate(text, max);
                var actual = DisplayWidth.Truncate(text, max);
                if (string.Equals(expected, actual, StringComparison.Ordinal))
                    continue;
                mismatches++;
                if (mismatches <= 20)
                    Console.WriteLine(
                        $"U+{codePoint:X4} max {max}: old '{expected}', new '{actual}'"
                    );
            }
        }
        await Assert.That(mismatches).IsEqualTo(0);
    }

    /// <summary>Multi-rune strings: the fast path and the rune path interleaved.</summary>
    [Test]
    public async Task DisplayWidth_MatchesTheOldImplementationOnMixedText()
    {
        string[] texts =
        [
            "",
            "A --> B",
            "[A] ──▶ [B]",
            "开始 --> 结束",
            "e\u0301",
            "e\u0301\u0301\u0301",
            "😀😀😀",
            "a\u200bb\ufeffc",
            "👨‍👩‍👧‍👦",
            "🇨🇳",
            "\ud83d",
            "\ud83d\ud83d",
            "\udc00\ud800",
            "ＡＢＣ１２３",
            "ｱｲｳ",
            "한글 테스트",
            "─▶",
            "A\ud83d開始\udc00B",
        ];

        var mismatches = 0;
        foreach (var text in texts)
        {
            var expected = OldWidth.Of(text);
            var actual = DisplayWidth.Of(text);
            if (expected != actual)
            {
                mismatches++;
                Console.WriteLine($"Of '{text}': old {expected}, new {actual}");
            }
            for (var max = -1; max <= 12; max++)
            {
                var oldRune = OldWidth.Truncate(text, max);
                var newRune = DisplayWidth.Truncate(text, max);
                if (string.Equals(oldRune, newRune, StringComparison.Ordinal))
                    continue;
                mismatches++;
                Console.WriteLine($"Truncate '{text}' at {max}: old '{oldRune}', new '{newRune}'");
            }
        }
        await Assert.That(mismatches).IsEqualTo(0);
    }

    /// <summary>
    /// The invariant the one-pass writer relies on instead of re-measuring rows:
    /// the reported width is the widest row, and no row is wider than asked for.
    /// </summary>
    [Test]
    public async Task WidthIsTheWidestRow_AndNoRowExceedsTheLimit()
    {
        var failures = 0;
        foreach (var (name, source) in EquivalenceCorpus.Cases)
        {
            foreach (var limit in EquivalenceCorpus.Widths)
            {
                var art = Mermaid.Render(source, limit);
                var widest = 0;
                foreach (var row in art.Rows)
                {
                    var columns = Columns(row);
                    if (columns > widest)
                        widest = columns;
                    if (columns <= limit)
                        continue;
                    failures++;
                    Console.WriteLine($"{name} @ {limit}: row '{row}' is {columns} columns");
                }
                if (art.Width == widest)
                    continue;
                failures++;
                Console.WriteLine(
                    $"{name} @ {limit}: Width {art.Width} but widest row is {widest}"
                );
            }
        }
        await Assert.That(failures).IsEqualTo(0);
    }

    private static string SingleCodePoint(int codePoint) =>
        codePoint < 0x10000 ? new string((char)codePoint, 1) : char.ConvertFromUtf32(codePoint);

    /// <summary>Independent column count: wide runes (CJK/fullwidth/emoji) take 2.</summary>
    private static int Columns(string s)
    {
        var width = 0;
        foreach (var rune in s.EnumerateRunes())
            width +=
                IsWide(rune.Value) ? 2
                : IsZeroWidth(rune.Value) ? 0
                : 1;
        return width;
    }

    private static bool IsZeroWidth(int c) =>
        c
            is >= 0x0300
                and <= 0x036f
                or >= 0x1ab0
                and <= 0x1aff
                or >= 0x20d0
                and <= 0x20ff
                or >= 0xfe20
                and <= 0xfe2f
        || c is 0x200B or 0x200C or 0x200D or 0x200E or 0x200F or 0x2060 or 0xFEFF
        || c is >= 0xFE00 and <= 0xFE0F
        || c is >= 0xE0100 and <= 0xE01EF;

    private static bool IsWide(int c) =>
        c
            is >= 0x1100
                and <= 0x115f
                or >= 0x2e80
                and <= 0x303e
                or >= 0x3041
                and <= 0x33ff
                or >= 0x3400
                and <= 0x4dbf
                or >= 0x4e00
                and <= 0x9fff
                or >= 0xa000
                and <= 0xa4cf
                or >= 0xac00
                and <= 0xd7a3
                or >= 0xf900
                and <= 0xfaff
                or >= 0xfe30
                and <= 0xfe4f
                or >= 0xff00
                and <= 0xff60
                or >= 0xffe0
                and <= 0xffe6
                or >= 0x1f300
                and <= 0x1faff
                or >= 0x20000
                and <= 0x3fffd;

    private static string Difference(string name, int width, OldArt expected, MermaidArt actual)
    {
        if (expected.Width != actual.Width)
            return $"{name} @ {width}: width {expected.Width} -> {actual.Width}";
        if (expected.Rows.Length != actual.Rows.Length)
            return $"{name} @ {width}: rows {expected.Rows.Length} -> {actual.Rows.Length}";
        for (var i = 0; i < expected.Rows.Length; i++)
        {
            if (!string.Equals(expected.Rows[i], actual.Rows[i], StringComparison.Ordinal))
                return $"{name} @ {width}: row {i} '{expected.Rows[i]}' -> '{actual.Rows[i]}'";
        }
        if (expected.Warnings.Count != actual.Warnings.Count)
            return $"{name} @ {width}: warnings {expected.Warnings.Count} -> {actual.Warnings.Count}";
        for (var i = 0; i < expected.Warnings.Count; i++)
        {
            if (!string.Equals(expected.Warnings[i], actual.Warnings[i], StringComparison.Ordinal))
                return $"{name} @ {width}: warning {i} '{expected.Warnings[i]}' -> '{actual.Warnings[i]}'";
        }
        return "";
    }
}
