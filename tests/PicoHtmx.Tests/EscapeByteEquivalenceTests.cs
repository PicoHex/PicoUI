namespace PicoHtmx.Tests;

/// <summary>
/// Characterization guards for <see cref="H.E"/> — the HTML text escaper every element
/// and attribute renderer goes through. The escaper is being changed from a four-link
/// <c>string.Replace</c> chain to a single-pass, single-allocation writer, so this file
/// pins BOTH of the properties that change could silently break:
/// <list type="bullet">
/// <item><b>Byte equality.</b> Every expected string below is what the Replace chain
/// produced — the corpus was asserted green against that implementation BEFORE the
/// rewrite. Exactly four characters may be escaped (<c>&amp;</c> <c>&lt;</c> <c>&gt;</c>
/// <c>"</c>); an apostrophe, a backtick, an <c>=</c> and every non-ASCII character must
/// survive untouched, and pre-encoded text must be escaped again (no double-decode).</item>
/// <item><b>Allocation.</b> Text with nothing to escape must come back as the CALLER'S
/// OWN instance with zero bytes allocated — that fast path is why the escaper is cheap on
/// the common "plain text" node. Text that does need escaping must cost at most the one
/// result string (plus the string header), not the several intermediate copies the
/// Replace chain produced.</item>
/// </list>
/// </summary>
public sealed class EscapeByteEquivalenceTests
{
    /// <summary>
    /// The corpus, one row per case. Long rows are written as a repetition of a literal
    /// pattern so the expectation stays readable, and it is still the exact byte string
    /// the Replace chain emitted.
    /// </summary>
    public static IEnumerable<(string? Input, string Expected)> Corpus()
    {
        // ── nothing to escape ────────────────────────────────────────────────
        yield return (null, "");
        yield return ("", "");
        yield return ("a", "a");
        yield return ("abc 123", "abc 123");
        yield return ("tab\there", "tab\there");
        yield return ("  pad  ", "  pad  ");
        yield return ("\n\r\n", "\n\r\n");

        // ── one character category at a time ─────────────────────────────────
        yield return ("&", "&amp;");
        yield return ("<", "&lt;");
        yield return (">", "&gt;");
        yield return ("\"", "&quot;");
        yield return ("'", "'");
        yield return ("&&", "&amp;&amp;");
        yield return ("<<", "&lt;&lt;");
        yield return (">>", "&gt;&gt;");
        yield return ("\"\"", "&quot;&quot;");

        // ── mixed / markup-looking text ──────────────────────────────────────
        yield return ("a&b", "a&amp;b");
        yield return ("<a>", "&lt;a&gt;");
        yield return ("a & b", "a &amp; b");
        yield return ("1 < 2 > 0", "1 &lt; 2 &gt; 0");
        yield return ("<script>alert('xss')</script>", "&lt;script&gt;alert('xss')&lt;/script&gt;");
        yield return ("<!-- comment -->", "&lt;!-- comment --&gt;");
        yield return ("]]><![CDATA[", "]]&gt;&lt;![CDATA[");
        yield return ("</textarea><b>", "&lt;/textarea&gt;&lt;b&gt;");
        yield return ("a\"b&c<d>e", "a&quot;b&amp;c&lt;d&gt;e");
        yield return ("<>&\"'", "&lt;&gt;&amp;&quot;'");
        yield return ("<>&\"", "&lt;&gt;&amp;&quot;");

        // ── pre-encoded input is escaped again, never decoded ────────────────
        yield return ("a &amp; b", "a &amp;amp; b");
        yield return ("&amp;&lt;&gt;&quot;", "&amp;amp;&amp;lt;&amp;gt;&amp;quot;");
        yield return ("&#38;", "&amp;#38;");

        // ── quotes in both flavors ───────────────────────────────────────────
        yield return ("\"quoted\" text", "&quot;quoted&quot; text");
        yield return ("Tom & Jerry said \"hello\"", "Tom &amp; Jerry said &quot;hello&quot;");
        yield return ("'single' & \"double\"", "'single' &amp; &quot;double&quot;");
        yield return ("{\"json\":\"value & more\"}", "{&quot;json&quot;:&quot;value &amp; more&quot;}");
        yield return ("http://x.test/?a=1&b=2", "http://x.test/?a=1&amp;b=2");
        yield return ("<input value=\"x\">", "&lt;input value=&quot;x&quot;&gt;");

        // ── non-ASCII, astral planes, lone surrogate, control characters ─────
        yield return ("中文 & 标点 <测试>", "中文 &amp; 标点 &lt;测试&gt;");
        yield return ("emoji 😀 & 🎉 <ok>", "emoji 😀 &amp; 🎉 &lt;ok&gt;");
        yield return ("\u00ff & 中", "\u00ff &amp; 中");
        yield return ("\uD83D\uDE00 & \uD800", "\uD83D\uDE00 &amp; \uD800");
        yield return ("\0 & \0", "\0 &amp; \0");
        yield return ("\u2028 & \u2029", "\u2028 &amp; \u2029");

        // ── a realistic 200-byte text node ───────────────────────────────────
        yield return (
            "Tom & Jerry said \"hello\" to <everyone> in the room, 2026 & beyond!",
            "Tom &amp; Jerry said &quot;hello&quot; to &lt;everyone&gt; in the room, 2026 &amp; beyond!"
        );

        // ── 1 KB of each single category (the pathological lengths) ──────────
        yield return (Repeat("a", 1024), Repeat("a", 1024));
        yield return (Repeat("&", 1024), Repeat("&amp;", 1024));
        yield return (Repeat("<", 1024), Repeat("&lt;", 1024));
        yield return (Repeat(">", 1024), Repeat("&gt;", 1024));
        yield return (Repeat("\"", 1024), Repeat("&quot;", 1024));

        // ── 1 KB patterns: alternating, 10% density, all four cycling ────────
        yield return (Repeat("a&", 512), Repeat("a&amp;", 512));
        yield return (TenPercentSpecial(1024), TenPercentSpecialExpected(1024));
        yield return (Repeat("<>&\"", 250), Repeat("&lt;&gt;&amp;&quot;", 250));

        // ── very long input, clean and dirty ─────────────────────────────────
        yield return (Repeat("x", 100_000), Repeat("x", 100_000));
        yield return (Repeat("&x", 20_000), Repeat("&amp;x", 20_000));
    }

