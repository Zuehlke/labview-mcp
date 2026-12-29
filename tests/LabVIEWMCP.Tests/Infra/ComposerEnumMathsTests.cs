using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Every maths and conversion primitive answers the plain number for an enum in LabVIEW, Increment and
/// Decrement the enum. The composer kept the donor's type, so the case behind the node was refused.
/// Found by experiments/semantic-oracle/ops_subvi.py, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerEnumMathsTests
{
    private const string Mode = "uint16{Off,Slow,Fast}";

    private static async Task<(bool Ran, int Code, string Message, string Back)> RoundTripAsync(string body, string trailer = "")
    {
        if (AixmlComposer.Locate(out _) is null) return (false, 0, "", "");
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Probe.\">\n{body}\n</VI>\n{trailer}");
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        if (Res.Int(composed, "errorCode") != 0) return (true, Res.Int(composed, "errorCode"), Res.Str(composed, "errorMessage"), "");
        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        return (true, 0, "", await File.ReadAllTextAsync(back));
    }

    private static string Constant(string type, string value, int uid) =>
        $"<Constant _name=\"k{uid}\" type=\"{type}\" value=\"{value}\" outputs=\"value:{uid}.v\" uid=\"{uid}\" uid_parent=\"root\"/>";

    private static string IntCase(int selector) => $"""
        <Structure _name="Case Structure" selectin="{selector}.v" uid="4300" uid_parent="root">
          <CaseFrame selector="1" selectout="" uid="4301" uid_parent="4300"/>
          <CaseFrame selector="Default" selectout="" uid="4302" uid_parent="4300"/>
        </Structure>
        """;

    /// <summary>Maths and conversions answer the plain number for an enum. To Long Integer is the one that was
    /// refused; Add and Max &amp; Min, and Increment below, composed before too and are kept as guards.</summary>
    [Theory]
    [InlineData("To Long Integer", "number:4203.v", "32bit integer")]
    [InlineData("Add", "x:4203.v,y:4203.v", "x+y")]
    [InlineData("Max &amp; Min", "x:4203.v,y:4204.v", "max(x\\2Cy)")]
    public async Task An_enum_through_maths_is_a_number_a_case_can_select_on(string node, string inputs, string output)
    {
        var r = await RoundTripAsync(Constant(Mode, "1", 4203) + Constant("uint16", "7", 4204) +
            $"<Node _name=\"{node}\" inputs=\"{inputs}\" outputs=\"{output}:4210.v\" uid=\"4210\" uid_parent=\"root\"/>" + IntCase(4210));
        if (r.Ran) Assert.True(r.Code == 0, r.Message);
    }

    [Fact]
    public async Task Increment_keeps_the_enum()
    {
        var r = await RoundTripAsync(Constant(Mode, "2", 4203) + """
            <Node _name="Increment" inputs="x:4203.v" outputs="x+1:4210.v" uid="4210" uid_parent="root"/>
            <Structure _name="Case Structure" selectin="4210.v" uid="4300" uid_parent="root">
              <CaseFrame selector='"Off"' selectout="" uid="4301" uid_parent="4300"/>
              <CaseFrame selector="Default" selectout="" uid="4302" uid_parent="4300"/>
            </Structure>
            """);
        if (r.Ran) Assert.True(r.Code == 0, r.Message);
    }

    /// <summary>Compound Arithmetic's result stayed the enum: the frame for 4 then lay outside its items and
    /// LabVIEW ENDED on loading the VI ("Insane Case Structure", a fatal abort). On an enum the frame for 1 reads back
    /// as its label, "Slow".</summary>
    [Fact]
    public async Task Compound_Arithmetic_on_an_enum_answers_a_number()
    {
        var r = await RoundTripAsync(Constant(Mode, "2", 4203) + $"""
            <Node _name="Compound Arithmetic" operation="Add" inputs="value:4203.v,value:4203.v" outputs="result:4210.v" uid="4210" uid_parent="root"/>
            <Structure _name="Case Structure" selectin="4210.v" uid="4300" uid_parent="root">
              <CaseFrame selector="1" selectout="" uid="4301" uid_parent="4300"/>
              <CaseFrame selector="4" selectout="" uid="4302" uid_parent="4300"/>
              <CaseFrame selector="Default" selectout="" uid="4303" uid_parent="4300"/>
            </Structure>
            """);
        if (!r.Ran) return;
        Assert.True(r.Code == 0, r.Message);
        Assert.Contains("selector=\"1\"", r.Back);
        Assert.Contains("selector=\"4\"", r.Back);
    }
}
