using System.Runtime.CompilerServices;

namespace PicoTui.Tests.Input;

/// <summary>
/// The width tables were reordered for speed, not for behaviour: every code
/// point must answer exactly what the old range chains answered. These tests
/// pin that by walking all 1,112,064 scalar values (U+0000..U+10FFFF minus the
/// surrogate block) and by replaying seeded random strings — ASCII, CJK, emoji,
/// combining marks, ZWJ, variation selectors and lone surrogates — through the
/// four string entry points, comparing against a verbatim copy of the previous
/// implementation kept below.
/// </summary>
public sealed class WidthTableEquivalenceTests
{
    private const int SurrogateFirst = 0xD800;
    private const int SurrogateLast = 0xDFFF;
    private const int MaxCodePoint = 0x10FFFF;
    private const int Seed = 20261210;

    [Test]
    public async Task EveryScalar_AnswersLikeTheOldWideChain()
    {
        var (disagreements, detail) = Sweep(WidthTable.IsWide, RefIsWide);

        await Assert.That(Report("IsWide", disagreements, detail)).IsEqualTo("");
        await Assert.That(disagreements).IsEqualTo(0);
    }

    [Test]
    public async Task EveryScalar_AnswersLikeTheOldCombiningChain()
    {
        var (disagreements, detail) = Sweep(WidthTable.IsCombining, RefIsCombining);

        await Assert.That(Report("IsCombining", disagreements, detail)).IsEqualTo("");
        await Assert.That(disagreements).IsEqualTo(0);
    }

    [Test]
    public async Task EveryScalar_AnswersLikeTheOldZeroWidthTable()
    {
        var (disagreements, detail) = Sweep(WidthTable.IsZeroWidth, RefIsZeroWidth);

        await Assert.That(Report("IsZeroWidth", disagreements, detail)).IsEqualTo("");
        await Assert.That(disagreements).IsEqualTo(0);
    }

    /// <summary>
    /// <c>RuneColumns</c> is private, and it is not observable on its own: a
    /// one-rune string's width *is* its column count, so <c>VisibleWidth</c> of
    /// <c>char.ConvertFromUtf32(cp)</c> observes exactly that function for every
    /// scalar value.
    /// </summary>
    [Test]
    public async Task EveryScalar_AnswersLikeTheOldColumnCount()
    {
        var mismatches = 0;
        var detail = new StringBuilder();
        foreach (var cp in ScalarValues())
        {
            var actual = WidthTable.VisibleWidth(char.ConvertFromUtf32(cp));
            var expected = RefRuneColumns(cp);
            if (actual == expected)
                continue;
            mismatches++;
            if (detail.Length < 400)
                detail.Append($"U+{cp:X4} got={actual} want={expected}; ");
        }

        await Assert.That(Report("RuneColumns", mismatches, detail)).IsEqualTo("");
        await Assert.That(mismatches).IsEqualTo(0);
    }

    [Test]
    public async Task EveryScalar_AnswersLikeTheOldColumnCountThroughTheCharOverload()
    {
        var mismatches = 0;
        var detail = new StringBuilder();
        // the char overload takes UTF-16 code units: lone surrogates included
        for (var unit = 0; unit <= 0xFFFF; unit++)
        {
            var c = (char)unit;
            var actual = WidthTable.VisibleWidth(c);
            var expected = RefVisibleWidth(c.ToString());
            if (actual == expected)
                continue;
            mismatches++;
            if (detail.Length < 400)
                detail.Append($"U+{unit:X4} got={actual} want={expected}; ");
        }

        await Assert.That(Report("VisibleWidth(char)", mismatches, detail)).IsEqualTo("");
        await Assert.That(mismatches).IsEqualTo(0);
    }

    [Test]
    public async Task RandomStrings_AnswerLikeTheOldImplementation()
    {
        var strings = RandomStrings(2000, Seed);
        var differing = 0;
        var detail = new StringBuilder();
        foreach (var s in strings)
        {
            var differences = Differences(s);
            if (differences.Length == 0)
                continue;
            differing++;
            if (detail.Length < 600)
                detail.Append($"\"{Escape(s)}\" -> {differences}; ");
        }

        await Assert.That(Report($"{strings.Length} random strings", differing, detail)).IsEqualTo("");
        await Assert.That(differing).IsEqualTo(0);
    }

    /// <summary>
    /// Guard, not a benchmark: a single ASCII character must answer without
    /// touching the heap. The fast path is a span scan, so it may not reintroduce
    /// the intermediate string the slow path never had either.
    /// </summary>
    [Test]
    public async Task AsciiVisibleWidth_DoesNotAllocate()
    {
        _ = WidthTable.VisibleWidth("x"); // move JIT work out of the window
        var before = GC.GetAllocatedBytesForCurrentThread();
        var width = WidthTable.VisibleWidth("x");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(width).IsEqualTo(1);
        await Assert.That(allocated).IsEqualTo(0);
    }

