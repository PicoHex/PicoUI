using System.Text;

namespace PicoMarkdown.Tests;

/// <summary>
/// <see cref="PicoMarkdown.Parsing.BlockParser"/> used to start every parse with
/// <c>source.Split('\n')</c>, which materialised one <see cref="string"/> object per line of the
/// document — a 500-block document is ~10000 lines here, so ~10000 strings (plus the
/// <see cref="string"/>[] that held them, plus a copy of every line a fence or a quote kept)
/// before a single node had been built. The parser now walks the source as a
/// <see cref="ReadOnlySpan{T}"/> and materialises a string only where the AST stores one.
/// <para>
/// Two guards, because one alone is not enough. The first is an absolute cap on a realistic
/// 500-block document — it pins the whole-parse cost. The second is a RELATION between two
/// document sizes, and it is the one that names the change: if parsing N more lines still cost
/// a string object each, the per-line cost cannot fall below one.
/// </para>
/// <para>
/// Both are measured with <see cref="GC.GetAllocatedBytesForCurrentThread"/> around a single
/// <see cref="Markdown.Parse"/> on the calling thread, after an untimed warm-up run; the
/// assertions run before the first <c>await</c>, so the thread that measured is the thread that
/// asserts.
/// </para>
/// </summary>
public sealed class BlockLineAllocationTests
{
    /// <summary>Bytes one <see cref="Markdown.Parse"/> of <see cref="Document"/> may allocate.
    /// Measured, not guessed: 1.5x what the span walk measures (661&#160;912 B) is
    /// 992&#160;868 B, and the line-splitting parser measured 1&#160;211&#160;504 B — the two
    /// implementations sit on either side of this line with room to spare.</summary>
    private const long DocumentAllocationCapBytes = 992_868;

    /// <summary>Bytes each additional source line may cost, measured by parsing the same
    /// document at N and 2N lines and dividing the difference. A four-character line cost a
    /// 24-byte string object plus its 8-byte slot in the old <c>Split('\n')</c> array — 66.4 B
    /// per line with the line list's growth and the joined text on top. 1.5x what the span walk
    /// measures (10.0 B per line, all of it the code text itself) is 15 B.</summary>
    private const double AllocationPerLineCapBytes = 15;

    private const int LinesPerProbe = 2000;

    [Test]
    public async Task Parse_FiveHundredBlockDocument_AllocatesUnderTheCap()
    {
        _ = Markdown.Parse(Document); // warm-up: JIT, tiering, first touch

        var before = GC.GetAllocatedBytesForCurrentThread();
        var doc = Markdown.Parse(Document);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // a parse that allocated nothing is a parse that did nothing
        await Assert.That(doc.Blocks.Count).IsGreaterThanOrEqualTo(500);

        await Assert
            .That(allocated)
            .IsLessThan(DocumentAllocationCapBytes)
            .Because(
                $"{DocumentBlockCount} blocks over {DocumentLineCount} lines allocated {allocated} B; "
                    + $"the cap is {DocumentAllocationCapBytes} B"
            );
    }

    /// <summary>
    /// The relation the optimisation is named after: an extra source line must not cost a
    /// string object. Measured as the slope between N and 2N lines of the same document, which
    /// cancels the fixed cost of one parse and leaves exactly "what one more line costs".
    /// <para>
    /// The probe is a fenced code block, because its lines reach the AST as ONE
    /// <see cref="FencedCode.Code"/> string and nothing else — no inline nodes, no per-line
    /// nodes — so anything the line walk allocates per line shows up here undiluted.
    /// </para>
    /// </summary>
    [Test]
    public async Task Parse_TwiceTheLines_CostsLessThanAStringObjectPerLine()
    {
        var small = CodeBlock(LinesPerProbe);
        var large = CodeBlock(LinesPerProbe * 2);
        _ = Markdown.Parse(small);
        _ = Markdown.Parse(large); // warm-up both sizes

        var smallBytes = Measure(small);
        var largeBytes = Measure(large);
        var perLine = (largeBytes - smallBytes) / (double)LinesPerProbe;

        // a parse that allocated nothing is a parse that did nothing
        await Assert.That(Markdown.Parse(large).Blocks.Count).IsEqualTo(1);

        await Assert
            .That(perLine)
            .IsLessThan(AllocationPerLineCapBytes)
            .Because(
                $"{LinesPerProbe} lines allocated {smallBytes} B and {LinesPerProbe * 2} allocated "
                    + $"{largeBytes} B → {perLine:F1} B per line; the cap is "
                    + $"{AllocationPerLineCapBytes} B per line"
            );
    }

    private static long Measure(string text)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        _ = Markdown.Parse(text);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    /// <summary>A fenced code block of <paramref name="lineCount"/> four-character lines.</summary>
    private static string CodeBlock(int lineCount)
    {
        var builder = new StringBuilder(lineCount * 6 + 16);
        builder.Append("```\n");
        for (var i = 0; i < lineCount; i++)
        {
            builder.Append("abcd\n");
        }
        builder.Append("```\n");
        return builder.ToString();
    }

    /// <summary>
    /// One reference page: heading, two-line paragraph, three-item list, a code listing, a
    /// two-line quote and a three-line table. Repeated <see cref="DocumentSections"/> times, so
    /// the document is <see cref="DocumentBlockCount"/> blocks over
    /// <see cref="DocumentLineCount"/> lines.
    /// <para>
    /// The listing is the bulk of the lines on purpose, and its statements are short — a real
    /// listing is mostly braces and one-line statements. That is the shape in which a per-line
    /// string object dominates: the line's own text is a few bytes, the object that used to hold
    /// it was 24.
    /// </para>
    /// </summary>
    private const int DocumentSections = 84;

    private const int CodeLinesPerSection = 100;

    /// <summary>One section is a heading, a paragraph, a list, a code fence, a quote and a
    /// table — six blocks.</summary>
    private const int DocumentBlockCount = DocumentSections * 6;

    /// <summary>One section is <see cref="CodeLinesPerSection"/> code lines plus 19 other lines
    /// (the fence, the paragraph, the list, the quote, the table and the blank separators), and
    /// the document's final newline ends one more empty line.</summary>
    private const int DocumentLineCount = DocumentSections * (CodeLinesPerSection + 19) + 1;

    private static readonly string Document = BuildDocument();

    private static string BuildDocument()
    {
        var builder = new StringBuilder(DocumentSections * 1024);
        for (var section = 0; section < DocumentSections; section++)
        {
            builder.Append("## Section ").Append(section).Append(" heading\n\n");

            builder.Append("First paragraph line of section ").Append(section).Append('\n');
            builder.Append("and a second paragraph line.\n\n");

            for (var item = 1; item <= 3; item++)
            {
                builder.Append("- item ").Append(item).Append(" of ").Append(section).Append('\n');
            }
            builder.Append('\n');

            builder.Append("```csharp\n");
            for (var code = 0; code < CodeLinesPerSection; code++)
            {
                builder.Append(CodeLine(code)).Append('\n');
            }
            builder.Append("```\n\n");

            builder.Append("> quote one of section ").Append(section).Append('\n');
            builder.Append("> quote two\n\n");

            builder.Append("| head | value |\n| --- | --- |\n| cell | ").Append(section);
            builder.Append(" |\n\n");
        }
        return builder.ToString();
    }

    private static string CodeLine(int index) =>
        (index % 6) switch
        {
            0 => "int i = 0;",
            1 => "while (i < n)",
            2 => "{",
            3 => "total += i;",
            4 => "i++;",
            _ => "}",
        };
}
