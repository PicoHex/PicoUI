namespace PicoMermaid;

public static class Mermaid
{
    /// <summary>Fixed columns of the flowchart row template <c>"[a] ──▶ [b]"</c>.</summary>
    private const int FlowchartArrowColumns = 9;

    // Row templates, kept as the pieces a row is actually written from, so a
    // rendered row never has to be assembled out of trimmed substrings.
    private const string FlowchartHead = "[";
    private const string FlowchartJoint = "] ──▶ [";
    private const string FlowchartTail = "]";
    private const string SequenceArrow = " ──▶ ";
    private const string SequenceLabelGap = "  ";
    private const string SequenceHeaderGap = "   ";
    private const string FlowchartArrowToken = "-->";
    private const string SequenceArrowToken = "->>";
    private const string SequenceHeaderToken = "sequenceDiagram";
    private const string ParticipantToken = "participant ";

    /// <summary>
    /// Renders a Mermaid subset to terminal rows.
    /// <para>
    /// Widths are terminal display columns (see <see cref="DisplayWidth"/>), not
    /// UTF-16 length, so wide (CJK/fullwidth/emoji) labels are measured the way
    /// the terminal rasterizes them. Caller input is sanitized first: C0/C1
    /// control characters (ESC/OSC/BEL/CR/…) are removed from <c>source</c>
    /// before parsing, so neither <see cref="MermaidArt.Rows"/> nor
    /// <see cref="MermaidArt.Warnings"/> can carry a terminal escape sequence.
    /// Anything the renderer cannot draw is reported in
    /// <see cref="MermaidArt.Warnings"/> — never dropped silently — and a diagram
    /// that produces no row at all degrades to the (width-clipped) source text.
    /// </para>
    /// <para>
    /// The source is read once: lines are spans over the sanitized text (no
    /// per-line substring, no <c>string[]</c> from <c>Split</c>), each edge is
    /// found by scanning for the arrow, and every row's display width is
    /// accumulated while the row is written — so nothing is measured twice and
    /// the diagram is never walked again to find its widest row.
    /// </para>
    /// </summary>
    /// <returns>Rows that are all at most <paramref name="maxWidth"/> columns wide.</returns>
    public static MermaidArt Render(string source, int maxWidth)
    {
        maxWidth = Math.Max(0, maxWidth); // callers may hand us a computed 0/negative width
        var warnings = new List<string>();
        // Sanitizing is a probe, not a copy: a clean source comes back as itself.
        var text = DisplayWidth.Clean(source);

        var reader = new LineReader(text);
        reader.MoveNext(out var firstLine);
        var diagram = firstLine.Trim();
        var isSequence = StartsWith(diagram, SequenceHeaderToken);
        if (!isSequence && !StartsWith(diagram, "flowchart") && !StartsWith(diagram, "graph"))
        {
            warnings.Add($"unsupported diagram type: '{DisplayWidth.Clip(diagram)}'");
            return Fallback(text, maxWidth, warnings);
        }

        string[] rows;
        int widest;
        if (isSequence)
            rows = RenderSequence(text, maxWidth, warnings, out widest);
        else
            rows = RenderFlowchart(text, maxWidth, warnings, out widest);
        // "we drew nothing" always degrades — independent of whether a warning
        // happened to be recorded on the way.
        if (rows.Length == 0)
            return Fallback(text, maxWidth, warnings);
        // widest is the widest rendered row, accumulated as the rows were
        // written: the same answer the old three-pass "Any(Of) then Max(Of)"
        // pair gave, without walking the rows twice.
        if (widest > maxWidth)
        {
            warnings.Add("diagram wider than available width");
            return Fallback(text, maxWidth, warnings);
        }
        return new MermaidArt(rows, widest, warnings);
    }

