using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The unit a number INSIDE a map or cluster is shown in: not carried by an edit, so the export names it
/// (2026-12-25). Reads NI's shipping examples; SKIPS without the bundled interpreter or the example.
/// </summary>
public sealed class InnerUnitNoteTests
{
    [Theory]
    [InlineData(@"Collections\Map Collection - Comparing Test Results.vi", "'actual levels' shows a number inside it (amount) in ug /l")]
    [InlineData(@"Malleable VIs\Class Adaptation\Generate Thermal Test Cases.vi", "shows a number inside it in degC")]
    public async Task A_unit_inside_a_container_is_named(string example, string note)
    {
        if (AixmlComposer.Locate(out _) is not { } setup || ShippingExamples.Find(example) is not { } original) return;
        using var tree = new TempTree("lvmcp-innerunit-");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
            [original, tree.PathOf("a.xml")], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Contains("vi2aixml: unit not carried: ", await File.ReadAllTextAsync(tree.PathOf("a.xml")));
        Assert.Contains(note, await File.ReadAllTextAsync(tree.PathOf("a.xml")));
    }
}