    /// <summary>
    /// Shape guard, not a benchmark: the defect here was that the ASCII case
    /// walked the wide-rune chain twice per character (~20 comparisons) and came
    /// out ~2.2x slower per code unit than CJK — the only measurement in this
    /// repository that says "the fast path is gone". The one-compare path sits an
    /// order of magnitude under the threshold, so a noisy box cannot flip it;
    /// best-of-three strips scheduler jitter.
    /// </summary>
    [Test]
    public async Task AsciiPath_IsNotSlowerPerCodeUnitThanTheTablePath()
    {
        var ascii = new string('a', 100_000);
        var cjk = new string('中', 100_000);
        _ = WidthTable.VisibleWidth(ascii); // JIT before the window
        _ = WidthTable.VisibleWidth(cjk);

        var asciiNs = BestOf(3, () => WidthTable.VisibleWidth(ascii));
        var cjkNs = BestOf(3, () => WidthTable.VisibleWidth(cjk));
        var ratio = asciiNs / cjkNs;

        await Assert.That(ratio).IsLessThanOrEqualTo(1.0);
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private static (int Disagreements, StringBuilder Detail) Sweep(Func<int, bool> actual, Func<int, bool> expected)
    {
        var disagreements = 0;
        var detail = new StringBuilder();
        foreach (var cp in ScalarValues())
        {
            var got = actual(cp);
            var want = expected(cp);
            if (got == want)
                continue;
            disagreements++;
            if (detail.Length < 400)
                detail.Append($"U+{cp:X4} got={got} want={want}; ");
        }
        return (disagreements, detail);
    }

    /// <summary>Every scalar value: the surrogate block is not a code point.</summary>
    private static IEnumerable<int> ScalarValues()
    {
        for (var cp = 0; cp <= MaxCodePoint; cp++)
        {
            if (cp is >= SurrogateFirst and <= SurrogateLast)
                continue;
            yield return cp;
        }
    }

    private static string Report(string subject, int mismatches, StringBuilder detail) =>
        mismatches == 0 ? "" : $"{subject}: {mismatches} answer(s) changed: {detail}";

    /// <summary>Compares all four string entry points with the old implementation.</summary>
    private static string Differences(string s)
    {
        var sb = new StringBuilder();
        if (WidthTable.VisibleWidth(s) != RefVisibleWidth(s))
            sb.Append($"width {WidthTable.VisibleWidth(s)}!={RefVisibleWidth(s)} ");
        foreach (var max in new[] { 0, 1, 2, 3, 4, 5, 6, 8, 13, 80 })
        {
            var truncated = WidthTable.TruncateToWidth(s, max);
            var refTruncated = RefTruncateToWidth(s, max);
            if (truncated != refTruncated)
                sb.Append($"truncate({max}) \"{Escape(truncated)}\"!=\"{Escape(refTruncated)}\" ");
            var tail = WidthTable.TailToWidth(s, max);
            var refTail = RefTailToWidth(s, max);
            if (tail != refTail)
                sb.Append($"tail({max}) \"{Escape(tail)}\"!=\"{Escape(refTail)}\" ");
            if (!WidthTable.WrapToWidth(s, max).SequenceEqual(RefWrapToWidth(s, max)))
                sb.Append($"wrap({max}) ");
        }
        return sb.ToString();
    }

    private static double BestOf(int repetitions, Func<int> body)
    {
        var best = double.MaxValue;
        for (var r = 0; r < repetitions; r++)
        {
            var started = Stopwatch.GetTimestamp();
            _ = body();
            var ns = (Stopwatch.GetTimestamp() - started) * 1e9 / Stopwatch.Frequency;
            best = Math.Min(best, ns);
        }
        return best;
    }

    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is < ' ' or > '~')
                sb.Append($"\\u{(int)c:x4}");
            else
                sb.Append(c);
        }
        return sb.ToString();
    }

    // ── the strings the random generator draws from ─────────────────────────
    // Fixed edge cases first (the sequences the tables exist for), then a
    // seeded mix so every run covers the same 2000 strings.
    private static readonly string[] FixedCases =
    [
        "", "abc", "中文abc", "👨\u200d👩\u200d👧", "😀\uFE0F", "\uFE0F", "a\u0300",
        "\u0300", "e\u0301\u0302", "🇨🇳", "\uD800", "\uDC00x", "x\uDC00",
        "\u200B\u200C\u200D\u200E\u200F\u2060\uFEFF", "\uE0100\uE01EF", "\uFFFD",
        "ｦｱ", "ﾊﾋ", "ぁあ", "アカ", "ㇰ", "한글", "私", "中", "🎉", "\u303F", "\uFF61",
    ];

    private static string[] RandomStrings(int count, int seed)
    {
        var rng = new Random(seed);
        var scalars = InterestingScalars();
        char[] lone = ['\uD800', '\uDBFF', '\uDC00', '\uDFFF'];
        var strings = new string[count + FixedCases.Length];
        FixedCases.CopyTo(strings, 0);
        for (var n = 0; n < count; n++)
        {
            var sb = new StringBuilder();
            var length = rng.Next(0, 40);
            for (var i = 0; i < length; i++)
            {
                var pick = rng.Next(10);
                if (pick == 0)
                    sb.Append(lone[rng.Next(lone.Length)]);
                else if (pick <= 4)
                    sb.Append((char)rng.Next(0x20, 0x7f));
                else
                    sb.Append(char.ConvertFromUtf32(scalars[rng.Next(scalars.Length)]));
            }
            strings[FixedCases.Length + n] = sb.ToString();
        }
        return strings;
    }

    /// <summary>Every range edge in the three tables, one code point either side, plus ASCII.</summary>
    private static int[] InterestingScalars()
    {
        int[] edges =
        [
            0x0300, 0x036f, 0x1ab0, 0x1aff, 0x20d0, 0x20ff, 0xfe20, 0xfe2f,
            0x1100, 0x115f, 0x2e80, 0x303e, 0x3041, 0x33ff, 0x3400, 0x4dbf,
            0x4e00, 0x9fff, 0xa000, 0xa4cf, 0xac00, 0xd7a3, 0xf900, 0xfaff,
            0xfe30, 0xfe4f, 0xff00, 0xff60, 0xffe0, 0xffe6, 0x1f300, 0x1faff,
            0x20000, 0x3fffd, 0x200b, 0x200c, 0x200d, 0x200e, 0x200f, 0x2060,
            0xfeff, 0xfe00, 0xfe0f, 0xe0100, 0xe01ef, 0x10ffff,
        ];
        var set = new List<int>(edges.Length * 3 + 0x60);
        for (var c = 0x20; c <= 0x7e; c++)
            set.Add(c);
        set.Add(0x00);
        set.Add(0x09);
        set.Add(0x0A);
        foreach (var edge in edges)
        {
            Add(edge - 1);
            Add(edge);
            Add(edge + 1);
        }
        return [.. set];

        void Add(int cp)
        {
            if (cp is >= 0 and <= MaxCodePoint and not (>= SurrogateFirst and <= SurrogateLast))
                set.Add(cp);
        }
    }

    // ── the previous implementation, copied verbatim ────────────────────────
    // Reference by definition: this is the code before the ASCII early-out, and
    // the only thing that decides whether the new tables still answer the same.

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool RefIsWide(int c) =>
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool RefIsCombining(int c) =>
        c
            is >= 0x0300
                and <= 0x036f
                or >= 0x1ab0
                and <= 0x1aff
                or >= 0x20d0
                and <= 0x20ff
                or >= 0xfe20
                and <= 0xfe2f;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool RefIsZeroWidth(int c) =>
        RefIsCombining(c)
        || c is 0x200B or 0x200C or 0x200D or 0x200E or 0x200F or 0x2060 or 0xFEFF
        || c is >= 0xFE00 and <= 0xFE0F
        || c is >= 0xE0100 and <= 0xE01EF;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RefRuneColumns(int rune) =>
        RefIsZeroWidth(rune) ? 0
        : RefIsWide(rune) ? 2
        : 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RefVisibleWidth(string s)
    {
        var w = 0;
        foreach (var r in s.EnumerateRunes())
        {
            if (RefIsZeroWidth(r.Value))
                continue;
            w += RefIsWide(r.Value) ? 2 : 1;
        }
        return w;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string RefTruncateToWidth(string s, int max)
    {
        if (max <= 0)
            return "";
        var sb = new StringBuilder();
        var w = 0;
        foreach (var r in s.EnumerateRunes())
        {
            if (RefIsZeroWidth(r.Value))
                continue;
            var cw = RefRuneColumns(r.Value);
            if (w + cw > max)
                break;
            sb.Append(r);
            w += cw;
        }
        return sb.ToString();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string RefTailToWidth(string s, int max)
    {
        if (max <= 0)
            return "";
        var runes = s.EnumerateRunes().ToArray();
        var width = 0;
        var start = runes.Length;
        for (var i = runes.Length - 1; i >= 0; i--)
        {
            var cw = RefRuneColumns(runes[i].Value);
            if (width + cw > max)
                break;
            width += cw;
            start = i;
        }
        while (start < runes.Length && RefIsZeroWidth(runes[start].Value))
            start++;
        var sb = new StringBuilder();
        for (var i = start; i < runes.Length; i++)
            sb.Append(runes[i]);
        return sb.ToString();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string[] RefWrapToWidth(string s, int max)
    {
        if (max <= 0)
            return [];
        if (s.Length == 0)
            return [""];
        var lines = new List<string>();
        var sb = new StringBuilder();
        var w = 0;
        foreach (var r in s.EnumerateRunes())
        {
            if (RefIsZeroWidth(r.Value))
            {
                sb.Append(r);
                continue;
            }
            var cw = RefRuneColumns(r.Value);
            if (w + cw > max && sb.Length > 0)
            {
                lines.Add(sb.ToString());
                sb.Clear();
                w = 0;
            }
            sb.Append(r);
            w += cw;
        }
        lines.Add(sb.ToString());
        return [.. lines];
    }
}
