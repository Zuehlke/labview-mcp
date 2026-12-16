using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The third producer/consumer round (PCTests3, 2026-12-15): a typedef cluster's fields stayed behind
/// when the panel clean-up moved it, a button off the pane was left on top of error in, and the
/// reader's export of Format Into String with one input did not compose. Skips without the bundled
/// interpreter.
/// </summary>
public sealed class PanelTypedefTests
{
    [Fact]
    public async Task Panel_moves_and_string_node_names_hold()
    {
        var bundle = PyLabview.Locate();
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_panel_typedef.py");
        if (bundle is null) return;

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 180, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }

    /// <summary>unittest.main() finds no test inside the resident worker: test_diagram_edit.py ran
    /// NONE of its tests in this suite and passed (2026-12-15).</summary>
    [Fact]
    public void No_Python_test_starts_with_unittest_main()
    {
        var folder = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python");
        var offenders = Directory.GetFiles(folder, "test_*.py")
            .Where(f => File.ReadLines(f).Any(l => l.TrimStart().StartsWith("unittest.main(", StringComparison.Ordinal)
                                                   || l.Contains("= unittest.main(", StringComparison.Ordinal)))
            .Select(Path.GetFileName);
        Assert.Empty(offenders);
    }

    /// <summary>A member the reader could not read counts as using every field: the removal's check
    /// looked for the field's name only and let it pass.</summary>
    [Theory]
    [InlineData("*", true)]
    [InlineData("Note", true)]
    [InlineData("Limit", false)]
    public void An_unreadable_member_uses_every_field(string used, bool uses) =>
        Assert.Equal(uses, ClassFieldEditTools.UsesAny([used], ["Note"]));

    [Theory]
    [InlineData("LabVIEW: (Hex 0x3E8) The VI is not in a state compatible with this operation.", true)]
    [InlineData("LabVIEW: (Hex 0x7) File not found.", false)]
    public void A_reserved_VI_is_named_as_busy(string message, bool busy) =>
        Assert.Equal(busy, RunTools.Busy(message));
}
