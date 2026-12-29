using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// `Search and Replace String` calls its terminal `case sensitive?` and ignores case when it is
/// TRUE, so a document written by the name does the opposite in silence (2026-12-24). The composer
/// takes `ignore case?` for the same terminal. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerIgnoreCaseAliasTests
{
    [Fact]
    public async Task Ignore_case_is_the_terminal_LabVIEW_calls_case_sensitive()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Ignore case probe.">
              <Constant _name="Text" type="string" value="Abc" outputs="value:4201.v" uid="4201" uid_parent="root"/>
              <Constant _name="Find" type="string" value="a" outputs="value:4202.v" uid="4202" uid_parent="root"/>
              <Constant _name="Ignore" type="bool" value="true" outputs="value:4203.v" uid="4203" uid_parent="root"/>
              <Node _name="Search and Replace String" inputs="input string:4201.v,search string:4202.v,ignore case?:4203.v" outputs="result string:4204.v" uid="4204" uid_parent="root"/>
              <Indicator _name="Out" type="string" value="" inputs="value:4204.v" uid="4205" uid_parent="root"/>
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        Assert.Matches("case sensitive\\?:[^,\"]+", await File.ReadAllTextAsync(back));
    }
}
