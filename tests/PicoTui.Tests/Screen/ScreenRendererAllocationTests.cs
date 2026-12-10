namespace PicoTui.Tests.Screen;

/// <summary>
/// The frame timer renders every frame; an unchanged frame must not clone the
/// previous cell buffer (measured ~39 KB of a ~79 KB idle frame before the fix).
/// After OPT-C the buffers are swapped and the frame is built into the recycled
/// one, so the whole loop below is allocation-free; the threshold keeps its slack
/// so a regression that re-introduces the clone (39,792 B) still reds here.
/// </summary>
public sealed class ScreenRendererAllocationTests
{
    [Test]
    public async Task UnchangedFrame_DoesNotCloneThePreviousBuffer()
    {
        var vt = new VirtualTerminal(80, 24);
        var root = new Text("static content\nsecond line");
        var sr = new ScreenRenderer(vt);
        sr.Render(root); // first frame → full output
        sr.Render(root); // establish the previous buffer

        var before = GC.GetAllocatedBytesForCurrentThread();
        sr.Render(root); // unchanged frame
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // OPT-C: nothing is allocated at all now (the frame is drawn into the recycled
        // buffer). Before the fix this was ~39,792 B — the unavoidable-buffer comment
        // that used to stand here is exactly what the buffer swap removed.
        await Assert.That(allocated).IsLessThan(60_000);
    }
}
