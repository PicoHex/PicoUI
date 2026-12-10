namespace PicoTui.Tests.Screen;

/// <summary>
/// Byte-exact guards for <see cref="AnsiEncoder.EncodeLine"/>.
/// <para>Every expected string below was captured from the implementation as it
/// stood before the one-pass rewrite (git 2091d10), so a refactor that changes a
/// single emitted byte — a missing leading reset, a dropped <c>ESC[K</c>, an SGR
/// emitted when the style did not change — fails here instead of silently
/// corrupting every frame.</para>
/// </summary>
public sealed class AnsiEncoderByteExactTests
{
    private static readonly Style Bold = new() { Bold = true };
    private static readonly Style ItalicUnderline = new() { Italic = true, Underline = true };
    private static readonly Style Reverse = new() { Reverse = true };
    private static readonly Style Color = new()
    {
        Fg = new RgbColor(1, 2, 3),
        Bg = new RgbColor(250, 251, 252),
    };
    private static readonly Style All = new()
    {
        Bold = true,
        Italic = true,
        Underline = true,
        Reverse = true,
        Fg = new RgbColor(0, 128, 255),
        Bg = new RgbColor(9, 8, 7),
    };

    private static Line L(params Cell[] cells) => new() { Cells = cells };

    [Test]
    public async Task EmptyLine_NoClear_EmitsNothing()
    {
        await Assert.That(AnsiEncoder.EncodeLine(L(), clearToEnd: false)).IsEqualTo("");
    }

    [Test]
    public async Task EmptyLine_Clear_EmitsOnlyClearToEnd()
    {
        await Assert.That(AnsiEncoder.EncodeLine(L(), clearToEnd: true)).IsEqualTo("\x1b[K");
    }

    /// <summary>A default-styled cell still opens with a reset (the encoder emits
    /// reset + SGR on the first cell, SGR being empty for the default style) and
    /// closes with one, because a style was active.</summary>
    [Test]
    public async Task DefaultRun_Clear_ResetsBeforeAndAfter()
    {
        var line = L(new Cell('a', default), new Cell('b', default), new Cell('c', default));
        await Assert.That(AnsiEncoder.EncodeLine(line, clearToEnd: true))
            .IsEqualTo("\x1b[0mabc\x1b[0m\x1b[K");
    }

    [Test]
    public async Task BoldRunThenDefault_NoClear_EmitsOneSgrPerRun()
    {
        var line = L(new Cell('a', Bold), new Cell('b', Bold), new Cell('c', default));
        await Assert.That(AnsiEncoder.EncodeLine(line, clearToEnd: false))
            .IsEqualTo("\x1b[0m\x1b[1mab\x1b[0mc\x1b[0m");
    }

    /// <summary>Wide runes occupy two columns; their continuation cells must not
    /// emit anything (the en dash-per-rune text is emitted once per wide cell).</summary>
    [Test]
    public async Task WideRunes_NoClear_SkipsContinuationCells()
    {
        var line = L(
            new Cell('中', default),
            new Cell('中', default, Continuation: true),
            new Cell('文', default),
            new Cell('文', default, Continuation: true)
        );
        await Assert.That(AnsiEncoder.EncodeLine(line, clearToEnd: false))
            .IsEqualTo("\x1b[0m中文\x1b[0m");
    }

    /// <summary>A line of continuation cells only emits no text and no reset —
    /// nothing was ever active.</summary>
    [Test]
    public async Task ContinuationOnlyLine_Clear_EmitsNoSgr()
    {
        var line = L(new Cell('x', Bold, Continuation: true), new Cell('y', Color, Continuation: true));
        await Assert.That(AnsiEncoder.EncodeLine(line, clearToEnd: true)).IsEqualTo("\x1b[K");
    }

    [Test]
    public async Task MixedStyles_Clear_EmitsAnSgrPerStyleChange()
    {
        var line = L(
            new Cell('X', Bold),
            new Cell('y', ItalicUnderline),
            new Cell('Z', Color),
            new Cell('w', Reverse),
            new Cell(' ', default)
        );
        await Assert.That(AnsiEncoder.EncodeLine(line, clearToEnd: true))
            .IsEqualTo("\x1b[0m\x1b[1mX\x1b[0m\x1b[3;4my\x1b[0m\x1b[38;2;1;2;3;48;2;250;251;252mZ\x1b[0m\x1b[7mw\x1b[0m \x1b[0m\x1b[K");
    }

    [Test]
    public async Task EveryAttribute_NoClear_JoinsCodesInAStableOrder()
    {
        var line = L(new Cell('!', All));
        await Assert.That(AnsiEncoder.EncodeLine(line, clearToEnd: false))
            .IsEqualTo("\x1b[0m\x1b[1;3;4;7;38;2;0;128;255;48;2;9;8;7m!\x1b[0m");
    }

    /// <summary>Astral runes leave the encoder as a UTF-16 surrogate pair plus the
    /// skipped continuation cell.</summary>
    [Test]
    public async Task AstralRune_Clear_EncodesSurrogatePairOnce()
    {
        var line = L(
            new Cell(0x1F600, Bold),
            new Cell(0x1F600, Bold, Continuation: true),
            new Cell('a', Bold)
        );
        await Assert.That(AnsiEncoder.EncodeLine(line, clearToEnd: true))
            .IsEqualTo("\x1b[0m\x1b[1m\ud83d\ude00a\x1b[0m\x1b[K");
    }

    /// <summary>Code point 0 is not a renderable rune and must become a space
    /// rather than an exception or an empty string.</summary>
    [Test]
    public async Task InvalidRune_NoClear_BecomesASpace()
    {
        var line = L(new Cell(0, default), new Cell('a', default));
        await Assert.That(AnsiEncoder.EncodeLine(line, clearToEnd: false)).IsEqualTo("\x1b[0m a\x1b[0m");
    }

    [Test]
    public async Task StyleReturningToDefault_Clear_ResetsAgain()
    {
        var line = L(new Cell('a', Bold), new Cell('b', default), new Cell('c', Bold));
        await Assert.That(AnsiEncoder.EncodeLine(line, clearToEnd: true))
            .IsEqualTo("\x1b[0m\x1b[1ma\x1b[0mb\x1b[0m\x1b[1mc\x1b[0m\x1b[K");
    }
}
