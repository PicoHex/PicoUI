namespace PicoMarkdown.Tests;

/// <summary>
/// Emphasis whose content is ordinary prose used to be parsed by recursing into
/// <c>InlineParser.Parse</c>, and every such recursion allocated a
/// <see cref="System.Collections.Generic.List{T}"/> (plus its backing array) and a
/// <see cref="System.Text.StringBuilder"/> in order to produce exactly one
/// <see cref="Text"/> child — ~248 B per <c>*italic*</c> / <c>**bold**</c> /
/// <c>~~struck~~</c> pair to hold one or two bytes of content.
/// <para>
/// The shape guard below says WHAT the emphasis content must parse to (node by node);
/// the allocation guard says the containers that shape does not need are not built.
/// Together they pin the optimisation: the fast path may not change a single node, and
/// it must keep the per-node containers out of a 1000-emphasis parse.
/// </para>
/// </summary>
public sealed class EmphasisAllocationTests
{
    /// <summary>
    /// Bytes allocated on this thread by one <see cref="Markdown.Parse"/> of
    /// <see cref="DenseEmphasis"/> — measured, not guessed, and set to 1.5x what the fast
    /// path measures. <see cref="DenseEmphasis"/> is 1000 italics, and each one that recurred
    /// paid for a <see cref="System.Collections.Generic.List{T}"/> (with its backing array)
    /// plus a <see cref="System.Text.StringBuilder"/> to end up with a single
    /// <see cref="Text"/> child: 409_528 B before the fast path, 217_528 B after (410 vs 218 B
    /// per emphasis), so the two implementations sit on either side of this line with room to
    /// spare — 1.5x the measured value is 326_292 B.
    /// </summary>
    private const long AllocationCapBytes = 326_292;

    /// <summary>"*i* " one thousand times: a paragraph of 1000 <c>Italic(Text("i"))</c>
    /// separated by 1000 single-space <c>Text</c> runs.</summary>
    private const int EmphasisCount = 1000;

    private static readonly string DenseEmphasis = string.Concat(
        Enumerable.Repeat("*i* ", EmphasisCount)
    );

    [Test]
    public async Task Parse_EmphasisWithPlainContent_ProducesOneTextChildPerNode()
    {
        var inlines = Inlines(DenseEmphasis);

        // italic, space, italic, space, … italic, trailing space
        await Assert.That(inlines.Count).IsEqualTo(EmphasisCount * 2);
        for (var n = 0; n < EmphasisCount; n++)
        {
            var italic = (Italic)inlines[n * 2];
            await Assert.That(italic.Children.Count).IsEqualTo(1);
            await Assert.That(italic.Children[0]).IsTypeOf<Text>();
            await Assert.That(((Text)italic.Children[0]).Value).IsEqualTo("i");

            // the separator must still be a flush-produced run, not a merged one
            await Assert.That(inlines[n * 2 + 1]).IsTypeOf<Text>();
            await Assert.That(((Text)inlines[n * 2 + 1]).Value).IsEqualTo(" ");
        }
    }

    [Test]
    public async Task Parse_EmphasisDenseInput_AllocatesUnderTheCap()
    {
        _ = Markdown.Parse(DenseEmphasis); // warm-up: JIT, tiering, first touch

        var before = GC.GetAllocatedBytesForCurrentThread();
        var doc = Markdown.Parse(DenseEmphasis);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // a parse that allocated nothing is a parse that did nothing
        await Assert.That(doc.Blocks.Count).IsEqualTo(1);
        await Assert.That(((Paragraph)doc.Blocks[0]).Inlines.Count).IsEqualTo(EmphasisCount * 2);

        await Assert
            .That(allocated)
            .IsLessThan(AllocationCapBytes)
            .Because(
                $"{EmphasisCount} emphases allocated {allocated} B "
                    + $"({allocated / (double)EmphasisCount:F0} B per emphasis); "
                    + $"the cap is {AllocationCapBytes} B"
            );
    }

    /// <summary>
    /// The fast path may only skip recursion when recursing would produce exactly one
    /// <see cref="Text"/> child. Every character the loop special-cases must send the
    /// content back through the parser — these are the cases that would go wrong.
    /// </summary>
    [Test]
    public async Task Parse_EmphasisContentWithMarkup_StillParsesTheContent()
    {
        // code span inside bold: backtick
        var code = (Bold)Inlines("**a `x` b**")[0];
        await Assert.That(code.Children.Count).IsEqualTo(3);
        await Assert.That(((Text)code.Children[0]).Value).IsEqualTo("a ");
        await Assert.That(code.Children[1]).IsTypeOf<InlineCode>();
        await Assert.That(((InlineCode)code.Children[1]).Code).IsEqualTo("x");

        // line break inside bold: newline
        var brk = (Bold)Inlines("**a\nb**")[0];
        await Assert.That(brk.Children.Count).IsEqualTo(3);
        await Assert.That(brk.Children[1]).IsTypeOf<SoftBreak>();
        await Assert.That(((Text)brk.Children[2]).Value).IsEqualTo("b");

        // link inside italic: '[' and ']'
        var link = (Italic)Inlines("*a[b](u)*")[0];
        await Assert.That(link.Children.Count).IsEqualTo(2);
        await Assert.That(link.Children[1]).IsTypeOf<Link>();

        // escaped trigger inside italic: backslash — the raw content ("a\`b") and the
        // parsed child ("a`b") differ, so this one cannot be served as a single Text
        var esc = (Italic)Inlines("*a\\`b*")[0];
        await Assert.That(esc.Children.Count).IsEqualTo(1);
        await Assert.That(((Text)esc.Children[0]).Value).IsEqualTo("a`b");

        // nested emphasis inside strike-through: '*' and '~'
        var strike = (StrikeThrough)Inlines("~~a *b* c~~")[0];
        await Assert.That(strike.Children.Count).IsEqualTo(3);
        await Assert.That(strike.Children[1]).IsTypeOf<Italic>();

        // underscore emphasis, and an empty bold body (a****b) which must stay childless
        var under = (Italic)Inlines("_a_")[0];
        await Assert.That(((Text)under.Children.Single()).Value).IsEqualTo("a");
        var empty = (Bold)Inlines("a****b")[1];
        await Assert.That(empty.Children.Count).IsEqualTo(0);
    }

    private static IReadOnlyList<InlineNode> Inlines(string text) =>
        ((Paragraph)Markdown.Parse(text).Blocks[0]).Inlines;
}
