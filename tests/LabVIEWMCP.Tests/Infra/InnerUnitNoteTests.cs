using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The unit a number INSIDE a map or cluster is shown in: the export carries it since 2026-12-30, and until then only
/// said that it was lost (2026-12-25). Reads NI's shipping examples; SKIPS without the bundled interpreter or the example.
/// </summary>
public sealed class InnerUnitNoteTests
{
    [Theory]
    [InlineData(@"Collections\Map Collection - Comparing Test Results.vi", "unit=\"ug /l\"")]
    [InlineData(@"Malleable VIs\Class Adaptation\Generate Thermal Test Cases.vi", "unit=\"degC\"")]
    public async Task A_unit_inside_a_container_is_named(string example, string unit)
    {
        if (AixmlComposer.Locate(out _) is not { } setup || ShippingExamples.Find(example) is not { } original) return;
        using var tree = new TempTree("lvmcp-innerunit-");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
            [original, tree.PathOf("a.xml")], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Matches("<\\?lvmcp innerunit uid=\"\\d+\" number=\"0\" " + unit, await File.ReadAllTextAsync(tree.PathOf("a.xml")));
    }
}
