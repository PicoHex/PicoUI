namespace PicoMarkdown.Parsing;

internal static class BlockParser
{
    private const int MaxBlockDepth = 32;

    private sealed record ListRow(
        int Indent,
        bool Ordered,
        int StartNumber,
        string Content,
        int Line
    );

    public static BlockParseResult Parse(string source) => ParseBlocks(source, 0);

    private static BlockParseResult ParseBlocks(string source, int depth)
    {
        ReadOnlySpan<char> src = source;
        var blocks = new List<BlockNode>();

        if (depth > MaxBlockDepth)
        {
            // bomb guard: stop recursing; emit the remainder as literal paragraphs
            var bomb = new SourceLines(src);
            do
            {
                var bombText = bomb.Current.Trim();
                if (bombText.Length > 0)
                    blocks.Add(
                        new Paragraph(InlineParser.Parse(bombText.ToString()))
                        {
                            StartLine = bomb.Index,
                            EndLine = bomb.Index,
                        }
                    );
            } while (bomb.MoveNext());
            return new BlockParseResult(blocks, 0);
        }

        var lines = new SourceLines(src);
        var listRows = new List<ListRow>();
        var inList = false;
        var lastStableLine = 0;

        // The paragraph under construction, held as offsets into the source instead of one
        // string per line. Every line of a paragraph is contiguous with its neighbours — any
        // line that is not a paragraph line flushes the paragraph before it is consumed — so
        // its text is the source slice from the first character of its first line to the last
        // character of its last line, '\n' separators and all. Materialised once, at the flush.
        var paraStart = 0; // StartLine of the pending paragraph
        var paraTextStart = -1; // source offset of its first character (-1 = none pending)
        var paraTextEnd = 0; // source offset just past its last character

        string? fenceMarker = null;
        string? fenceLang = null;
        var code = new SourceRuns();
        var fenceStart = 0;

        // Index of the last line that carries content (trailing blank lines ignored). Computed
        // lazily: only a backtick-only line shorter than the opening marker has to know whether
        // it sits at the streaming tail. -1 = not computed yet.
        var lastContentLine = -1;

        do
        {
            var line = lines.Current;
            var i = lines.Index;

            if (fenceMarker is not null)
            {
                var trimmed = line.Trim();
                if (IsClosingFence(trimmed, fenceMarker))
                {
                    blocks.Add(
                        new FencedCode(fenceLang ?? "", code.Text(src))
                        {
                            StartLine = fenceStart,
                            EndLine = i,
                        }
                    );
                    fenceMarker = null;
                    fenceLang = null;
                    code.Clear();
                    lastStableLine = i; // closing fence = stability point
                }
                else if (IsPartialClosingFence(trimmed, fenceMarker))
                {
                    if (lastContentLine < 0)
                        lastContentLine = LastContentLineIndex(src);
                    // A backtick-only line shorter than the opening marker is only the streaming
                    // tail of a closing fence when it sits at or after the last content line;
                    // anywhere else it is ordinary code content (02-H1).
                    if (i < lastContentLine)
                        code.Add(lines.Start, lines.End);
                }
                else
                {
                    code.Add(lines.Start, lines.End);
                }
                continue;
            }

            if (IsHr(line))
            {
                FlushParagraph(blocks, source, ref paraTextStart, paraTextEnd, paraStart, i - 1);
                if (inList)
                {
                    blocks.Add(BuildList(listRows, depth));
                    listRows.Clear();
                    inList = false;
                }
                blocks.Add(new Hr { StartLine = i, EndLine = i });
                lastStableLine = i; // hr closes on its own line
                continue;
            }

            if (
                TryParseListLine(
                    line,
                    out var indent,
                    out var ordered,
                    out var startNumber,
                    out var content
                )
            )
            {
                // a paragraph immediately before a list is emitted first (source order)
                FlushParagraph(blocks, source, ref paraTextStart, paraTextEnd, paraStart, i - 1);
                if (!inList)
                {
                    listRows.Clear();
                    inList = true;
                }
                listRows.Add(new ListRow(indent, ordered, startNumber, content, i));
                continue;
            }

            // a blank or non-list line ends the group; blank lines inside a loose
            // list are skipped (stay in the group) rather than closing it
            var blank = line.Trim().Length == 0;
            if (inList && !blank)
            {
                blocks.Add(BuildList(listRows, depth));
                listRows.Clear();
                inList = false;
                lastStableLine = i - 1; // the blank line that terminated the list
            }

            if (blank)
            {
                FlushParagraph(blocks, source, ref paraTextStart, paraTextEnd, paraStart, i - 1);
                lastStableLine = i; // blank line closes the paragraph
                continue;
            }

            if (TryParseHeading(line, i, out var heading))
            {
                FlushParagraph(blocks, source, ref paraTextStart, paraTextEnd, paraStart, i - 1);
                blocks.Add(heading);
                lastStableLine = i; // heading closes on its own line
                continue;
            }

            if (TryParseFenceOpen(line, out fenceMarker, out fenceLang))
            {
                FlushParagraph(blocks, source, ref paraTextStart, paraTextEnd, paraStart, i - 1);
                fenceStart = i;
                continue; // open fence: NO stability advance
            }

            if (line.TrimStart().StartsWith('>'))
            {
                FlushParagraph(blocks, source, ref paraTextStart, paraTextEnd, paraStart, i - 1);
                var quote = new StringBuilder();
                AppendJoinedLine(quote, StripQuote(line));
                while (lines.TryPeekNext(out var quoted) && quoted.TrimStart().StartsWith('>'))
                {
                    lines.Advance();
                    AppendJoinedLine(quote, StripQuote(quoted));
                }
                blocks.Add(
                    new BlockQuote(ParseBlocks(JoinedText(quote), depth + 1).Blocks)
                    {
                        StartLine = i,
                        EndLine = lines.Index,
                    }
                );
                lastStableLine = lines.Index;
                continue;
            }

            // Table look-ahead runs LAST, after fence/HR/heading/quote/list recognition
            // claimed the line: otherwise "```" followed by "|---|" is taken for a table
            // header and the fence disappears (02-H3).
            if (lines.TryPeekNext(out var separator) && IsTableSeparator(separator))
            {
                FlushParagraph(blocks, source, ref paraTextStart, paraTextEnd, paraStart, i - 1);
                var tableStart = i;
                var rows = new List<TableRow> { new(ParseCells(line), IsHeader: true) };
                lines.Advance(); // the separator line: never rendered, only its absence matters
                var lastTableLine = lines.Index;
                while (
                    lines.TryPeekNext(out var row)
                    && row.Trim().Length > 0
                    && !IsTableSeparator(row)
                )
                {
                    lines.Advance();
                    rows.Add(new TableRow(ParseCells(row), IsHeader: false));
                    lastTableLine = lines.Index;
                }
                blocks.Add(new Table(rows) { StartLine = tableStart, EndLine = lastTableLine });
                // Only a terminating blank line (or another separator line) makes the
                // table final. At EOF it can still grow, so no stability advance — the
                // same rule the unclosed-fence and trailing-paragraph branches use (02-H4).
                if (lines.HasNext)
                    lastStableLine = lastTableLine;
                continue;
            }

            if (paraTextStart < 0)
            {
                paraStart = i;
                paraTextStart = lines.Start;
            }
            paraTextEnd = lines.End;
        } while (lines.MoveNext());

        if (inList)
        {
            blocks.Add(BuildList(listRows, depth));
            listRows.Clear();
            inList = false;
        }

        if (fenceMarker is not null)
        {
            blocks.Add(
                new FencedCode(fenceLang ?? "", code.Text(src))
                {
                    StartLine = fenceStart,
                    EndLine = lines.Index,
                }
            );
            // unclosed fence: NO stability advance
        }
        else
        {
            FlushParagraph(blocks, source, ref paraTextStart, paraTextEnd, paraStart, lines.Index);
            // trailing paragraph without a blank line: NOT stable
        }

        // If the document ended cleanly (last line blank or empty doc), advance
        // to the final line index.
        if (fenceMarker is null && (lines.Index == 0 || lines.Current.Trim().Length == 0))
            lastStableLine = Math.Max(lastStableLine, lines.Index);

        return new BlockParseResult(blocks, lastStableLine);
    }