    [Test]
    [MethodDataSource(nameof(Corpus))]
    public async Task E_IsByteIdenticalToTheReplaceChain(string? input, string expected)
    {
        await Assert.That(H.E(input)).IsEqualTo(expected);
    }

    /// <summary>
    /// Exhaustive length sweep: an off-by-one in the length computation (the whole point
    /// of the two-pass writer) only shows up at specific lengths, so every length from 0
    /// to 64 is checked against an independent reference escaper, in all four densities.
    /// </summary>
    [Test]
    [Arguments("&")]
    [Arguments("<")]
    [Arguments(">")]
    [Arguments("\"")]
    [Arguments("<>&\"")]
    [Arguments("a&b<c>d\"e")]
    public async Task E_MatchesReferenceForEveryLengthUpTo64(string pattern)
    {
        for (int length = 0; length <= 64; length++)
        {
            var sb = new StringBuilder(length);
            while (sb.Length < length)
            {
                sb.Append(pattern);
            }

            var input = sb.ToString(0, length);
            await Assert.That(H.E(input)).IsEqualTo(ReferenceEscape(input));
        }
    }

    /// <summary>
    /// Every UTF-16 code unit that is not one of the four escaped characters must survive
    /// unchanged — this is the "we escape exactly four characters, not more" assertion,
    /// swept over a 1024-unit window rather than asserted case by case.
    /// </summary>
    [Test]
    public async Task E_LeavesEveryOtherCodeUnitAlone()
    {
        var sb = new StringBuilder(1024);
        for (int c = 0; c < 1024; c++)
        {
            sb.Append((char)c);
        }

        var input = sb.ToString();

        await Assert.That(H.E(input)).IsEqualTo(ReferenceEscape(input));

        // The four escaped characters are the WHOLE set: punctuation that looks like it
        // belongs with them (an apostrophe, a backtick, an equals sign) is left alone,
        // because every rendered attribute is double-quoted.
        foreach (char c in "'`=/\\")
        {
            await Assert.That(H.E(c.ToString())).IsEqualTo(c.ToString());
        }
    }

