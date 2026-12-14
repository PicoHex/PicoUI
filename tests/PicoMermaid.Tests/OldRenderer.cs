namespace PicoMermaid.Tests;

/// <summary>
/// FROZEN copy of the renderer as it stood before the one-pass rewrite (P4), kept
/// verbatim — same control-character hygiene, same per-line <c>Split</c>, same
/// three width passes — so the equivalence gate can compare the current
/// implementation against the answer that shipped.
/// <para>
/// Do not fix, tidy or optimise anything in this file: its only job is to be the
/// old answer, and an edit here silently weakens both
/// <see cref="Equivalence_OldRenderer"/> and the allocation guard that proves
/// itself against it. Only the type names were renamed mechanically
/// (<c>Mermaid</c> → <c>OldRenderer</c>, <c>MermaidArt</c> → <c>OldArt</c>,
/// <c>DisplayWidth</c> → <c>OldWidth</c>) because the frozen copy shares the
/// test assembly with the real one.
/// </para>
/// </summary>
/// <summary>
/// Terminal column math and text hygiene for the renderer.
/// <para>
/// The width model is the one the terminal front-end actually rasterizes with:
/// <c>PicoTui.Input.WidthTable</c> (<c>src/PicoTui/Input/WidthTable.cs</c>, used
/// by <c>PicoTui/Screen/ScreenBuffer.cs</c>), i.e. iterate by rune, count zero
/// for combining marks / format controls, two for East-Asian wide+fullwidth
/// ranges and emoji, one otherwise. It is duplicated here on purpose:
/// <c>PicoTui</c> already references <c>PicoMermaid</c>, so reusing that type
/// would be a circular dependency, and <c>PicoMermaid</c> is published as a
/// zero-dependency package.
/// </para>
/// </summary>
internal static class OldWidth
{
    /// <summary>Upper bound for a piece of caller input echoed in a warning.</summary>
    internal const int EchoLimit = 120;

    /// <summary>Display columns consumed by <paramref name="s"/>.</summary>
    internal static int Of(string s)
    {
        var width = 0;
        foreach (var rune in s.EnumerateRunes())
            width += Columns(rune.Value);
        return width;
    }