    /// <summary>
    /// The last line that carries content, ignoring trailing blank lines — the line the
    /// pre-span parser found by walking the line array backwards.
    /// </summary>
    private static int LastContentLineIndex(ReadOnlySpan<char> source)
    {
        var lines = new SourceLines(source);
        var last = 0;
        do
        {
            if (lines.Current.Trim().Length != 0)
                last = lines.Index;
        } while (lines.MoveNext());
        return last;
    }

    private static ReadOnlySpan<char> StripQuote(ReadOnlySpan<char> line)
    {
        var trimmed = line.TrimStart();
        var body = trimmed[1..];
        return body.StartsWith(' ') ? body[1..] : body;
    }

    private static bool IsTableSeparator(ReadOnlySpan<char> line)
    {
        var trimmed = line.Trim();
        if (!trimmed.StartsWith('|'))
            return false;
        var body = trimmed.Trim('|').Trim();
        if (body.Length == 0)
            return false;
        var start = 0;
        while (true)
        {
            var bar = body[start..].IndexOf('|');
            var part = bar < 0 ? body[start..] : body[start..(start + bar)];
            if (part.Trim().Trim("-:").Length != 0)
                return false;
            if (bar < 0)
                return true;
            start += bar + 1;
        }
    }

    private static List<TableCell> ParseCells(ReadOnlySpan<char> line)
    {
        var body = line.Trim().Trim('|');
        var cells = new List<TableCell>();
        var start = 0;
        while (true)
        {
            var bar = body[start..].IndexOf('|');
            var cell = bar < 0 ? body[start..] : body[start..(start + bar)];
            cells.Add(new TableCell(InlineParser.Parse(cell.Trim().ToString())));
            if (bar < 0)
                return cells;
            start += bar + 1;
        }
    }

