namespace PicoTui.Tests.Screen;

/// <summary>
/// Allocation guard for <see cref="AnsiEncoder.EncodeLine"/>.
/// <para>The shipped implementation turned every cell into its own
/// <see cref="string"/> (<c>char.ConvertFromUtf32</c>) and every style change
/// into a <see cref="List{T}"/> plus an interpolated SGR string, which cost
/// ~577 KB for one 24x80 frame whose styling changes on every cell. Encoding a
/// frame must not allocate per cell, so this test pins the whole-frame cost well
/// under that: one pass over the cells appends straight into the output buffer.
/// </para>
/// <para>The budget is deliberately loose (1.5x the measured post-fix value, and
/// the encoded text itself plus its buffer growth is unavoidable) — it is a
/// regression tripwire for "a string per rune came back", not a benchmark.</para>
/// </summary>
public sealed class AnsiEncoderAllocationTests
{
    /// <summary>1.5x the measured one-pass cost of 24x80 with a style change per cell.</summary>
    private const long FrameBudgetBytes = 373_056; // 1.5x the measured 248_704 B one-pass cost

    [Test]
    public async Task WorstCaseFrame_AllocatesWellUnderAPerCellString()
    {
        const int rows = 24;
        const int cols = 80;
        var frame = new Line[rows];
        for (var r = 0; r < rows; r++)
        {
            var cells = new Cell[cols];
            for (var c = 0; c < cols; c++)
                cells[c] = new Cell('a' + (r * cols + c) % 26, StyleOf(r * cols + c));
            frame[r] = new Line { Cells = cells };
        }

        // Warm up: JIT the encoder, size the builder, settle the allocator.
        for (var i = 0; i < 3; i++)
            EncodeFrame(frame);

        var before = GC.GetAllocatedBytesForCurrentThread();
        EncodeFrame(frame);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsLessThan(FrameBudgetBytes);
    }

    private static string EncodeFrame(Line[] frame)
    {
        var sb = new StringBuilder();
        for (var r = 0; r < frame.Length; r++)
        {
            if (r > 0)
                sb.Append("\r\n");
            sb.Append(AnsiEncoder.EncodeLine(frame[r], clearToEnd: true));
        }
        return sb.ToString();
    }

    /// <summary>Six styles in rotation, so a third of the cells are default-styled
    /// and the rest force an SGR run — the worst case for the old code.</summary>
    private static Style StyleOf(int k) =>
        (k % 6) switch
        {
            0 => default,
            1 => new Style { Bold = true },
            2 => new Style { Italic = true },
            3 => new Style { Fg = new RgbColor(200, 100, 50) },
            4 => new Style { Bg = new RgbColor(10, 20, 30) },
            _ => new Style { Underline = true, Reverse = true },
        };
}
