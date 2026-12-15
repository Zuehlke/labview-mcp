using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// <c>labelVisible="true"</c> on a Constant keeps its label SHOWN through the composer's
/// tidyConstants, which hides every other constant's label (2026-12-15). The gap report of
/// 2026-12-14 wrote <c>label="visible"</c>, which the composer dropped in silence, and the only
/// switch was the server-wide AIXML2VI_NO_TIDY. The composer case skips without the bundled
/// interpreter.
/// </summary>
public sealed class LabelVisibleTests
{
    private const string Probe = """
        <?xml version="1.0" encoding="UTF-8"?>
        <VI _name="Label.vi" description="labelVisible probe.">
          <Constant _name="Gain" type="double" labelVisible="true" outputs="value:4200.value" uid="4200" uid_parent="root" value="2"/>
          <Constant _name="Offset" type="double" outputs="value:4201.value" uid="4201" uid_parent="root" value="1"/>
          <Indicator _name="gain out" type="double" inputs="value:4200.value" uid="4210" uid_parent="root" value="0"/>
          <Indicator _name="offset out" type="double" inputs="value:4201.value" uid="4211" uid_parent="root" value="0"/>
        </VI>
        """;

    /// <summary>The composed label parts (Python\test_label_visible.py).</summary>
    [Fact]
    public async Task The_composer_keeps_only_the_asked_label_shown()
    {
        var bundle = PyLabview.Locate();
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_label_visible.py");
        if (bundle is null) return;

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 120, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }

    [Fact]
    public void A_bad_value_is_an_error_and_label_on_a_constant_a_warning()
    {
        Assert.DoesNotContain(AixmlCheck.Check(Probe), f => f.Code.StartsWith("label", StringComparison.Ordinal));

        var xml = Probe.Replace("labelVisible=\"true\"", "labelVisible=\"visible\"", StringComparison.Ordinal)
                       .Replace("<Constant _name=\"Offset\"", "<Constant _name=\"Offset\" label=\"visible\"", StringComparison.Ordinal);
        var findings = AixmlCheck.Check(xml).Where(f => f.Code.StartsWith("label", StringComparison.Ordinal))
                                 .Select(f => (f.Code, f.Uid, f.Severity)).OrderBy(f => f.Uid).ToList();

        Assert.Equal(
            [("labelVisibleUnknown", "4200", AixmlCheck.Severity.Error), ("labelOnConstant", "4201", AixmlCheck.Severity.Warning)],
            findings);
    }

    /// <summary>The lint carries the same rule, or the two drift (CLAUDE.md).</summary>
    [Fact]
    public void The_lint_carries_the_same_rule()
    {
        var lint = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml_lint.py"));
        Assert.Contains("label-visible-unknown", lint);
        Assert.Contains("label-on-constant", lint);
    }

    [Fact]
    public void On_grpc_labelVisible_is_stripped_and_the_constant_named()
    {
        var (aixml, ignored, stripped) = FrontPanelState.Strip(Probe);

        Assert.True(stripped);
        Assert.DoesNotContain("labelVisible=", aixml);   // the description names it as text
        Assert.Equal(["Gain"], ignored);

        var (_, defaultOnly, _) = FrontPanelState.Strip(Probe.Replace("\"true\"", "\"false\"", StringComparison.Ordinal));
        Assert.Empty(defaultOnly);
    }
}
