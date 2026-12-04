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
///
/// THE STAIRCASE IS OFF BY DEFAULT since 2026-12-04 (FoldFrames 0, docs/diagram-layout.md 8c): it
/// set the last node of a chain left under the first, and 15 of the 28 wires that ran back in the
/// ATM test project came from it. The rule is still there, so the two tests that measure it switch
/// it on; the test collections do not run in parallel (xunit.runner.json).
/// </summary>
public sealed class LayoutStaircaseTests(ITestOutputHelper output)
{
    private static readonly Lazy<DiagramModel> Main = new(() =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "dqmh-main-ni-cleanup.txt"))));

    private static Box Size(string key, bool staircase = false)
    {
        var model = Main.Value;
        var was = DiagramLayout.FoldFrames;
        DiagramLayout.FoldFrames = staircase ? 1 : was;
        try
        {
            var plan = DiagramLayout.Plan(model);
            return LayoutDensityTests.Whole(model, plan, model.AllObjects.Single(o => o.Key == key));
        }
        finally { DiagramLayout.FoldFrames = was; }
    }

    /// <summary>The message handling case: 558 px wide with the staircase, 686 px without it, its
    /// Initialize and error frames laid out in one row each.</summary>
    [Fact]
    public void A_wide_frame_folds_into_a_staircase()
    {
        var b = Size("0.14.0.2.0#2", staircase: true);
        output.WriteLine($"message case {b}");
        Assert.InRange(b.W, 1, 560);
    }

    /// <summary>By default a frame keeps its chain in one row: no node of the message case is set
    /// back under the first, and the case is as wide as its longest row (611 px, 2026-12-04).</summary>
    [Fact]
    public void By_default_a_wide_frame_stays_in_one_row()
    {
        Assert.Equal(0, DiagramLayout.FoldFrames);
        var (folded, flat) = (Size("0.14.0.2.0#2", staircase: true), Size("0.14.0.2.0#2"));
        output.WriteLine($"message case {flat}, with the staircase {folded}");
        Assert.True(flat.W > folded.W, $"{flat.W} px without the staircase, {folded.W} px with it");
        Assert.InRange(flat.W, 1, 700);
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
        var b = Size("0#14", staircase: true);
        output.WriteLine($"top case {b}");
        Assert.InRange(b.W, 1, 860);
        Assert.InRange(b.H, 1, 1095);
    }
}
