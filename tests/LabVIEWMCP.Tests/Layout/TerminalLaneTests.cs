using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// A loop's i and stop terminal wired to a tunnel on the NEAR border of a structure in the loop
/// keep a lane between them and that structure (TerminalLanes). The fixture is the REAL dump of the
/// user-event demo as the composer writes it, before any layout: a While Loop round an Event
/// Structure, i into the structure's left tunnel In3, the stop terminal from its right tunnel
/// Out1. Laid out without the lane, both terminals stood UNDER the structure's edges and their
/// wires ran exactly on its border, hidden by the frame (the user's review of 2026-12-13: "Hier soll
/// der Wire nicht hinter der Event Structure sein. Das ist unübersichtlich!"). Rendered after the
/// change on LabVIEW 2026: both wires in their own lane, the VI still runs 5 of 5 ticks.
/// The diagram's comment, which the side compaction then left on Register For Events' wires, goes
/// up above the code (CommentsOffWires).
/// </summary>
public sealed class TerminalLaneTests
{
    private static DiagramModel Load() =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "user-event-demo-raw.txt")));

    [Fact]
    public void I_and_stop_keep_a_lane_beside_the_event_structure()
    {
        var model = Load();
        var plan = DiagramLayout.Plan(model);
        var loopFrame = model.Diagrams["0.9.0"];
        var events = loopFrame.Objects.Single(o => o.Class == "EventStructure");
        var i = loopFrame.Objects.Single(o => o.IsLoopTerminal && o.OwnSource);
        var stop = loopFrame.Objects.Single(o => o.IsLoopTerminal && !o.OwnSource);
        var es = plan.Predicted[events.Key];
        var pi = plan.Predicted[i.Key];
        var ps = plan.Predicted[stop.Key];
        Assert.True(es.L - pi.R >= DiagramLayout.TerminalLane,
            $"i ends at {pi.R}, the event structure starts at {es.L}: no lane for i's wire");
        Assert.True(ps.L - es.R >= DiagramLayout.TerminalLane,
            $"the event structure ends at {es.R}, stop starts at {ps.L}: no lane for its wire");
    }

    [Fact]
    public void Without_the_rule_both_terminals_stand_under_the_structure()
    {
        // the defect the rule removes, so the fixture still shows it
        var before = DiagramLayout.TerminalLanes;
        DiagramLayout.TerminalLanes = 0;
        try
        {
            var model = Load();
            var plan = DiagramLayout.Plan(model);
            var loopFrame = model.Diagrams["0.9.0"];
            var es = plan.Predicted[loopFrame.Objects.Single(o => o.Class == "EventStructure").Key];
            var pi = plan.Predicted[loopFrame.Objects.Single(o => o.IsLoopTerminal && o.OwnSource).Key];
            Assert.True(pi.R > es.L, $"i ends at {pi.R}, the structure starts at {es.L}");
        }
        finally
        {
            DiagramLayout.TerminalLanes = before;
        }
    }

    [Fact]
    public void The_free_comment_goes_above_the_code()
    {
        var model = Load();
        var plan = DiagramLayout.Plan(model);
        var top = model.Top;
        var comment = top.Objects.Single(o => o.IsText);
        var loops = top.Objects.Where(o => o.Class is "WhileLoop" or "ForLoop").Select(o => plan.Predicted[o.Key]).ToList();
        var c = plan.Predicted[comment.Key];
        Assert.True(loops.All(l => c.B <= l.T), $"the comment at {c} is not above both loops ({string.Join(", ", loops)})");
    }
}
