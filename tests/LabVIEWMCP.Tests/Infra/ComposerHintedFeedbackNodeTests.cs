using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A functional global on an uninitialised Feedback Node, typed by `srtype`: it waited for its next value,
/// so a case between the two had no typed wire; and the reader wrote no hint for one.
/// Found by experiments/semantic-oracle/ops_subvi.py, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerHintedFeedbackNodeTests
{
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

    /// <summary>A functional global on a Feedback Node: kept value, case, next value, typed by `srtype`.</summary>
    [Fact]
    public async Task A_hinted_feedback_node_feeds_the_case_that_computes_its_next_value()
    {
        var r = await RoundTripAsync("""
            <Control _name="Reset" type="bool" value="false" outputs="value:4203.v" uid="4203" uid_parent="root"/>
            <Structure _name="Case Structure" selectin="4203.v" uid="4300" uid_parent="root">
              <Tunnel _id="In1" inputs="value:4210.v" uid="4310" uid_parent="4300"/>
              <CaseFrame selector="True" selectout="" uid="4301" uid_parent="4300">
                <Tunnel _id="In1" outputs="value:4311.v" uid="4311" uid_parent="4301"/>
                <Tunnel _id="Out1" inputs="value:4311.v" uid="4312" uid_parent="4301"/>
              </CaseFrame>
              <CaseFrame selector="False" selectout="" uid="4302" uid_parent="4300">
                <Tunnel _id="In1" outputs="value:4313.v" uid="4313" uid_parent="4302"/>
                <Node _name="Increment" inputs="x:4313.v" outputs="x+1:4314.v" uid="4314" uid_parent="4302"/>
                <Tunnel _id="Out1" inputs="value:4314.v" uid="4315" uid_parent="4302"/>
              </CaseFrame>
              <Tunnel _id="Out1" outputs="value:4320.v" uid="4320" uid_parent="4300"/>
            </Structure>
            <Node _name="Feedback Node" inputs="initializer:,next value:4320.v" outputs="previous value:4210.v" uid="4210" uid_parent="root"/>
            <Indicator _name="Count" type="int32" value="0" inputs="value:4320.v" uid="4330" uid_parent="root"/>
            """, "<?lvmcp srtype uid=\"4210\" type=\"int32\"?>");
        if (!r.Ran) return;
        Assert.True(r.Code == 0, r.Message);
        // ...and the reader writes the hint, so the export composes again
        Assert.Matches("<\\?lvmcp srtype uid=\"\\d+\" type=\"int32\"\\?>", r.Back);
    }
}
