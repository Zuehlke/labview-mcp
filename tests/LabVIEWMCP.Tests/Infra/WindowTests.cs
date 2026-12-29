using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The front panel WINDOW's place, size and scroll bars, <c>&lt;?lvmcp window left= top= width=
/// height= scrollBars=?&gt;</c> after <c>&lt;/VI&gt;</c> beside <c>behavior=</c> (measured on LabVIEW
/// 2026, 2026-12-01; docs/aixml-reference.md "Panel window"). left/top/width/height are VI Server's
/// Panel Bounds. THE FIXTURES are real (Fixtures/reader/window): VIs composed with the trailer, the
/// same after LabVIEW's save, and patched VIs - VI Server read each as Python\test_window.py lists.
/// </summary>
public sealed class WindowTests
{
    private const string Body = """
        <VI _name="Window.vi" description="Window probe.">
          <Control _name="x" type="double" outputs="value:" uid="4200" uid_parent="root" value="0"/>
        </VI>
        """;

    /// <summary>The composer and reader against LabVIEW's own files (Python\test_window.py).</summary>
    [Fact]
    public async Task The_composer_writes_the_window_LabVIEWs_save_keeps()
    {
        var bundle = PyLabview.Locate();
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_window.py");
        if (bundle is null) return;

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 180, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }

    [Fact]
    public void A_known_window_trailer_passes_the_check()
    {
        var xml = Body + "\n<?lvmcp window left=\"-300\" top=\"200\" width=\"503\" height=\"323\" scrollBars=\"false\" behavior=\"Modal\"?>\n";
        Assert.DoesNotContain(AixmlCheck.Check(xml), f => f.Code.StartsWith("windowTrailer", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_bad_key_and_value_is_an_error()
    {
        var xml = Body + "\n<?lvmcp window left=\"1.5\" top=\"20000\" width=\"0\" height=\"99999999999999999999\" " +
                  "scrollBars=\"no\" behavior=\"dialog\" size=\"3\"?>\n";

        var findings = AixmlCheck.Check(xml).Where(f => f.Code.StartsWith("windowTrailer", StringComparison.Ordinal)).ToList();

        Assert.All(findings, f => Assert.Equal(AixmlCheck.Severity.Error, f.Severity));
        Assert.Single(findings, f => f.Code == "windowTrailerUnknownKey" && f.Message.Contains("`size`"));
        foreach (var key in new[] { "left", "top", "width", "height", "scrollBars", "behavior" })
            Assert.Single(findings, f => f.Code == "windowTrailerValueInvalid" && f.Message.StartsWith(key + "=", StringComparison.Ordinal));
    }

    [Fact]
    public void A_window_trailer_before_the_end_of_the_VI_is_not_read()
    {
        var xml = Body.Replace("</VI>", "<FreeLabel comment=\"&lt;?lvmcp window size=&quot;3&quot;?&gt;\" uid=\"4201\" uid_parent=\"root\"/></VI>", StringComparison.Ordinal);
        Assert.DoesNotContain(AixmlCheck.Check(xml), f => f.Code.StartsWith("windowTrailer", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<?lvmcp window left=\"1\" top=\"2\"?>", true)]
    [InlineData("<?lvmcp window width=\"400\" behavior=\"modal\"?>", true)]
    [InlineData("<?lvmcp window scrollBars=\"false\"?>", false)]
    [InlineData("<?lvmcp window behavior=\"modal\"?>", false)]
    [InlineData("<?lvmcp window behavior=\"default\" height=\"10\"?>", true)]
    [InlineData("", false)]
    public void What_a_trailer_asks_for(string trailer, bool geometry) =>
        Assert.Equal(geometry, BulkTools.AsksForWindowGeometry(Body + "\n" + trailer));

    [Theory]
    [InlineData("<?lvmcp place at=\"4201:20,30,s60x210 4202.0:5,6\"?>", true)]
    [InlineData("<?lvmcp place page=\"4201:0\"?>", false)]
    [InlineData("<?lvmcp pane=\"4833\"?>", false)]
    [InlineData("", false)]
    public void Which_trailer_says_where_the_controls_stand(string trailer, bool places) =>
        Assert.Equal(places, BulkTools.AuthorsPlaces(Body + "\n" + trailer));

    /// <summary>The lint, the check and the composer carry the same keys and limits.</summary>
    [Fact]
    public void The_lint_the_check_and_the_composer_carry_the_same_rules()
    {
        var lint = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml_lint.py"));
        var composer = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml-pylabview", "aixml2vi.py"));
        Assert.Contains("""WINDOW_TRAILER_KEYS = ("left", "top", "width", "height", "scrollBars", "behavior")""", lint);
        Assert.Contains("""WINDOW_GEOMETRY_KEYS = ("left", "top", "width", "height", "scrollBars")""", composer);
        Assert.Contains("""WINDOW_KEYS = WINDOW_GEOMETRY_KEYS + ("behavior",)""", composer);
        Assert.Equal(["left", "top", "width", "height", "scrollBars", "behavior"], AixmlCheck.WindowTrailerKeys);
        Assert.Contains("""WINDOW_BEHAVIORS = ("default", "floating", "floating/auto-hide", "modal")""", lint);
        foreach (var behavior in AixmlCheck.WindowBehaviors)
            Assert.Contains($"\"{behavior}\": {{\"WndBit0\"", composer);
        Assert.Contains($"WINDOW_MAX_SIZE = {AixmlCheck.WindowMaxSize}", lint);
        Assert.Contains($"WINDOW_MAX_SIZE = {AixmlCheck.WindowMaxSize}", composer);
        Assert.Contains($"WINDOW_MAX_POS = {AixmlCheck.WindowMaxPos}", lint);
        Assert.Contains($"WINDOW_MAX_POS = {AixmlCheck.WindowMaxPos}", composer);
    }
}