    /// <summary>
    /// Hard truncation to at most <paramref name="max"/> display columns; never
    /// splits a rune (so never splits a UTF-16 surrogate pair or a grapheme's
    /// base char from its combining marks). Zero-width runes are kept: they cost
    /// no columns.
    /// </summary>
    internal static string Truncate(string s, int max)
    {
        if (max <= 0)
            return "";
        if (Of(s) <= max)
            return s;
        var sb = new StringBuilder(s.Length);
        var width = 0;
        foreach (var rune in s.EnumerateRunes())
        {
            var columns = Columns(rune.Value);
            if (width + columns > max)
                break;
            sb.Append(rune);
            width += columns;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Drops C0/C1 control characters (0x00-0x1F, 0x7F-0x9F) so that no ANSI
    /// escape, bell, backspace or bare CR reaches a consumer that writes rows
    /// straight to a terminal. <c>\n</c> and <c>\t</c> are structural and kept.
    /// </summary>
    internal static string Clean(string s)
    {
        var dirty = false;
        foreach (var c in s)
        {
            if (IsDropped(c))
            {
                dirty = true;
                break;
            }
        }
        if (!dirty)
            return s;

        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (!IsDropped(c))
                sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Single-line, control-free, display-width-bounded echo of caller input.</summary>
    internal static string Clip(string s)
    {
        var flat = Clean(s).Replace('\n', ' ').Replace('\t', ' ');
        if (Of(flat) <= EchoLimit)
            return flat;
        return Truncate(flat, EchoLimit - 1) + "…";
    }

    private static bool IsDropped(char c) => c is not '\n' and not '\t' && char.IsControl(c);

    /// <summary>Columns for one rune: zero for format controls/marks, two for wide runes.</summary>
    private static int Columns(int rune) =>
        IsZeroWidth(rune) ? 0
        : IsWide(rune) ? 2
        : 1;

    internal static bool IsWide(int c) =>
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

    internal static bool IsCombining(int c) =>
        c
            is >= 0x0300
                and <= 0x036f
                or >= 0x1ab0
                and <= 0x1aff
                or >= 0x20d0
                and <= 0x20ff
                or >= 0xfe20
                and <= 0xfe2f;

    /// <summary>
    /// Zero-width runes: combining marks plus the format controls that must not
    /// consume a cell — joiners, zero-width spaces, LRM/RLM, word joiner, BOM and
    /// the variation selectors (including the supplementary plane).
    /// </summary>
    internal static bool IsZeroWidth(int c) =>
        IsCombining(c)
        || c is 0x200B or 0x200C or 0x200D or 0x200E or 0x200F or 0x2060 or 0xFEFF
        || c is >= 0xFE00 and <= 0xFE0F
        || c is >= 0xE0100 and <= 0xE01EF;
}

internal static class OldRenderer
{
    /// <summary>Fixed columns of the flowchart row template <c>"[a] ──▶ [b]"</c>.</summary>
    private const int FlowchartArrowColumns = 9;

    /// <summary>
    /// Renders a Mermaid subset to terminal rows.
    /// <para>
    /// Widths are terminal display columns (see <see cref="OldWidth"/>), not
    /// UTF-16 length, so wide (CJK/fullwidth/emoji) labels are measured the way
    /// the terminal rasterizes them. Caller input is sanitized first: C0/C1
    /// control characters (ESC/OSC/BEL/CR/…) are removed from <c>source</c>
    /// before parsing, so neither <see cref="OldArt.Rows"/> nor
    /// <see cref="OldArt.Warnings"/> can carry a terminal escape sequence.
    /// Anything the renderer cannot draw is reported in
    /// <see cref="OldArt.Warnings"/> — never dropped silently — and a diagram
    /// that produces no row at all degrades to the (width-clipped) source text.
    /// </para>
    /// </summary>
    /// <returns>Rows that are all at most <paramref name="maxWidth"/> columns wide.</returns>
    internal static OldArt Render(string source, int maxWidth)
    {
        maxWidth = Math.Max(0, maxWidth); // callers may hand us a computed 0/negative width
        var warnings = new List<string>();
        var lines = OldWidth.Clean(source).Split('\n');
        var diagram = lines.Length > 0 ? lines[0].Trim() : "";
        if (
            !diagram.StartsWith("flowchart", StringComparison.Ordinal)
            && !diagram.StartsWith("graph", StringComparison.Ordinal)
            && !diagram.StartsWith("sequenceDiagram", StringComparison.Ordinal)
        )
        {
            warnings.Add($"unsupported diagram type: '{OldWidth.Clip(diagram)}'");
            return Fallback(lines, maxWidth, warnings);
        }

        var rows = diagram.StartsWith("sequenceDiagram", StringComparison.Ordinal)
            ? RenderSequence(lines, maxWidth, warnings)
            : RenderFlowchart(lines, maxWidth, warnings);
        // "we drew nothing" always degrades — independent of whether a warning
        // happened to be recorded on the way.
        if (rows.Length == 0)
            return Fallback(lines, maxWidth, warnings);
        if (rows.Any(r => OldWidth.Of(r) > maxWidth))
        {
            warnings.Add("diagram wider than available width");
            return Fallback(lines, maxWidth, warnings);
        }
        return new OldArt(rows, Width(rows), warnings);
    }

    private static string[] RenderFlowchart(string[] lines, int maxWidth, List<string> warnings)
    {
        var result = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (
                line.Length == 0
                || line.StartsWith("flowchart", StringComparison.Ordinal)
                || line.StartsWith("graph", StringComparison.Ordinal)
            )
                continue;
            var parts = line.Split("-->", StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
            {
                // single nodes (A[Start]), subgraph/end, ==> / -.->, chains
                // (A --> B --> C), style/classDef/note/click…: not renderable,
                // so say so instead of silently emitting an incomplete diagram.
                warnings.Add($"unsupported flowchart line {i + 1}: '{OldWidth.Clip(line)}'");
                continue;
            }
            var a = parts[0].Trim();
            var b = StripEdgeLabel(parts[1].Trim());
            if (a.Length == 0 || b.Length == 0)
            {
                warnings.Add($"invalid edge at line {i + 1}: '{OldWidth.Clip(line)}'");
                continue;
            }
            var width = OldWidth.Of(a) + OldWidth.Of(b) + FlowchartArrowColumns;
            if (width > maxWidth)
            {
                warnings.Add("diagram wider than available width");
                return [];
            }
            result.Add($"[{a}] ──▶ [{b}]");
        }
        return [.. result];
    }

    private static string[] RenderSequence(string[] lines, int maxWidth, List<string> warnings)
    {
        var result = new List<string>();
        var participants = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("sequenceDiagram", StringComparison.Ordinal))
                continue;
            if (line.StartsWith("participant ", StringComparison.Ordinal))
            {
                var name = line["participant ".Length..].Trim();
                if (name.Length > 0 && !participants.Contains(name))
                    participants.Add(name);
                continue;
            }
            var arrowIdx = line.IndexOf("->>", StringComparison.Ordinal);
            if (arrowIdx > 0)
            {
                var a = line[..arrowIdx].Trim();
                var rest = line[(arrowIdx + 3)..];
                var colonIdx = rest.IndexOf(':', StringComparison.Ordinal);
                var b = (colonIdx >= 0 ? rest[..colonIdx] : rest).Trim();
                var label = colonIdx >= 0 ? rest[(colonIdx + 1)..].Trim() : "";
                if (a.Length == 0 || b.Length == 0)
                {
                    warnings.Add($"invalid message at line {i + 1}: '{OldWidth.Clip(line)}'");
                    continue;
                }
                if (!participants.Contains(a))
                    participants.Add(a);
                if (!participants.Contains(b))
                    participants.Add(b);
                var row = label.Length > 0 ? $"{a} ──▶ {b}  {label}" : $"{a} ──▶ {b}";
                if (OldWidth.Of(row) > maxWidth)
                {
                    warnings.Add("diagram wider than available width");
                    return [];
                }
                result.Add(row);
                continue;
            }
            warnings.Add($"unsupported sequence line {i + 1}: '{OldWidth.Clip(line)}'");
        }
        if (participants.Count > 0)
        {
            var header = string.Join("   ", participants);
            if (OldWidth.Of(header) > maxWidth)
            {
                warnings.Add("diagram wider than available width");
                return [];
            }
            result.Insert(0, header);
        }
        return [.. result];
    }

    /// <summary>Drops a leading <c>|edge label|</c> so it is not printed as a node name.</summary>
    private static string StripEdgeLabel(string s)
    {
        if (!s.StartsWith('|'))
            return s;
        var end = s.IndexOf('|', 1);
        return end < 0 ? s : s[(end + 1)..].Trim();
    }

    private static OldArt Fallback(string[] lines, int maxWidth, List<string> warnings)
    {
        // source lines are already control-character free (Render cleans them)
        var rows = lines.Select(l => OldWidth.Truncate(l, maxWidth)).ToArray();
        return new OldArt(rows, Width(rows), warnings);
    }

    private static int Width(string[] rows) => rows.Length == 0 ? 0 : rows.Max(OldWidth.Of);
}

internal sealed record OldArt(string[] Rows, int Width, IReadOnlyList<string> Warnings);
