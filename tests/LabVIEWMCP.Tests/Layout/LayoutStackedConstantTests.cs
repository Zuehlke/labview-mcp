using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Constants of one kind stacked before a node share the left edge of their bodies. The ATM's
/// four control references into Build Array have labels above them of four widths. Aligned by
/// the right edge of label and body, they stood ragged at both ends (the user's review of
/// 2026-12-01, docs/diagram-layout.md 7n). Fixture: the REAL dump of
/// `Automatic Teller Machine (ATM).vi` as our layout left it.
/// </summary>
public sealed class LayoutStackedConstantTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Fact]
    public void Stacked_references_share_a_left_edge()
    {
        var model = Load("atm-main-ours.txt");
        var plan = DiagramLayout.Plan(model);
        var lefts = new[] { 1, 2, 3, 4 }.Select(i => plan.Predicted[model.Top.Objects.Single(o => o.Index == i).Key].L).ToList();
        output.WriteLine("left edges: " + string.Join(", ", lefts));
        Assert.Single(lefts.Distinct());
    }
}
