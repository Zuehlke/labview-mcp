using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// A wire into a Bundle's cluster input comes down onto the node's top, so a control terminal
/// that only feeds it stands at the height the wire runs at over the node. In `Start Session.vi`
/// (ATM) Session in stood level with the Bundle By Name; its wire went up round the True constant
/// over the node and back down (the user's review of 2026-12-01, docs/diagram-layout.md 7s).
/// Fixture: the REAL dump as our layout left it.
/// </summary>
public sealed class LayoutTopEnteredTests(ITestOutputHelper output)
{
    [Fact]
    public void A_terminal_into_a_bundle_cluster_runs_straight_over_the_bundle()
    {
        var model = DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "atm-start-session-ours.txt")));
        var plan = DiagramLayout.Plan(model);
        var bundleObj = model.Top.Objects.Single(o => o.Index == 3);       // Bundle By Name
        var strip = bundleObj.Terms.Single(t => t.Name == "input cluster");
        var session = plan.Predicted[model.Top.Objects.Single(o => o.Index == 15).Key];   // Session in
        var bundle = plan.Predicted[bundleObj.Key];
        var stripX = bundle.L + strip.Box.L - bundleObj.Box.L + strip.Box.W / 2;
        var run = session.T + session.H / 2;
        // nothing stands across the run between the terminal and the strip
        var inTheWay = model.Top.Objects.Where(o => !o.IsText && o.Index is not 3 and not 15)
            .Select(o => (o.Index, B: LayoutDensityTests.Whole(model, plan, o)))
            .Where(t => t.B.L < stripX && t.B.R > session.R && t.B.T <= run + 2 && t.B.B >= run - 2).ToList();
        output.WriteLine($"Session in runs at {run}, the bundle starts at {bundle.T}; in the way: {string.Join(", ", inTheWay.Select(t => t.Index))}");
        Assert.True(run < bundle.T, $"Session in's wire runs at {run}, the bundle starts at {bundle.T}");
        Assert.Empty(inTheWay);
    }
}
