using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A case string holding two dots was refused as a range (2026-12-24, experiments/semantic-oracle/ops_strings.py).
/// SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerCaseStringDotsTests
{
    private static async Task<string?> ComposeAndReadBackAsync(TempTree tree, string body)
    {
        if (AixmlComposer.Locate(out _) is null) return null;
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="String probe.">
            {body}
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        var again = await tools.ConvertAixmlToViAsync(back, tree.PathOf("again.vi"), checkExecutable: false);
        Assert.True(Res.Int(again, "errorCode") == 0, Res.Str(again, "errorMessage"));
        return await File.ReadAllTextAsync(back);
    }

    /// <summary>Any quoted case string holding two dots was taken for a range and refused.</summary>
    [Theory]
    [InlineData("&quot;a..c&quot;")]
    [InlineData("&quot;..&quot;")]
    public async Task A_case_string_holding_two_dots_is_one_string(string selector)
    {
        using var tree = new TempTree("lvmcp-composer-");
        var back = await ComposeAndReadBackAsync(tree, $"""
              <Constant _name="Text" type="string" value="x" outputs="value:4203.v" uid="4203" uid_parent="root"/>
              <Structure _name="Case Structure" selectin="4203.v" uid="4210" uid_parent="root">
                <CaseFrame selector="{selector}" selectout="" uid="4211" uid_parent="4210"/>
                <CaseFrame selector="Default" selectout="" uid="4212" uid_parent="4210"/>
              </Structure>
            """);
        if (back is null) return;
        Assert.Contains($"selector=\"{selector}\"", back);
    }
}
