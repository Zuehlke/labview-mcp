using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Frames of a case or event structure as NI's clean-up of a customer project's GUI draws them
/// (2026-12-03, docs/diagram-layout.md 7ah-7aj): a wide frame folds into a staircase, a frame
/// keeps the lower of its columns evened out or not, and a frame note stays at the frame's top.
/// Fixture: DQMH's Main after NI's clean-up. The limits sit between the plan with the rule and
/// without it, measured the same day; the free rail changes nothing on this fixture.
/// </summary>
public sealed class LayoutStaircaseTests(ITestOutputHelper output)
{
    private static readonly Lazy<DiagramModel> Main = new(() =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "dqmh-main-ni-cleanup.txt"))));

    private static Box Size(string key)
    {
        var model = Main.Value;
        var plan = DiagramLayout.Plan(model);
        return LayoutDensityTests.Whole(model, plan, model.AllObjects.Single(o => o.Key == key));
    }

    /// <summary>The message handling case: 558 px wide with the staircase, 686 px without it, its
    /// Initialize and error frames laid out in one row each.</summary>
    [Fact]
    public void A_wide_frame_folds_into_a_staircase()
    {
        var b = Size("0.14.0.2.0#2");
        output.WriteLine($"message case {b}");
        Assert.InRange(b.W, 1, 560);
    }

    /// <summary>The event structure: 370 px high with each frame's columns evened out or not,
    /// whichever is lower; 394 px with them evened out in every frame.</summary>
    [Fact]
    public void Event_frames_are_no_higher_than_their_tallest_frame_needs()
    {
        var b = Size("0.14.0.1.0#1");
        output.WriteLine($"event structure {b}");
        Assert.InRange(b.H, 1, 380);
    }

    /// <summary>The whole case on the top level: 814 x 1083 with all of it, 942 x 1119 without the
    /// staircase, 814 x 1107 with every frame's columns evened out.</summary>
    [Fact]
    public void Main_stays_inside_its_measured_size()
    {
        var b = Size("0#14");
        output.WriteLine($"top case {b}");
        Assert.InRange(b.W, 1, 860);
        Assert.InRange(b.H, 1, 1095);
    }
}
