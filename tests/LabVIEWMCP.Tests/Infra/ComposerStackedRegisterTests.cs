using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Layout;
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

    /// <summary>The further left terminals of a stacked register stand 12 px under one another, as LabVIEW
    /// draws them (Feedback Node - Setting a Delay Value.vi), and nothing else stands on them - as
    /// composed and as laid out. They lay on top of each other until 2026-12-27.</summary>
    [Fact]
    public async Task The_left_terminals_of_a_stacked_register_stand_under_one_another()
    {
        var bundle = PyLabview.Locate();
        if (AixmlComposer.Locate(out _) is null || bundle is null) return;
        using var tree = new TempTree("lvmcp-stacked-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Two registers, the first stacked four high.">
              <Constant _name="N" type="int32" value="4" outputs="value:4201.v" uid="4201" uid_parent="root"/>
              <Constant _name="S" type="double" value="0" outputs="value:4202.v" uid="4202" uid_parent="root"/>
              <Structure _name="For Loop" count="4210.i" maxin="4201.v" maxout="" uid="4210" uid_parent="root">
                <Node _name="To Double Precision Float" inputs="number:4210.i" outputs="double precision float:4211.v" uid="4211" uid_parent="4210"/>
                <Node _name="Add" inputs="x:4221.a,y:4221.b" outputs="x+y:4212.v" uid="4212" uid_parent="4210"/>
                <Node _name="Add" inputs="x:4221.c,y:4221.d" outputs="x+y:4213.v" uid="4213" uid_parent="4210"/>
                <Node _name="Add" inputs="x:4212.v,y:4213.v" outputs="x+y:4214.v" uid="4214" uid_parent="4210"/>
                <Node _name="Add" inputs="x:4214.v,y:4226.v" outputs="x+y:4215.v" uid="4215" uid_parent="4210"/>
                <ShiftReg uid="4220" uid_parent="4210">
                  <Left inputs="" outputs="value:4221.a,value2:4221.b,value3:4221.c,value4:4221.d" uid="4221" uid_parent="4220"/>
                  <Right inputs="value:4211.v" outputs="value:4222.v" uid="4222" uid_parent="4220"/>
                </ShiftReg>
                <ShiftReg uid="4225" uid_parent="4210">
                  <Left inputs="value:4202.v" outputs="value:4226.v" uid="4226" uid_parent="4225"/>
                  <Right inputs="value:4215.v" outputs="value:4227.v" uid="4227" uid_parent="4225"/>
                </ShiftReg>
              </Structure>
              <Indicator _name="Sum" type="double" value="0" inputs="value:4227.v" uid="4230" uid_parent="root"/>
              <Indicator _name="Last" type="double" value="0" inputs="value:4222.v" uid="4231" uid_parent="root"/>
            </VI>
            """);
        var vi = tree.PathOf("probe.vi");
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, vi, checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        Directory.CreateDirectory(tree.PathOf("x"));
        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", tree.PathOf("x/p.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var heap = Directory.GetFiles(tree.PathOf("x"), "*_BDHb.xml").Single();
        AssertStacked(heap, "composed", level: false);   // N holds the first slot on the left; the layout levels the pair

        async Task<string> Script(string name, params string[] args)
        {
            var run = await PyLabview.RunAsync(bundle, Path.Combine(RepoTree.Root, "scripts", name), args, 120, default);
            Assert.True(run.ExitCode == 0, run.StdOut + run.StdErr);
            return run.StdOut;
        }
        var dump = tree.PathOf("dump.txt");
        await Script(DiagramCleanup.FileDumpScript, heap, dump);
        var model = DiagramModel.Parse(await File.ReadAllLinesAsync(dump));
        Assert.Equal([0, 36], model.AllObjects.Single(o => o.ShiftRegs.Count == 2).StackBelow.Order());
        var plan = tree.PathOf("plan.json");
        await File.WriteAllTextAsync(plan, DiagramLayoutTools.FilePlan(model, DiagramLayout.Plan(model)).ToJsonString());
        await Script(DiagramCleanup.LayoutWriteScript, heap, plan);
        AssertStacked(heap, "laid out", level: true);
    }

    private static void AssertStacked(string heapPath, string when, bool level)
    {
        static int[] Ints(string? s) => s!.Trim('(', ')', ' ').Split(',').Select(int.Parse).ToArray();
        var loop = XElement.Load(heapPath).Descendants().Single(e => (string?)e.Attribute("class") == "forLoop");
        var bounds = Ints((string?)loop.Element("bounds"));
        var dcos = loop.Element("termList")!.Elements().Select(t => t.Element("dco")!).Where(d => d.Element("termBounds") is not null).ToList();
        var at = dcos.ToDictionary(d => (string)d.Attribute("uid")!, d => Ints((string?)d.Element("termBounds")));
        foreach (var right in dcos.Where(d => (string?)d.Attribute("class") == "rSR"))
        {
            var top = at[(string)right.Attribute("uid")!][0];
            var lefts = right.Element("lsrDCOList")!.Elements().Select(x => at[(string)x.Attribute("uid")!][0]).ToList();
            Assert.True(lefts.SequenceEqual(lefts.Select((_, k) => (level ? top : lefts[0]) + 12 * k)), $"{when}: right at {top}, left at {string.Join(",", lefts)}");
        }
        var border = at.Values.Where(b => b[1] == 0).OrderBy(b => b[0]).ToList();
        for (var k = 1; k < border.Count; k++)
            Assert.True(border[k][0] >= border[k - 1][2], $"{when}: a terminal at {border[k][0]} on one ending at {border[k - 1][2]}");
        // nor on the iteration terminal, which stands 11 px in while a register is 16 px wide
        var i = Ints((string?)loop.Element("loopIndexDCO")!.Element("termBounds"));
        if (level) Assert.True(border.Where(b => b[3] > i[1]).All(b => b[2] <= i[0] || b[0] >= i[2]), $"{when}: i at {i[0]}, border down to {border[^1][2]}");
        Assert.True(border[^1][2] <= bounds[2] - bounds[0], $"{when}: below the loop");
    }
}
