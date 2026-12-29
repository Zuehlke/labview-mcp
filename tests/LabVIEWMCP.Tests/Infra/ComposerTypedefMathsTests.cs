using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Maths on a typedef that comes out of a CALLEE's connector pane, then into an array: the result
/// kept the inner type's `Nested` mark and pylabview could not write the type table ("could not prepare binary
/// data"). A typedef bound in the VI itself did not show it.
/// Found by experiments/semantic-oracle/ops_subvi.py (seed 100006), 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerTypedefMathsTests
{
    [Fact]
    public async Task Maths_on_a_callees_typedef_output_into_an_array_composes()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var ctl = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "typedef-file", "Gain.ctl").Replace("\\", "\\5C");
        using var tree = new TempTree("lvmcp-composer-");
        await ComposeAsync(tree, "Callee", $"""
            <Constant _name="Two" type="double" value="2" outputs="value:4203.v" uid="4203" uid_parent="root"/>
            <Indicator _name="Gain" type="double" ctl="{ctl}" value="0" inputs="value:4203.v" conIdx="4" connection="recommended" uid="4212" uid_parent="root"/>
            """);
        await ComposeAsync(tree, "Caller", """
            <Call target="Callee.vi" inputs="" outputs="Gain:4204.v" uid="4204" uid_parent="root"/>
            <Node _name="Add" inputs="x:4204.v,y:4204.v" outputs="x+y:4210.v" uid="4210" uid_parent="root"/>
            <Node _name="Build Array" inputs="element:4210.v" outputs="appended array:4211.v" uid="4211" uid_parent="root"/>
            <Indicator _name="Sums" type="array{double}" value="[]" inputs="value:4211.v" uid="4212" uid_parent="root"/>
            """);
    }

    private static async Task ComposeAsync(TempTree tree, string name, string body)
    {
        var xml = tree.PathOf(name + ".xml");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"{name}.vi\" description=\"Probe.\">\n{body}\n</VI>\n");
        var r = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf(name + ".vi"), checkExecutable: false);
        Assert.True(Res.Int(r, "errorCode") == 0, name + ": " + Res.Str(r, "errorMessage"));
    }
}
