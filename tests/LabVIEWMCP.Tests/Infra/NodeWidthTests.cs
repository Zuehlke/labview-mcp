using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The open findings of PCTests3 (2026-12-16): `Status` read `Statu` in its local variable, `Log`
/// read `Lo.` over its Property Node, and LabVIEW widened an In Place pair over the nodes beside it.
/// Skips without the bundled interpreter.
/// </summary>
public sealed class NodeWidthTests
{
    /// <summary>ctl= on a Constant inside a loop or a frame: the helper read the TOP-LEVEL diagram's
    /// objects only, answered 1055 and left the constant without its typedef (2026-12-16).</summary>
    [Fact]
    public void The_constant_replace_helper_looks_into_every_structure()
    {
        var aixml = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", ControlLook.ConstantHelperFileName));
        Assert.Contains("Traverse for GObjects.vi", aixml);
        Assert.DoesNotContain("All Objects[]", aixml);
    }

    [Fact]
    public async Task Boxes_sized_to_a_name_are_as_wide_as_LabVIEWs()
    {
        var bundle = PyLabview.Locate();
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_node_widths.py");
        if (bundle is null) return;

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 180, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}
