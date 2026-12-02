using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Constants whose terminals lie on both sides of a wired input split there. In Build ATM
/// Message's Main Menu frame, "Welcome to Acme Bank" feeds Concatenate's top input and "Please
/// select..." its bottom one, with the middle input wired from the border. Moved under the wired
/// row as one stack, Welcome stood 22 px below its terminal and its wire climbed past the
/// constant's corner (the user's review of 2026-12-01, docs/diagram-layout.md 7o). Fixture: the
/// REAL dump of the VI as our layout left it.
/// </summary>
public sealed class LayoutSplitStackTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Fact]
    public void Constants_split_around_a_wired_input()
    {
        var model = Load("atm-build-atm-message-ours.txt");
        var plan = DiagramLayout.Plan(model);
        var frame = model.Diagrams["0.17.1"];                   // "Main Menu"
        Box P(int index) => plan.Predicted[frame.Objects.Single(o => o.Index == index).Key];
        var node = P(0);
        var middle = node.T + 8;                                 // Concatenate's wired middle input, 8 px down
        var welcome = P(2);
        var select = P(1);
        output.WriteLine($"node {node}, welcome {welcome}, select {select}");
        Assert.True(welcome.B <= middle, $"Welcome reaches {welcome.B}, the wired input starts at {middle}");
        Assert.True(select.T >= middle + 8, $"Please select starts at {select.T}");
        Assert.True(node.L - welcome.R >= DiagramLayout.ColumnGap, $"{node.L - welcome.R} px to climb in");
    }
}
