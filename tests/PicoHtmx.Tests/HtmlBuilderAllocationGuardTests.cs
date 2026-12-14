namespace PicoHtmx.Tests;

/// <summary>
/// Allocation ceilings for the element builders — the guards that keep the cost of one
/// element proportional to the bytes it emits.
/// <para>An element whose output is 12 bytes allocated ~150 B before this file existed:
/// a <see cref="StringBuilder"/>, its chunk array and the copy <c>ToString()</c> makes, so
/// every element carried a ~10× amplification. The building work is now sized before it is
/// written (<c>string.Create</c> for the attribute-free shape, a stack buffer plus one
/// <c>new string</c> for the attribute path), which leaves the result string itself as the
/// only unavoidable allocation.</para>
/// <para><b>The ceilings are 1.5× the measured post-fix value</b> and each one is
/// comfortably BELOW the pre-fix cost, so a regression back to a growing buffer (or a
/// re-appearing intermediate string) turns this file red instead of quietly costing 10×
/// again. They are deliberately not tight: a JIT/runtime change that reshuffles a
/// temporary must not fail the build, and a real regression is a factor, not a byte.
/// Measured after the change on .NET 11 / win-x64 (Release and Debug agree): 48 B, 152 B,
/// 64 B, 120 B — the four ceilings below are those values × 1.5.</para>
/// </summary>
public sealed class HtmlBuilderAllocationGuardTests
{
    private const int Iterations = 1_000;

    /// <summary>Bytes allocated per iteration of <paramref name="build"/>, measured on the
    /// current thread. The results are summed into a value that is asserted afterwards so
    /// the calls cannot be optimized away.</summary>
    private static async Task AssertAllocatesAtMost(long ceilingBytes, Func<string> build)
    {
        // Warm up: first-call JIT, the reflection caches the attribute path uses, the
        // delegate itself.
        var warm = 0;
        for (var i = 0; i < Iterations; i++)
            warm += build().Length;

        var before = GC.GetAllocatedBytesForCurrentThread();
        var total = 0;
        for (var i = 0; i < Iterations; i++)
            total += build().Length;
        var after = GC.GetAllocatedBytesForCurrentThread();

        var perCall = (double)(after - before) / Iterations;

        await Assert.That(total).IsGreaterThan(warm / 2); // keeps `total` live
        await Assert.That(perCall).IsLessThanOrEqualTo(ceilingBytes);
    }

    [Test]
    public async Task Div_WithoutAttributes_AllocatesOnlyTheResultString()
    {
        // `<div>x</div>` is 12 bytes ⇒ one 12-character string. Ceiling 72 B = 1.5 × 48 B;
        // the pre-fix cost was 152 B.
        await AssertAllocatesAtMost(72, static () => H.Div("x"));
    }

    [Test]
    public async Task Div_WithTwoAttributes_DoesNotMaterialisePerAttributeStrings()
    {
        // `<div id="a" class="b">x</div>` + the anonymous bag + the property array.
        // Ceiling 228 B = 1.5 × 152 B; the pre-fix cost was 360 B.
        await AssertAllocatesAtMost(228, static () => H.Div("x", new { id = "a", @class = "b" }));
    }

    [Test]
    public async Task A_DoesNotRebuildACleanUrl()
    {
        // `<a href="/u">t</a>` is 18 bytes. A clean URL must pass through untouched — the
        // scheme gate used to copy it into a StringBuilder first.
        // Ceiling 96 B = 1.5 × 64 B; the pre-fix cost was 176 B.
        await AssertAllocatesAtMost(96, static () => H.A("t", "/u"));
    }

    [Test]
    public async Task NestedTags_DoNotPayForTheOuterElement()
    {
        // Two elements ⇒ two result strings, nothing else.
        // Ceiling 180 B = 1.5 × 120 B; the pre-fix cost was 432 B.
        await AssertAllocatesAtMost(180, static () => H.Tag("tr", H.Raw(H.Tag("td", "cell"))));
    }
}