    // ── allocation guards ────────────────────────────────────────────────

    /// <summary>
    /// The plain-text fast path: a string with nothing to escape comes back as the very
    /// same instance, for free. This is the behavioural pin for the "return raw" branch —
    /// it holds for both the Replace chain and the new writer.
    /// </summary>
    [Test]
    [Arguments(1)]
    [Arguments(200)]
    [Arguments(1024)]
    [Arguments(100_000)]
    public async Task E_PlainText_ReturnsTheSameInstanceWithNoAllocation(int length)
    {
        var input = new string('a', length);

        // Prime any one-time per-callsite work so it cannot be blamed on the measurement.
        _ = H.E(input);

        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = H.E(input);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(ReferenceEquals(result, input)).IsTrue();
        await Assert.That(allocated).IsEqualTo(0);
    }

    /// <summary>Empty input is free too: the empty string is interned, never built.</summary>
    [Test]
    public async Task E_EmptyInput_AllocatesNothing()
    {
        _ = H.E("");

        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = H.E("");
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(result).IsEqualTo("");
        await Assert.That(allocated).IsEqualTo(0);
    }

    /// <summary>
    /// Dirty input must cost ONE string. The 1 KB 10%-special input grows to 1409 chars,
    /// so a single-allocation implementation allocates just that one string
    /// (1409 chars = 2818 bytes of payload + the object header = 2840 bytes on x64).
    /// The Replace chain paid 10_152 bytes for the same call — three intermediate copies
    /// — so this bound is a real regression gate, not a tautology: it FAILS on the chain
    /// and passes on the rewrite.
    /// </summary>
    [Test]
    public async Task E_TenPercentSpecial1K_AllocatesAtMostOneResultString()
    {
        var input = TenPercentSpecial(1024);
        var expected = TenPercentSpecialExpected(1024);

        _ = H.E(input);

        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = H.E(input);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(result).IsEqualTo(expected);
        await Assert.That(result.Length).IsEqualTo(1409);
        // one 1409-char string = 2818 B payload + 22 B header = 2840 B; 2900 leaves the
        // GC a rounding margin and still fails any implementation that keeps a 2nd copy.
        await Assert.That(allocated).IsLessThanOrEqualTo(2_900);
    }

    /// <summary>All-special input allocates its one 8 KB result and nothing else.</summary>
    [Test]
    public async Task E_AllSpecial1K_AllocatesAtMostOneResultString()
    {
        var input = Repeat("<", 1024);

        _ = H.E(input);

        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = H.E(input);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(result.Length).IsEqualTo(4096);
        await Assert.That(allocated).IsLessThanOrEqualTo(8_300);
    }

    // ── helpers ──────────────────────────────────────────────────────────

    private static string Repeat(string pattern, int times)
    {
        var sb = new StringBuilder(pattern.Length * times);
        for (int i = 0; i < times; i++)
        {
            sb.Append(pattern);
        }

        return sb.ToString();
    }

    private const string SpecialCycle = "&<>\"";

    private static string TenPercentSpecial(int length)
    {
        var buffer = new char[length];
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] = i % 10 == 0 ? SpecialCycle[(i / 10) % 4] : (char)('a' + (i % 26));
        }

        return new string(buffer);
    }

    private static string TenPercentSpecialExpected(int length)
    {
        var sb = new StringBuilder(length * 2);
        for (int i = 0; i < length; i++)
        {
            if (i % 10 == 0)
            {
                sb.Append(
                    SpecialCycle[(i / 10) % 4] switch
                    {
                        '&' => "&amp;",
                        '<' => "&lt;",
                        '>' => "&gt;",
                        _ => "&quot;",
                    }
                );
            }
            else
            {
                sb.Append((char)('a' + (i % 26)));
            }
        }

        return sb.ToString();
    }

    /// <summary>An escaper written the obvious way (one append per character) — slow on
    /// purpose, and obviously correct, so it can referee the fast one.</summary>
    private static string ReferenceEscape(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            switch (c)
            {
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                case '"':
                    sb.Append("&quot;");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }
}
