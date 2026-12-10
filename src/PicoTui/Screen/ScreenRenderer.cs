namespace PicoTui.Screen;

/// <summary>
/// Wires the differential-rendering pipeline: root render → cell buffer →
/// diff against the previous frame → minimal ANSI output (synchronized).
/// This is the only writer to the terminal during normal frames.
/// </summary>
/// <remarks>Zero-width runes (combining marks, joiners, variation selectors) get
/// no cell, so the emitted glyphs match the column model (a ZWJ emoji sequence
/// renders as its separate emoji rather than a ligature).</remarks>
public sealed class ScreenRenderer
{
    private readonly ITerminal _terminal;
    private ScreenBuffer? _prev;

    /// <summary>
    /// The buffer the next frame is drawn into (OPT-C). The pipeline keeps two
    /// buffers and swaps them: the frame before the previous one is recycled as the
    /// next draw target, so neither the frame build nor the diff needs a clone of the
    /// cell grid (measured 4.1–4.7 µs / 38.9 KB per frame before the swap, i.e. ~2.3 MB/s of
    /// pure garbage at 60 fps). The draw target is never <see cref="_prev"/> — that
    /// would make the next diff compare a buffer with itself — and <see cref="Render"/>
    /// assigns every cell of the target, so the stale image it still holds is fully
    /// overwritten.
    /// </summary>
    private ScreenBuffer? _recycled;

    public ScreenRenderer(ITerminal terminal) => _terminal = terminal;

    /// <summary>
    /// The frame this renderer last drew (null before the first one). Guard
    /// surface for F9-1: after two frames the tracked buffer must be the frame
    /// that is on screen, otherwise the diff would be computed against a frame
    /// that was never painted.
    /// </summary>
    /// <remarks>Since the buffers are swapped (OPT-C) the returned buffer is a
    /// read-only snapshot valid until the frame after the next one, which recycles it
    /// as its draw target.</remarks>
    internal ScreenBuffer? PreviousFrame => _prev;

    /// <summary>Neutralizes control characters coming from rendered content:
    /// untrusted text (LLM/tool output) must not inject terminal escapes.</summary>
    internal static int NeutralizeRune(int rune) =>
        rune <= char.MaxValue && char.IsControl((char)rune) ? ' ' : rune;

    public void Render(IComponent root)
    {
        var width = _terminal.Columns;
        var height = _terminal.Rows;
        // 05-C2: the height goes down to the root, so a vertical stack can honour
        // Grow/Shrink/Basis and a scroll view can clip to its viewport. Components
        // that only implement Render(int) keep working through the interface's
        // default member.
        var lines = root.Render(width, height);

        // OPT-C: draw into the recycled buffer when there is one — no allocation and
        // no copy. PrepareAsDrawTarget only allocates when the terminal geometry
        // changed, and the loop below assigns every cell of every row (including the
        // blank tail), so the recycled image cannot leak into this frame.
        var next = _recycled ?? new ScreenBuffer();
        next.PrepareAsDrawTarget(height, width);
        for (var r = 0; r < height; r++)
        {
            var text = r < lines.Length ? lines[r] : "";
            var col = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                if (col >= width)
                    break;
                if (WidthTable.IsZeroWidth(rune.Value))
                    continue; // zero-width rune: no cell of its own
                var used = next.WriteRune(r, col, NeutralizeRune(rune.Value), default);
                if (used == 0)
                    break; // a wide rune with one column left cannot be shown
                col += used;
            }
            for (; col < width; col++)
                next.Set(r, col, Cell.Blank);
        }

        if (_prev is null)
        {
            // F9-1 (05-C1 residual): the first frame needs the same erase+home as a
            // full redraw. TuiLifecycle.Enter switches to the alternate screen, which
            // inherits whatever cursor row the shell left behind, and ED(2J) never
            // moves the cursor — so an unpositioned first frame starts drawing at the
            // inherited row, wraps, and leaves every later absolute-CUP row offset for
            // the rest of the session (the diff only repaints changed rows).
            _terminal.Write(
                AnsiEncoder.WrapSynchronized("\x1b[2J\x1b[H" + RenderFull(next))
            );
            _prev = next; // no clone: this buffer is the frame the next diff compares against
            return;
        }

        var diff = DiffRenderer.Compute(_prev, next);
        if (diff.FirstDiffLine < 0)
        {
            // Identical frame: _prev already equals next, so nothing is emitted and the
            // two buffers hold the same image — this one is free to be recycled as the
            // next draw target instead of being dropped on the floor.
            _recycled = next;
            return;
        }

        string body;
        if (diff.NeedsFullRedraw)
        {
            // clear screen + full re-render (width changed or >50% rows changed).
            // 05-C1: ED(2J) only erases — per ECMA-48/xterm it never moves the
            // cursor, so the frame would start drawing wherever the previous one
            // ended (bottom-right ⇒ wrap-around, permanent scrambling). CUP home
            // must follow immediately; erase-then-home keeps the home as the last
            // positioning op before the body and makes the intent (“start at 1;1”)
            // greppable in the emitted bytes.
            body = "\x1b[2J\x1b[H" + RenderFull(next);
        }
        else
        {
            // position to first changed line, write changed lines with clear-to-end
            var sb = new StringBuilder();
            sb.Append($"\x1b[{diff.FirstDiffLine + 1};1H");
            for (var r = diff.FirstDiffLine; r <= diff.LastDiffLine; r++)
            {
                if (r > diff.FirstDiffLine)
                    sb.Append("\r\n");
                sb.Append(AnsiEncoder.EncodeLine(next.GetLine(r), clearToEnd: true));
            }
            body = sb.ToString();
        }

        _terminal.Write(AnsiEncoder.WrapSynchronized(body));

        // Swap: the frame just drawn is what the next diff compares against, and the
        // frame that was on screen before it becomes the next draw target.
        _recycled = _prev;
        _prev = next;
    }

    private static string RenderFull(ScreenBuffer buffer)
    {
        var sb = new StringBuilder();
        for (var r = 0; r < buffer.Rows; r++)
        {
            if (r > 0)
                sb.Append("\r\n");
            sb.Append(AnsiEncoder.EncodeLine(buffer.GetLine(r), clearToEnd: true));
        }
        return sb.ToString();
    }
}
