using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// A wire that climbs from one column to the next needs a free lane beside its source. In
/// `Read Accounts File.vi` (ATM) the text from Read from Text File climbs 120 px to Spreadsheet
/// String To Array, whose three constants hung left into that gap; LabVIEW took the wire back left
/// round them (the user's review of 2026-12-01, docs/diagram-layout.md 7k). Fixture: the REAL dump
/// of the VI as our layout left it.
/// </summary>
public sealed class LayoutClimbLaneTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Fact]
    public void Constants_leave_the_climbing_wire_a_lane_beside_its_source()
    {
        var model = Load("atm-read-accounts-file-ours.txt");
        var plan = DiagramLayout.Plan(model);
        Box P(int index) => plan.Predicted[model.Top.Objects.Single(o => o.Index == index).Key];
        var read = P(2);                       // Read from Text File, the source
        var constants = new[] { 6, 7, 8 }.Select(i => (i, B: LayoutDensityTests.Whole(model, plan, model.Top.Objects.Single(o => o.Index == i)))).ToList();
        foreach (var (i, b) in constants) output.WriteLine($"constant {i}: {b.L}..{b.R}, Read from Text File ends at {read.R}");
        Assert.All(constants, c => Assert.True(c.B.L >= read.R + DiagramLayout.Lane,
            $"constant {c.i} starts at {c.B.L}, the lane beside Read from Text File ends at {read.R + DiagramLayout.Lane}"));
    }
}