    private static bool IsHr(ReadOnlySpan<char> line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length < 3)
            return false;
        var ch = trimmed[0];
        if (ch is not ('-' or '*' or '_'))
            return false;
        foreach (var c in trimmed)
            if (c != ch && c != ' ')
                return false;
        return true;
    }

    private static bool TryParseListLine(
        ReadOnlySpan<char> line,
        out int indent,
        out bool ordered,
        out int startNumber,
        out string content
    )
    {
        indent = 0;
        ordered = false;
        startNumber = 0;
        content = "";
        var trimmed = line.TrimStart();
        indent = line.Length - trimmed.Length;
        if (trimmed.Length == 0)
            return false;

        // unordered: '-', '*', '+' followed by whitespace (CommonMark: "-x" is not a marker)
        if (trimmed[0] is '-' or '*' or '+')
        {
            if (trimmed.Length > 1 && char.IsWhiteSpace(trimmed[1]))
            {
                content = trimmed[2..].Trim().ToString();
                return true;
            }
            return false;
        }

        // ordered: N. or N) followed by whitespace
        var digits = 0;
        while (digits < trimmed.Length && char.IsDigit(trimmed[digits]))
            digits++;
        if (
            digits > 0
            && digits < trimmed.Length
            && trimmed[digits] is '.' or ')'
            && trimmed.Length > digits + 1
            && char.IsWhiteSpace(trimmed[digits + 1])
        )
        {
            ordered = true;
            startNumber = int.TryParse(trimmed[..digits], out var n) ? n : 1;
            content = trimmed[(digits + 2)..].Trim().ToString();
            return true;
        }
        return false;
    }

    private static List BuildList(List<ListRow> rows, int depth)
    {
        if (depth > MaxBlockDepth) // bomb guard: bail out to flat text
        {
            return new List(
                rows[0].Ordered,
                rows[0].StartNumber,
                rows.Select(r =>
                        (ListItem)
                            new ListItem([
                                new Paragraph(InlineParser.Parse(r.Content))
                                {
                                    StartLine = r.Line,
                                    EndLine = r.Line,
                                },
                            ])
                            {
                                StartLine = r.Line,
                                EndLine = r.Line,
                            }
                    )
                    .ToList()
            )
            {
                StartLine = rows[0].Line,
                EndLine = rows[^1].Line,
            };
        }
        var items = new List<ListItem>();
        var i = 0;
        while (i < rows.Count)
        {
            var row = rows[i];
            var blocks = new List<BlockNode>
            {
                new Paragraph(InlineParser.Parse(row.Content))
                {
                    StartLine = row.Line,
                    EndLine = row.Line,
                },
            };
            var j = i + 1;
            if (j < rows.Count && rows[j].Indent > row.Indent)
            {
                var nested = new List<ListRow>();
                while (j < rows.Count && rows[j].Indent > row.Indent)
                {
                    nested.Add(rows[j]);
                    j++;
                }
                blocks.Add(BuildList(nested, depth + 1));
            }
            items.Add(new ListItem(blocks) { StartLine = row.Line, EndLine = rows[j - 1].Line });
            i = j;
        }
        var first = rows[0];
        return new List(first.Ordered, first.StartNumber, items)
        {
            StartLine = rows[0].Line,
            EndLine = rows[^1].Line,
        };
    }

    private static bool TryParseFenceOpen(
        ReadOnlySpan<char> line,
        out string? marker,
        out string? lang
    )
    {
        marker = null;
        lang = null;
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith("```"))
        {
            var ticks = 0;
            while (ticks < trimmed.Length && trimmed[ticks] == '`')
                ticks++;
            marker = new string('`', ticks);
            lang = trimmed[ticks..].Trim().ToString();
            return true;
        }
        return false;
    }

    private static bool IsClosingFence(ReadOnlySpan<char> trimmed, ReadOnlySpan<char> marker) =>
        trimmed.Length >= marker.Length
        && trimmed.StartsWith(marker)
        && trimmed.Trim('`').Length == 0;

    private static bool IsPartialClosingFence(
        ReadOnlySpan<char> trimmed,
        ReadOnlySpan<char> marker
    ) => trimmed.StartsWith('`') && trimmed.Trim('`').Length == 0 && trimmed.Length < marker.Length;

    private static bool TryParseHeading(ReadOnlySpan<char> line, int lineIndex, out Heading heading)
    {
        heading = null!;
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] != '#')
            return false;

        var level = 0;
        while (level < trimmed.Length && trimmed[level] == '#' && level < 6)
            level++;
        if (level == 0 || level >= trimmed.Length)
            return false;
        if (trimmed[level] != ' ')
            return false;

        var text = trimmed[(level + 1)..].Trim();
        heading = new Heading(level, InlineParser.Parse(text.ToString()))
        {
            StartLine = lineIndex,
            EndLine = lineIndex,
        };
        return true;
    }

    /// <summary>
    /// Emits the paragraph whose text is <c>source[textStart..textEnd)</c>. The two offsets are
    /// the only state the paragraph needs: the '\n' separators between its lines are already in
    /// the source, so joining is a slice, not a walk over one string per line.
    /// <para>
    /// The slice is taken with <see cref="string.Substring(int, int)"/> rather than off a span,
    /// because a document with no line break at all is one paragraph that IS the source:
    /// <c>Substring</c> returns that instance instead of copying it, which is what the old
    /// <c>Split('\n')</c> did too (it hands back the original string when there is nothing to
    /// split). A 1 MB single paragraph therefore still costs one parse, not one extra 1 MB copy.
    /// </para>
    /// </summary>
    private static void FlushParagraph(
        List<BlockNode> blocks,
        string source,
        ref int textStart,
        int textEnd,
        int startLine,
        int endLine
    )
    {
        if (textStart < 0)
            return;
        blocks.Add(
            new Paragraph(InlineParser.Parse(source.Substring(textStart, textEnd - textStart)))
            {
                StartLine = startLine,
                EndLine = endLine,
            }
        );
        textStart = -1;
    }

    private static void AppendJoinedLine(StringBuilder builder, ReadOnlySpan<char> line) =>
        builder.Append('\n').Append(line);

    /// <summary>The '\n'-joined text of the lines appended by
    /// <see cref="AppendJoinedLine"/>: every line contributes its leading separator, so the
    /// separator of the first one is dropped. Empty buffer = empty text.</summary>
    private static string JoinedText(StringBuilder builder) =>
        builder.Length == 0 ? "" : builder.ToString(1, builder.Length - 1);

    /// <summary>
    /// A forward-only view over the <c>\n</c>-separated lines of the source. Each line is a
    /// <see cref="ReadOnlySpan{T}"/> into the original text, so stepping over a line allocates
    /// nothing and a line's text costs a string only where a node stores one.
    /// <para>
    /// The view splits exactly like <c>string.Split('\n')</c>: a source with no separator is one
    /// line, and a trailing separator ends a final empty line.
    /// </para>
    /// </summary>
    private ref struct SourceLines
    {
        private readonly ReadOnlySpan<char> _source;
        private int _start;
        private int _end;

        public SourceLines(ReadOnlySpan<char> source)
        {
            _source = source;
            _start = 0;
            _end = EndOfLine(source, 0);
            Index = 0;
        }

        /// <summary>0-based index of the current line.</summary>
        public int Index { get; private set; }

        /// <summary>Offset of the current line's first character in the source.</summary>
        public readonly int Start => _start;

        /// <summary>Offset just past the current line's last character — the offset of its
        /// terminating <c>'\n'</c>, or the source length for the last line.</summary>
        public readonly int End => _end;

        public readonly ReadOnlySpan<char> Current => _source[_start.._end];

        public readonly bool HasNext => _end < _source.Length;

        public bool MoveNext()
        {
            if (!HasNext)
                return false;
            Advance();
            return true;
        }

        /// <summary>Steps to the next line. Only valid when <see cref="HasNext"/>.</summary>
        public void Advance()
        {
            _start = _end + 1;
            _end = EndOfLine(_source, _start);
            Index++;
        }

        /// <summary>The next line without consuming the current one.</summary>
        public readonly bool TryPeekNext(out ReadOnlySpan<char> line)
        {
            if (!HasNext)
            {
                line = default;
                return false;
            }
            var start = _end + 1;
            line = _source[start..EndOfLine(_source, start)];
            return true;
        }

        private static int EndOfLine(ReadOnlySpan<char> source, int start)
        {
            if (start >= source.Length)
                return source.Length;
            var newline = source[start..].IndexOf('\n');
            return newline < 0 ? source.Length : start + newline;
        }
    }

    /// <summary>
    /// The body of a fenced code block, held as offsets into the source instead of one string
    /// per code line. Two runs, because a code line can stop being contiguous with the previous
    /// one in exactly one situation: a partial closing fence at the streaming tail is trimmed
    /// from the content and the blank lines after it are still appended (02-H4). That skip can
    /// happen at most once — the line it skips is the last line that carries content, and every
    /// line after that one is blank, hence never a partial fence.
    /// </summary>
    private struct SourceRuns
    {
        private int _start;
        private int _end;
        private int _start2;
        private int _end2;

        public SourceRuns()
        {
            _start = -1;
            _end = 0;
            _start2 = -1;
            _end2 = 0;
        }

        /// <summary>Appends one source line: <paramref name="start"/> is the offset of its first
        /// character, <paramref name="end"/> the offset of its terminating <c>'\n'</c>.</summary>
        public void Add(int start, int end)
        {
            if (_start < 0)
            {
                _start = start;
                _end = end;
                return;
            }
            if (start == _end + 1) // contiguous with the previous line: one run
            {
                _end = end;
                return;
            }
            if (_start2 < 0)
                _start2 = start;
            _end2 = end;
        }

        public readonly string Text(ReadOnlySpan<char> source) =>
            _start < 0 ? ""
            : _start2 < 0 ? source[_start.._end].ToString()
            : string.Concat(source[_start.._end], "\n", source[_start2.._end2]);

        public void Clear()
        {
            _start = -1;
            _end = 0;
            _start2 = -1;
            _end2 = 0;
        }
    }
}
