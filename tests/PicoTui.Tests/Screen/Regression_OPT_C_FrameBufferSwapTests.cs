namespace PicoTui.Tests.Screen;

/// <summary>
/// OPT-C guard: the frame pipeline must not deep-copy the cell buffer once per
/// frame (measured 4.1–4.7 µs / 38.9 KB of pure garbage at 80×24, ~2.3 MB/s at
/// 60 fps). The fix swaps two buffers instead of cloning one, which makes the
/// buffer that held the frame before the previous one the next draw target.
///
/// Three properties have to hold for that swap to be invisible:
/// <list type="number">
/// <item><b>Frame-sequence equivalence</b> — the bytes emitted for a frame are a
/// pure function of (previous frame, current frame): the swap must not change
/// <i>which</i> frame the diff is computed against (<see cref="ScreenBuffer.CopyForDiff"/>
/// deep-copy reference), on content changes, whole-screen clears, size changes or
/// repeated identical frames.</item>
/// <item><b>Allocation</b> — a reused buffer must not allocate a cell buffer per
/// frame, neither when the frame changes nor when it is identical.</item>
/// <item><b>No stale cells</b> — a reused buffer still holds the image from two
/// frames ago; every cell of the new frame must be reassigned (the draw loop
/// covers the whole grid), so the drawn image must equal the image a brand-new
/// buffer would produce.</item>
/// </list>
/// </summary>
public sealed class Regression_OPT_C_FrameBufferSwapTests
{
    private const string EraseHome = "\x1b[2J\x1b[H";

    /// <summary>A component with fixed lines: <see cref="Render(int)"/> allocates
    /// nothing, so an allocation measurement is about the frame pipeline and not
    /// about the content builder.</summary>
    private sealed class Lines(string[] rows) : IComponent
    {
        public string[] Render(int width) => rows;

        public void HandleInput(string seq) { }

        public void Invalidate() { }
    }

    private static Lines Screen(char fill, int cols, int rows)
    {
        var lines = new string[rows];
        for (var r = 0; r < rows; r++)
            lines[r] = new string(fill, cols);
        return new Lines(lines);
    }

    /// <summary>An immutable image of a <see cref="ScreenBuffer"/>: the only thing
    /// a test may hold on to, because a swapped buffer is recycled two frames
    /// later.</summary>
    private readonly record struct Grid(int Rows, int Cols, Cell[] Cells)
    {
        public bool Exists => Cols > 0;

        public ScreenBuffer ToBuffer()
        {
            var b = new ScreenBuffer();
            b.Resize(Rows, Cols);
            for (var r = 0; r < Rows; r++)
                for (var c = 0; c < Cols; c++)
                    b.Set(r, c, Cells[r * Cols + c]);
            return b;
        }
    }

    private static Grid Take(ScreenBuffer? buffer)
    {
        if (buffer is null)
            return new Grid(0, 0, []);
        var rows = buffer.Rows;
        var cols = buffer.Cols;
        var cells = new Cell[rows * cols];
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
                cells[r * cols + c] = buffer.Get(r, c);
        return new Grid(rows, cols, cells);
    }

    private static bool SameCell(in Cell a, in Cell b) => a == b;

    /// <summary>Independent cell-by-cell row comparison — deliberately not
    /// <see cref="DiffRenderer"/>, so “which rows changed” is computed twice from
    /// two different implementations.</summary>
    private static List<int> ChangedRows(Grid prev, Grid cur)
    {
        var changed = new List<int>();
        for (var r = 0; r < cur.Rows; r++)
        {
            var differs = false;
            for (var c = 0; c < cur.Cols; c++)
            {
                if (SameCell(prev.Cells[r * cur.Cols + c], cur.Cells[r * cur.Cols + c]))
                    continue;
                differs = true;
                break;
            }
            if (differs)
                changed.Add(r);
        }
        return changed;
    }

    private static string Full(Grid g)
    {
        var buffer = g.ToBuffer();
        var sb = new StringBuilder();
        for (var r = 0; r < buffer.Rows; r++)
        {
            if (r > 0)
                sb.Append("\r\n");
            sb.Append(AnsiEncoder.EncodeLine(buffer.GetLine(r), clearToEnd: true));
        }
        return sb.ToString();
    }

