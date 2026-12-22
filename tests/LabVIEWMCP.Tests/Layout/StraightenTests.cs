using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// No wire keeps a step it does not need (the user's review of 2026-12-08: the ATM main VI of
/// C:\Temp\ATM_PC_Cold_3 and its subVIs). Fixtures: the main VI as generated
/// (<c>atm3-main-casts-original.txt</c>) and Update Balance.vi as our layout left it before the
/// pass (<c>atm3-update-balance.txt</c>). Over the project's 22 VIs the pass took the steps from
/// 281 to 248, crossings 97 before and after. The switch is set per measurement; the test collections do
/// not run in parallel (xunit.runner.json).
/// </summary>
public sealed class StraightenTests
{
    private static DiagramModel Load(string name) => DiagramModel.Parse(File.ReadAllLines(
        RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    private static (int Steps, int Crossings) Measure(string name, int straighten)
    {
        var old = DiagramLayout.StraightenWires;
        // this pass alone: the search after it (8z) starts elsewhere and ends elsewhere
        var polish = DiagramLayout.Polish;
        (DiagramLayout.StraightenWires, DiagramLayout.Polish) = (straighten, 0);
        try
        {
            var m = Load(name);
            var plan = DiagramLayout.Plan(m);
            return (DiagramLayout.WireSteps(m, plan).Count, DiagramLayout.DataCrossings(m, plan));
        }
        finally { (DiagramLayout.StraightenWires, DiagramLayout.Polish) = (old, polish); }
    }

    [Theory]
    [InlineData("atm3-main-casts-original.txt")]
    [InlineData("atm3-update-balance.txt")]
    public void Fewer_wires_step_and_none_crosses_more(string fixture)
    {
        var before = Measure(fixture, 0);
        var after = Measure(fixture, 1);
        Assert.True(after.Steps < before.Steps, $"{after.Steps} steps, {before.Steps} without the pass");
        Assert.True(after.Crossings <= before.Crossings, $"{after.Crossings} crossings, {before.Crossings} without the pass");
    }

    [Fact]
    public void The_references_feed_their_casts_straight()
    {
        var m = Load("atm3-main-casts-original.txt");
        var steps = DiagramLayout.WireSteps(m, DiagramLayout.Plan(m));
        var refsToCasts = steps.Count(s => s.Contains("ControlReferenceConstant") && s.Contains("-> 0#") && s.Contains(" Function."));
        Assert.True(refsToCasts <= 2, string.Join("\n", steps));
    }
}
