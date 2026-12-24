using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Scan From String composed with one argument only (2026-12-24, experiments/semantic-oracle/ops_strings.py).
/// SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerScanFromStringTests
{
    private static async Task<string?> ComposeAndReadBackAsync(TempTree tree, string body)
    {
        if (AixmlComposer.Locate(out _) is null) return null;
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="String probe.">
            {body}
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        var again = await tools.ConvertAixmlToViAsync(back, tree.PathOf("again.vi"), checkExecutable: false);
        Assert.True(Res.Int(again, "errorCode") == 0, Res.Str(again, "errorMessage"));
        return await File.ReadAllTextAsync(back);
    }

    /// <summary>The one harvested template has one argument; two or more were refused.</summary>
    [Fact]
    public async Task Scan_From_String_takes_any_number_of_arguments()
    {
        using var tree = new TempTree("lvmcp-composer-");
        var back = await ComposeAndReadBackAsync(tree, """
              <Constant _name="Text" type="string" value="7 ab 2" outputs="value:4203.v" uid="4203" uid_parent="root"/>
              <Constant _name="Format" type="string" value="%d %s %d" outputs="value:4204.v" uid="4204" uid_parent="root"/>
              <Constant _name="N" type="int32" value="0" outputs="value:4205.v" uid="4205" uid_parent="root"/>
              <Constant _name="S" type="string" value="" outputs="value:4206.v" uid="4206" uid_parent="root"/>
              <Node _name="Scan From String" inputs="input string:4203.v,format string:4204.v,default value 1:4205.v,default value 2:4206.v,default value 3:4205.v" outputs="output 1:4210.a,output 2:4210.b,output 3:4210.c" uid="4210" uid_parent="root"/>
              <Indicator _name="A" type="int32" value="0" inputs="value:4210.a" uid="4212" uid_parent="root"/>
              <Indicator _name="B" type="string" value="" inputs="value:4210.b" uid="4213" uid_parent="root"/>
              <Indicator _name="C" type="int32" value="0" inputs="value:4210.c" uid="4214" uid_parent="root"/>
            """);
        if (back is null) return;
        Assert.Contains("default value 3:", back);
        Assert.Contains("output 3:", back);
    }
}
