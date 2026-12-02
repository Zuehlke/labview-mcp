using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// lvbd_fan_route.py --comments: a comment the planner wrapped anew gets its size in the saved VI
/// (docs/diagram-layout.md section 7z). The Python side runs against a REAL
/// laid-out VI (Fixtures/layout/comments); SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class CommentSizeTests
{
    [Fact]
    public async Task A_wrapped_comment_gets_its_size_in_the_file()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_comment_size.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}

/// <summary>
/// The sizes a comment can take when the planner places it (7z): its own first, then its text
/// wrapped at other widths, each box holding all of its lines. A one-line comment keeps its line.
/// Fixture: the REAL dump of the Logger actor's Log Line Msg Do.vi (LVMCP_Wochentest_2026-11-30).
/// </summary>
public sealed class CommentWrapPlanTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void A_block_of_lines_can_be_wrapped_anew_and_a_one_liner_cannot()
    {
        var model = LabVIEWMcp.Layout.DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "af-log-line-do-original.txt")));
        var block = model.Top.Objects.Single(o => o.Index == 1);           // 232 x 105, seven lines
        var sizes = LabVIEWMcp.Layout.DiagramLayout.CommentSizes(block).ToList();
        output.WriteLine(string.Join(", ", sizes.Select(z => $"{z.W}x{z.H}")));
        Assert.Equal((block.Box.W, block.Box.H), sizes[0]);
        Assert.True(sizes.Count > 2, "no other width for a block of seven lines");
        foreach (var (w, h) in sizes.Skip(1))
            Assert.True(h >= LabVIEWMcp.Layout.TextMetrics.WrappedLines(block.Text!, w - LabVIEWMcp.Layout.DiagramLayout.CommentPadW)
                             * LabVIEWMcp.Layout.TextMetrics.LineHeight, $"{w}x{h} cannot hold its lines");
        // a one-line comment: its own size only
        var line = model.Diagrams["0.3.1"].Objects.Single(o => o.IsText);
        Assert.True(line.Box.H > 15 || LabVIEWMcp.Layout.DiagramLayout.CommentSizes(line).Count() == 1);
    }
}

/// <summary>
/// lvbd_post_layout.py writes the heap the router and the view fit wrote as separate steps, and
/// the router's indexed search answers what its full scan answered (docs/diagram-layout.md 7aa).
/// Runs against the REAL Status Updated.vi; SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class PostLayoutTests
{
    [Fact]
    public async Task One_process_writes_what_the_separate_steps_wrote()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_post_layout.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}
