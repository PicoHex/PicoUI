namespace PicoMermaid.Tests;

/// <summary>
/// Allocation guard for the one-pass renderer (P4). Rendering a 1000-edge
/// flowchart used to cost ~235 KB because every line became a substring, a
/// <c>string[]</c> from <c>Split("-->")</c>, and every row was measured twice
/// more; it now costs ~79 KB, i.e. the row strings themselves plus the list that
/// holds them.
/// <para>
/// The budget is 1.5x the current cost: high enough that a framework change or a
/// different string implementation cannot make it flap, low enough that the old
/// implementation cannot pass it — which
/// <see cref="TheBudgetWouldHaveFailedTheOldRenderer"/> proves against the frozen
/// copy rather than by assertion in a comment.
/// </para>
/// </summary>
public sealed class RenderAllocationGuard
{
    private const long BudgetBytes = 120 * 1024;

    [Test]
    public async Task ThousandEdges_RenderWithinTheAllocationBudget()
    {
        var source = Flowchart(1000);
        var warm = Mermaid.Render(source, 200);
        await Assert.That(warm.Rows.Length).IsEqualTo(1000);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var art = Mermaid.Render(source, 200);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(art.Rows.Length).IsEqualTo(1000);
        await Assert.That(art.Width).IsEqualTo(17);
        await Assert.That(allocated).IsLessThanOrEqualTo(BudgetBytes);
    }

    [Test]
    public async Task TheBudgetWouldHaveFailedTheOldRenderer()
    {
        var source = Flowchart(1000);
        var warm = OldRenderer.Render(source, 200);
        await Assert.That(warm.Rows.Length).IsEqualTo(1000);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var art = OldRenderer.Render(source, 200);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(art.Rows.Length).IsEqualTo(1000);
        await Assert.That(allocated).IsGreaterThan(BudgetBytes);
    }

    [Test]
    public async Task CleanSource_IsNotCopied()
    {
        // sanitizing probes the text instead of rebuilding it: a clean diagram
        // must come back as the caller's own string, byte for byte
        const string source = "flowchart LR\nA --> B";
        await Assert.That(DisplayWidth.Clean(source)).IsSameReferenceAs(source);
    }

    private static string Flowchart(int edges)
    {
        var sb = new StringBuilder("flowchart LR\n");
        for (var i = 0; i < edges; i++)
            sb.Append('n').Append(i).Append(" --> m").Append(i).Append('\n');
        return sb.ToString();
    }
}