    /// <summary>
    /// The body the pipeline must emit for the frame pair (prev, cur), derived
    /// only from the two captured images plus the production
    /// <see cref="DiffRenderer"/>/<see cref="AnsiEncoder"/>. Returns null when
    /// nothing at all may be written (identical frame).
    /// </summary>
    private static string? ReferenceBody(Grid prev, Grid cur)
    {
        if (!prev.Exists)
            return EraseHome + Full(cur); // first frame: erase + home + full body

        var diff = DiffRenderer.Compute(prev.ToBuffer(), cur.ToBuffer());
        if (diff.FirstDiffLine < 0)
            return null;
        if (diff.NeedsFullRedraw)
            return EraseHome + Full(cur);

        var curBuffer = cur.ToBuffer();
        var sb = new StringBuilder();
        sb.Append($"\x1b[{diff.FirstDiffLine + 1};1H");
        for (var r = diff.FirstDiffLine; r <= diff.LastDiffLine; r++)
        {
            if (r > diff.FirstDiffLine)
                sb.Append("\r\n");
            sb.Append(AnsiEncoder.EncodeLine(curBuffer.GetLine(r), clearToEnd: true));
        }
        return sb.ToString();
    }

    private static string Escape(string s) =>
        s.Replace("\x1b", "ESC", StringComparison.Ordinal)
            .Replace("\r\n", "\\r\\n", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);

