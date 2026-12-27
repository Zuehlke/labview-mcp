using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The object-oriented measuring station of 2026-12-25 (docs/cold-build-oo-station.md §3).
/// Fixtures: the file dumps of two of its own VIs as the build left them.
/// </summary>
public sealed class LayoutOoStationTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    /// <summary>The free comment lay over the class constant at the top of the diagram.</summary>
    [Theory]
    [InlineData("oo-test-measure-dispatch.txt")]
    [InlineData("oo-build-demo-station.txt")]
    public void A_comment_lies_on_no_object(string dump)
    {
        var model = Load(dump);
        var plan = DiagramLayout.Plan(model);
        var others = model.Top.Objects.Where(o => !o.IsText && plan.Predicted.ContainsKey(o.Key)).ToList();
        Assert.NotEmpty(others);
        Assert.Contains(model.Top.Objects, o => o.IsText && plan.Predicted.ContainsKey(o.Key));
        foreach (var t in model.Top.Objects.Where(o => o.IsText && plan.Predicted.ContainsKey(o.Key)))
        {
            var note = plan.Predicted[t.Key];
            output.WriteLine($"{t.Text}: {note}");
            Assert.All(others, o => Assert.False(plan.Predicted[o.Key].Overlaps(note), $"{o.Class} {plan.Predicted[o.Key]} under {note}"));
        }
    }

    /// <summary>Four devices, each a chain of its own until one array takes them: laid out one over the other.</summary>
    [Fact]
    public void Chains_that_meet_in_one_array_are_laid_out_as_bands()
    {
        var model = Load("oo-build-demo-station.txt");
        var plan = DiagramLayout.Plan(model);
        DiagramLayout.TooDense(model, plan, out var crossings, out _);
        output.WriteLine($"{crossings} crossings, {plan.PredictedTop}");
        // 14 in columns
        Assert.InRange(crossings, 0, 6);
    }
}