    private static string[] RenderFlowchart(
        string text,
        int maxWidth,
        List<string> warnings,
        out int widest
    )
    {
        var headWidth = DisplayWidth.Of(FlowchartHead);
        var jointWidth = DisplayWidth.Of(FlowchartJoint);
        var tailWidth = DisplayWidth.Of(FlowchartTail);
        var result = new List<string>();
        var row = new StringBuilder(32); // one buffer for every row, materialized per row
        widest = 0;
        var reader = new LineReader(text);
        while (reader.MoveNext(out var raw))
        {
            var line = raw.Trim();
            if (line.Length == 0 || StartsWith(line, "flowchart") || StartsWith(line, "graph"))
                continue;
            // exactly one arrow is what Split("-->", TrimEntries).Length == 2 meant
            var arrow = line.IndexOf(FlowchartArrowToken);
            if (
                arrow < 0
                || line[(arrow + FlowchartArrowToken.Length)..].IndexOf(FlowchartArrowToken) >= 0
            )
            {
                // single nodes (A[Start]), subgraph/end, ==> / -.->, chains
                // (A --> B --> C), style/classDef/note/click…: not renderable,
                // so say so instead of silently emitting an incomplete diagram.
                warnings.Add(
                    $"unsupported flowchart line {reader.LineNumber}: '{DisplayWidth.Clip(line)}'"
                );
                continue;
            }
            var a = line[..arrow].Trim();
            var b = StripEdgeLabel(line[(arrow + FlowchartArrowToken.Length)..].Trim());
            if (a.Length == 0 || b.Length == 0)
            {
                warnings.Add(
                    $"invalid edge at line {reader.LineNumber}: '{DisplayWidth.Clip(line)}'"
                );
                continue;
            }
            var widthA = DisplayWidth.Of(a);
            var widthB = DisplayWidth.Of(b);
            if (widthA + widthB + FlowchartArrowColumns > maxWidth)
            {
                warnings.Add("diagram wider than available width");
                return [];
            }
            result.Add(
                row.Clear()
                    .Append(FlowchartHead)
                    .Append(a)
                    .Append(FlowchartJoint)
                    .Append(b)
                    .Append(FlowchartTail)
                    .ToString()
            );
            // measured off the template pieces themselves, so this stays the
            // width of the row that was just built whatever the template is
            var rowWidth = headWidth + widthA + jointWidth + widthB + tailWidth;
            if (rowWidth > widest)
                widest = rowWidth;
        }
        return [.. result];
    }

    private static string[] RenderSequence(
        string text,
        int maxWidth,
        List<string> warnings,
        out int widest
    )
    {
        var arrowWidth = DisplayWidth.Of(SequenceArrow);
        var labelGapWidth = DisplayWidth.Of(SequenceLabelGap);
        var headerGapWidth = DisplayWidth.Of(SequenceHeaderGap);
        var result = new List<string>();
        var participants = new List<string>();
        var row = new StringBuilder(32);
        var header = new StringBuilder(32);
        widest = 0;
        var reader = new LineReader(text);
        while (reader.MoveNext(out var raw))
        {
            var line = raw.Trim();
            if (line.Length == 0 || StartsWith(line, SequenceHeaderToken))
                continue;
            if (StartsWith(line, ParticipantToken))
            {
                var name = line[ParticipantToken.Length..].Trim();
                if (name.Length > 0 && !Contains(participants, name))
                    participants.Add(name.ToString());
                continue;
            }
            var arrowIndex = line.IndexOf(SequenceArrowToken);
            if (arrowIndex > 0)
            {
                var a = line[..arrowIndex].Trim();
                var rest = line[(arrowIndex + SequenceArrowToken.Length)..];
                var colonIndex = rest.IndexOf(':');
                var b = (colonIndex >= 0 ? rest[..colonIndex] : rest).Trim();
                var label = colonIndex >= 0 ? rest[(colonIndex + 1)..].Trim() : default;
                if (a.Length == 0 || b.Length == 0)
                {
                    warnings.Add(
                        $"invalid message at line {reader.LineNumber}: '{DisplayWidth.Clip(line)}'"
                    );
                    continue;
                }
                if (!Contains(participants, a))
                    participants.Add(a.ToString());
                if (!Contains(participants, b))
                    participants.Add(b.ToString());
                var widthA = DisplayWidth.Of(a);
                var widthB = DisplayWidth.Of(b);
                var rowWidth = widthA + arrowWidth + widthB;
                row.Clear().Append(a).Append(SequenceArrow).Append(b);
                if (label.Length > 0)
                {
                    row.Append(SequenceLabelGap).Append(label);
                    rowWidth += labelGapWidth + DisplayWidth.Of(label);
                }
                if (rowWidth > maxWidth)
                {
                    warnings.Add("diagram wider than available width");
                    return [];
                }
                result.Add(row.ToString());
                if (rowWidth > widest)
                    widest = rowWidth;
                continue;
            }
            warnings.Add(
                $"unsupported sequence line {reader.LineNumber}: '{DisplayWidth.Clip(line)}'"
            );
        }
        if (participants.Count > 0)
        {
            header.Clear();
            var headerWidth = 0;
            for (var i = 0; i < participants.Count; i++)
            {
                if (i > 0)
                {
                    header.Append(SequenceHeaderGap);
                    headerWidth += headerGapWidth;
                }
                header.Append(participants[i]);
                headerWidth += DisplayWidth.Of(participants[i]);
            }
            if (headerWidth > maxWidth)
            {
                warnings.Add("diagram wider than available width");
                return [];
            }
            result.Insert(0, header.ToString());
            if (headerWidth > widest)
                widest = headerWidth;
        }
        return [.. result];
    }

