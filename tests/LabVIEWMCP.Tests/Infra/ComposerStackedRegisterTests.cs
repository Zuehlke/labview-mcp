using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A STACKED shift register with no initializer takes its type from the value it is given each
/// iteration, as a single one does; it was refused without an `srtype` hint, which NI's own export
/// never writes (2026-12-24). SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerStackedRegisterTests
{
    [Fact]
    public async Task An_uninitialized_stacked_register_is_typed_by_its_right_side()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Stacked register probe.">
              <Constant _name="N" type="int32" value="4" outputs="value:4201.v" uid="4201" uid_parent="root"/>
              <Structure _name="For Loop" count="4210.i" maxin="4201.v" maxout="" uid="4210" uid_parent="root">
                <Node _name="To Double Precision Float" inputs="number:4210.i" outputs="double precision float:4211.v" uid="4211" uid_parent="4210"/>
                <Node _name="Add" inputs="x:4221.a,y:4221.b" outputs="x+y:4212.v" uid="4212" uid_parent="4210"/>
                <Tunnel _id="Out1" mode="index" inputs="value:4212.v" outputs="value:4213.v" uid="4213" uid_parent="4210"/>
                <ShiftReg uid="4220" uid_parent="4210">
                  <Left inputs="" outputs="value:4221.a,value2:4221.b" uid="4221" uid_parent="4220"/>
                  <Right inputs="value:4211.v" outputs="value:4222.v" uid="4222" uid_parent="4220"/>
                </ShiftReg>
              </Structure>
              <Indicator _name="Sums" type="array{double}" value="[]" inputs="value:4213.v" uid="4230" uid_parent="root"/>
              <Indicator _name="Last" type="double" value="0" inputs="value:4222.v" uid="4231" uid_parent="root"/>
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        Assert.Contains("type=\"double\"?>", await File.ReadAllTextAsync(back));   // the reader's srtype hint
    }
}
