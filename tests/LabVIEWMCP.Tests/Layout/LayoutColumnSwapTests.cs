using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Two neighbours in a column change places where that crosses fewer data wires. In the ATM
/// consumer loop the Or - fed from the HNDL ATM CMMND on the rail, feeding the stop terminal at
/// the bottom - stood over the Unbundle By Name, as it had in the VI, and its wires crossed the
/// Unbundle's (the user's review of 2026-12-02, docs/diagram-layout.md 7v). Fixture: the REAL
/// dump of `Automatic Teller Machine (ATM).vi` as our layout left it.
/// </summary>
public sealed class LayoutColumnSwapTests(ITestOutputHelper output)
{
    [Fact]
    public void The_or_goes_under_the_unbundle()
    {
        var model = DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "atm-main-ours.txt")));
        var plan = DiagramLayout.Plan(model);
        var loop = model.Diagrams["0.35.0"];
        Box P(int index) => plan.Predicted[loop.Objects.Single(o => o.Index == index).Key];
        var (or, unbundle) = (P(4), P(5));
        output.WriteLine($"Or {or.T}..{or.B}, Unbundle By Name {unbundle.T}..{unbundle.B}");
        Assert.True(or.T >= unbundle.B, $"the Or starts at {or.T}, over the Unbundle ending at {unbundle.B}");
    }
}