    /// <summary>Drops a leading <c>|edge label|</c> so it is not printed as a node name.</summary>
    private static ReadOnlySpan<char> StripEdgeLabel(ReadOnlySpan<char> s)
    {
        if (s.Length == 0 || s[0] != '|')
            return s;
        var end = s[1..].IndexOf('|');
        return end < 0 ? s : s[(end + 2)..].Trim();
    }

    private static bool StartsWith(ReadOnlySpan<char> line, string prefix) =>
        line.StartsWith(prefix.AsSpan(), StringComparison.Ordinal);

    private static bool Contains(List<string> names, ReadOnlySpan<char> name)
    {
        foreach (var existing in names)
        {
            if (name.SequenceEqual(existing))
                return true;
        }
        return false;
    }

    private static MermaidArt Fallback(string text, int maxWidth, List<string> warnings)
    {
        // source lines are already control-character free (Render cleans them)
        var rows = new List<string>();
        var widest = 0;
        var reader = new LineReader(text);
        while (reader.MoveNext(out var line))
        {
            var columns = DisplayWidth.Of(line);
            string row;
            if (columns <= maxWidth)
            {
                row = line.ToString();
            }
            else
            {
                row = DisplayWidth.Truncate(line, maxWidth);
                columns = DisplayWidth.Of(row);
            }
            rows.Add(row);
            if (columns > widest)
                widest = columns;
        }
        return new MermaidArt([.. rows], widest, warnings);
    }

    /// <summary>
    /// Walks the sanitized source line by line without materializing it: the
    /// same lines, in the same order, as <c>text.Split('\n')</c> — including the
    /// empty last line a trailing newline produces, and the single empty line an
    /// empty source produces — with no array and no substring per line.
    /// </summary>
    private ref struct LineReader
    {
        private readonly string _text;
        private int _position;

        public LineReader(string text)
        {
            _text = text;
            _position = 0;
            LineNumber = 0;
        }

        /// <summary>1-based number of the line last returned, for warnings.</summary>
        public int LineNumber { get; private set; }

        public bool MoveNext(out ReadOnlySpan<char> line)
        {
            if (_position > _text.Length)
            {
                line = default;
                return false;
            }
            var newline = _text.IndexOf('\n', _position);
            LineNumber++;
            if (newline < 0)
            {
                line = _text.AsSpan(_position);
                _position = _text.Length + 1;
            }
            else
            {
                line = _text.AsSpan(_position, newline - _position);
                _position = newline + 1;
            }
            return true;
        }
    }
}
