namespace PicoTui.Screen;

public static class AnsiEncoder
{
    public const string SgrReset = "\x1b[0m";

    /// <summary>
    /// Encodes one screen line into the exact byte sequence the terminal should
    /// receive. Written in a single pass straight into the result buffer: no
    /// per-cell string and no per-style-change list is built in between.
    /// </summary>
    public static string EncodeLine(Line line, bool clearToEnd)
    {
        // No reserved capacity for the SGRs: a capacity that is too large costs
        // more than doubling (the buffer is copied anyway), and a default-styled
        // line — the common case — is exactly Width + reset + clear-to-end.
        var sb = new StringBuilder(line.Cells.Length + 16);
        Style? active = null;
        Span<char> rune = stackalloc char[2];
        foreach (var cell in line.Cells)
        {
            if (cell.Continuation)
                continue; // second column of a wide rune — the rune itself was already emitted
            if (cell.Style != active)
            {
                sb.Append(SgrReset);
                AppendSgr(sb, cell.Style);
                active = cell.Style;
            }
            AppendRune(sb, cell.Rune, rune);
        }
        if (active is not null)
            sb.Append(SgrReset);
        if (clearToEnd)
            sb.Append("\x1b[K");
        return sb.ToString();
    }

    public static string WrapSynchronized(string body) => $"\x1b[?2026h{body}\x1b[?2026l";

    /// <summary>
    /// Appends one code point through a two-char scratch span instead of
    /// <c>char.ConvertFromUtf32</c>, which allocates a string per cell. Anything
    /// that is not a valid rune (0 included) becomes a space, as before.
    /// </summary>
    private static void AppendRune(StringBuilder sb, int rune, Span<char> scratch)
    {
        if (rune > 0 && Rune.IsValid(rune) && new Rune(rune).TryEncodeToUtf16(scratch, out var written))
            sb.Append(scratch[..written]);
        else
            sb.Append(' ');
    }

    /// <summary>
    /// Appends the SGR for <paramref name="s"/> — codes joined with ';', the
    /// empty string for the default style (the caller already emitted the reset).
    /// </summary>
    private static void AppendSgr(StringBuilder sb, Style s)
    {
        if (!s.Bold && !s.Italic && !s.Underline && !s.Reverse && s.Fg is null && s.Bg is null)
            return;
        sb.Append("\x1b[");
        var first = true;
        if (s.Bold)
            AppendCode(sb, '1', ref first);
        if (s.Italic)
            AppendCode(sb, '3', ref first);
        if (s.Underline)
            AppendCode(sb, '4', ref first);
        if (s.Reverse)
            AppendCode(sb, '7', ref first);
        if (s.Fg is { } fg)
            AppendColor(sb, 38, fg, ref first);
        if (s.Bg is { } bg)
            AppendColor(sb, 48, bg, ref first);
        sb.Append('m');
    }

    private static void AppendCode(StringBuilder sb, char code, ref bool first)
    {
        if (!first)
            sb.Append(';');
        first = false;
        sb.Append(code);
    }

    /// <summary>Truecolor selector: <c>38;2;r;g;b</c> / <c>48;2;r;g;b</c>.</summary>
    private static void AppendColor(StringBuilder sb, int layer, in RgbColor c, ref bool first)
    {
        if (!first)
            sb.Append(';');
        first = false;
        sb.Append(layer)
            .Append(';')
            .Append('2')
            .Append(';')
            .Append((int)c.R)
            .Append(';')
            .Append((int)c.G)
            .Append(';')
            .Append((int)c.B);
    }
}
