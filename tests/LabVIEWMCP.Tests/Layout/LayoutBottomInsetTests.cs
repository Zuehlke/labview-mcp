using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// A case or event structure keeps room under its content: the error rail of a frame ran 14 px
/// over the bottom border, its nodes 10 px (the user's rule of 2026-12-02, docs/diagram-layout.md
/// 7u). Fixture: the REAL dump of `Automatic Teller Machine (ATM).vi` as our layout left it.
/// </summary>
public sealed class LayoutBottomInsetTests(ITestOutputHelper output)
{
    [Fact]
    public void The_producer_event_frame_keeps_room_under_its_nodes()
    {
        var model = DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "atm-main-ours.txt")));
        var plan = DiagramLayout.Plan(model);
        var es = model.Diagrams["0.36.0"].Objects.Single(o => o.Class == "EventStructure");
        var box = plan.Predicted[es.Key];
        var lowest = es.Frames.SelectMany(f => f.Objects)
            .Where(o => !o.IsText && plan.Predicted.ContainsKey(o.Key) && !DiagramLayout.IsBorderNode(es.Frames[0], o))
            .Max(o => plan.Predicted[o.Key].B);
        output.WriteLine($"event structure ends at {box.B}, its lowest node at {lowest}");
        // the border is about 6 px of the inset; 10 px of room was left until 7u
        Assert.True(box.B - lowest >= DiagramLayout.RowGap, $"{box.B - lowest} px under the lowest node");
    }
}