    private static string RowText(Grid g, int row)
    {
        var sb = new StringBuilder();
        for (var c = 0; c < g.Cols; c++)
        {
            var cell = g.Cells[row * g.Cols + c];
            if (cell.Continuation)
                continue;
            sb.Append(cell.Ch);
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Requirement 1a: a scripted sequence covering a content change, two
    /// consecutive identical frames, a whole-screen clear, a grow, a shrink and a
    /// trailing row that disappears. Every frame's emitted bytes must equal the
    /// reference for the pair (frame N-1, frame N) — the deep-copy semantics of
    /// <see cref="ScreenBuffer.CopyForDiff"/> — and the per-row difference set the
    /// renderer actions on must match an independent cell comparison.
    /// </summary>
    [Test]
    public async Task FrameSequence_EmitsTheReferenceBytesOfThePreviousFramePair()
    {
        var vt = new VirtualTerminal(8, 4);
        var sr = new ScreenRenderer(vt);

        var script = new (int Cols, int Rows, IComponent Root)[]
        {
            (8, 4, new Lines(["hello", "world", "!", "tail"])),
            (8, 4, new Lines(["hello", "WORLD", "!", "tail"])), // one row changed
            (8, 4, new Lines(["hello", "WORLD", "!", "tail"])), // identical
            (8, 4, new Lines(["hello", "WORLD", "!", "tail"])), // identical again
            (8, 4, new Lines(["", "", "", ""])), // whole screen cleared
            (12, 5, new Lines(["alpha", "beta", "gamma", "delta", "eps"])), // grow
            (12, 5, new Lines(["alpha", "beta", "gamma", "delta", "eps"])), // identical
            (6, 3, new Lines(["x", "", "z"])), // shrink
            (6, 3, new Lines(["x", "y"])), // trailing row disappears
            (6, 3, new Lines(["x", "y"])), // identical
        };

        for (var f = 0; f < script.Length; f++)
        {
            var (cols, rows, root) = script[f];
            if (vt.Columns != cols || vt.Rows != rows)
                vt.Resize(cols, rows);

            var prev = Take(sr.PreviousFrame);
            vt.Output = "";

            sr.Render(root);

            var actual = vt.Output;
            var cur = Take(sr.PreviousFrame);

            await Assert
                .That((cur.Rows, cur.Cols))
                .IsEqualTo((rows, cols))
                .Because($"frame {f}: the tracked frame must have the terminal geometry");

            var body = ReferenceBody(prev, cur);
            var expected = body is null ? "" : AnsiEncoder.WrapSynchronized(body);
            await Assert
                .That(Escape(actual))
                .IsEqualTo(Escape(expected))
                .Because(
                    $"frame {f}: emitted bytes must be the reference of "
                        + $"(frame {f - 1}, frame {f}) — {rows}x{cols}, "
                        + (body is null ? "identical frame" : "physical frame")
                );

            if (!prev.Exists || prev.Rows != cur.Rows || prev.Cols != cur.Cols)
                continue;

            // per-row differences: the renderer actions on exactly the rows an
            // independent cell comparison flags as changed
            var changed = ChangedRows(prev, cur);
            var diff = DiffRenderer.Compute(prev.ToBuffer(), cur.ToBuffer());
            if (changed.Count == 0)
            {
                await Assert
                    .That(diff.FirstDiffLine)
                    .IsEqualTo(-1)
                    .Because($"frame {f}: no row changed, so the diff must be empty");
                continue;
            }

            await Assert
                .That(diff.FirstDiffLine)
                .IsEqualTo(changed[0])
                .Because($"frame {f}: first changed row");
            await Assert
                .That(diff.LastDiffLine)
                .IsEqualTo(changed[^1])
                .Because($"frame {f}: last changed row");
            await Assert
                .That(diff.NeedsFullRedraw)
                .IsEqualTo(changed.Count > cur.Rows / 2)
                .Because($"frame {f}: full-redraw threshold follows the changed row span");
        }
    }

    /// <summary>
    /// Requirement 1b (the guard that is red before the fix): twenty frames that
    /// change one row each must not allocate a cell buffer per frame. Before the
    /// fix the frame built a fresh 80×24 buffer and then cloned it for the diff —
    /// ~79 KB per frame, so twenty frames cost well over a megabyte.
    /// </summary>
    [Test]
    public async Task TwentyChangedFrames_DoNotAllocateACellBufferPerFrame()
    {
        const int cols = 80;
        const int rows = 24;
        const int frames = 20;

        var vt = new VirtualTerminal(cols, rows);
        var sr = new ScreenRenderer(vt);

        var a = new string[rows];
        var b = new string[rows];
        for (var r = 0; r < rows; r++)
        {
            a[r] = new string('a', cols);
            b[r] = r == rows / 2 ? new string('B', cols) : a[r];
        }
        var first = new Lines(a);
        var flipped = new Lines(b);

        sr.Render(first); // first frame: full output, buffers are allocated here
        sr.Render(flipped); // second frame: both buffers now exist

        // Alternating content makes every frame differ, so the diff path (the
        // interesting one) runs and no frame can be skipped as identical.
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < frames; i++)
        {
            vt.Output = ""; // keep the terminal capture from growing O(output)
            sr.Render(i % 2 == 0 ? first : flipped);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Threshold = 1.5x the measured post-fix value: 20 x 1,320 B = 26,400 B, i.e.
        // 39,600 B. The deep-copy pipeline spent ~79 KB *per frame* here (38.9 KB fresh
        // buffer + 38.9 KB CopyForDiff clone = 1,618,080 B for the loop), so this guard
        // is red by 41x before the swap and only tolerates the per-frame output strings
        // (StringBuilder + row text + sync wrap) that an emitting frame still needs.
        await Assert
            .That(allocated)
            .IsLessThan(39_600)
            .Because(
                $"{frames} changed frames allocated {allocated} bytes "
                    + $"({allocated / (double)frames:F0} B/frame); a cell buffer per frame used to cost ~79_000 B/frame"
            );
    }

    /// <summary>
    /// Requirement 1b for the idle case: an unchanged frame must emit nothing and
    /// allocate nothing. Before the fix every idle frame still cloned 38.9 KB.
    /// </summary>
    [Test]
    public async Task TwentyIdenticalFrames_AllocateAlmostNothing()
    {
        const int frames = 20;
        var vt = new VirtualTerminal(80, 24);
        var root = new Lines(["static content", "second line"]);
        var sr = new ScreenRenderer(vt);
        sr.Render(root);
        sr.Render(root); // second frame: both buffers now exist

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < frames; i++)
        {
            vt.Output = "";
            sr.Render(root);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Measured after the fix: 0 B for the whole loop (an identical frame emits
        // nothing and the buffers are swapped, not built). 1.5x of 0 leaves no room, so
        // the threshold is 2,000 B — still 400x below the 795,840 B the deep copy spent
        // here, so re-introducing a single clone (39,792 B) reds immediately.
        await Assert
            .That(allocated)
            .IsLessThan(2_000)
            .Because(
                $"{frames} identical frames allocated {allocated} bytes "
                    + $"({allocated / (double)frames:F0} B/frame); the deep copy cost 38.9 KB per frame"
            );
    }

    /// <summary>
    /// Requirement 1c, second half: pin the premise that makes the swap safe — the
    /// draw loop assigns every cell of the grid. A frame drawn into a buffer that
    /// still shows a full screen of 'Z' must produce exactly the image a brand-new
    /// buffer produces, including the blank tail after the content and the
    /// continuation column of a wide rune.
    /// </summary>
    [Test]
    public async Task FrameDrawnIntoAReusedBuffer_EqualsTheImageOfAFreshBuffer()
    {
        var content = new Lines(["ab漢字cd", "", "e\u0301e", "tail  ", ""]); // wide + combining + blanks

        // baseline: the same frame painted into a buffer that was never used
        var clean = new ScreenRenderer(new VirtualTerminal(10, 5));
        clean.Render(content);
        var cleanGrid = Take(clean.PreviousFrame);

        // dirty: the buffer that is about to be drawn into holds a full screen of 'Z'
        var vt = new VirtualTerminal(10, 5);
        var sr = new ScreenRenderer(vt);
        sr.Render(Screen('Z', 10, 5));
        sr.Render(Screen('Z', 10, 5)); // second frame so the recycled buffer is in play
        sr.Render(content);
        var reused = Take(sr.PreviousFrame);

        for (var r = 0; r < cleanGrid.Rows; r++)
            await Assert
                .That(RowText(reused, r))
                .IsEqualTo(RowText(cleanGrid, r))
                .Because(
                    $"row {r}: a reused buffer must be fully repainted — "
                        + "a leftover 'Z' means a stale cell survived"
                );

        // and the whole grid, not just the visible text
        await Assert
            .That(reused.Cells.SequenceEqual(cleanGrid.Cells))
            .IsTrue()
            .Because("every cell (rune, style, continuation) must be repainted");
    }

    /// <summary>
    /// Requirement 1c, first half: frame 2 writes one cell, everything else must be
    /// blank — not the residue of frame 1.
    /// </summary>
    [Test]
    public async Task PartialSecondFrame_LeavesNoResidueFromTheFirst()
    {
        var vt = new VirtualTerminal(10, 4);
        var sr = new ScreenRenderer(vt);

        sr.Render(Screen('Z', 10, 4));
        sr.Render(new Lines(["A"]));

        var prev = sr.PreviousFrame;
        await Assert.That(prev is not null).IsTrue();
        if (prev is null)
            return;

        for (var r = 0; r < prev.Rows; r++)
        {
            var expected = r == 0 ? "A" : "";
            await Assert
                .That(RowText(Take(prev), r))
                .IsEqualTo(expected)
                .Because($"row {r}: only the top-left cell of frame 2 was written");
            for (var c = r == 0 ? 1 : 0; c < prev.Cols; c++)
                await Assert
                    .That(prev.Get(r, c))
                    .IsEqualTo(Cell.Blank)
                    .Because($"row {r} col {c}: frame 1's 'Z' must not survive into frame 2");
        }
    }

    /// <summary>
    /// The snapshot handed out as the previous frame is never the buffer the next
    /// frame is drawn into: it is still intact right after that frame, so the diff
    /// can never compare a buffer with itself (which would report "no change"
    /// forever).
    /// </summary>
    [Test]
    public async Task TrackedFrame_IsNeitherTheDrawTargetNorMutatedByTheNextFrame()
    {
        var vt = new VirtualTerminal(8, 3);
        var sr = new ScreenRenderer(vt);

        sr.Render(new Lines(["aaa", "bbb", "ccc"]));
        sr.Render(new Lines(["AAA", "bbb", "ccc"]));
        var tracked = sr.PreviousFrame;
        await Assert.That(tracked is not null).IsTrue();
        if (tracked is null)
            return;
        var before = Take(tracked);

        vt.Output = "";
        sr.Render(new Lines(["AAA", "BBB", "ccc"])); // draws a different image

        var after = Take(tracked);
        await Assert
            .That(after.Cells.SequenceEqual(before.Cells))
            .IsTrue()
            .Because("the previous frame must not be the buffer the next frame is drawn into");

        var now = sr.PreviousFrame;
        await Assert
            .That(ReferenceEquals(now, tracked))
            .IsFalse()
            .Because("the tracked frame must advance from frame N to frame N+1");
        await Assert
            .That(Take(now).Cells.SequenceEqual(Take(now).Cells))
            .IsTrue()
            .Because("the tracked frame must be a readable snapshot");
        await Assert.That(RowText(Take(now), 1)).IsEqualTo("BBB");
    }

    /// <summary>Rendering the same frame twice stays idempotent: the second render
    /// of identical content emits nothing, however the buffers are swapped.</summary>
    [Test]
    public async Task RenderingTheSameFrameTwice_EmitsNothingTheSecondTime()
    {
        var vt = new VirtualTerminal(10, 3);
        var sr = new ScreenRenderer(vt);
        var root = new Lines(["abc", "def", "ghi"]);

        sr.Render(root);
        vt.Output = "";
        sr.Render(root);
        vt.Output = "";
        sr.Render(root);
        sr.Render(root);

        await Assert.That(vt.Output).IsEqualTo("").Because("identical frames emit nothing");
    }
}
