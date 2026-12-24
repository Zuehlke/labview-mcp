using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>The results of Scan String For Tokens are no arrays. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerScanTokensTests
{
    [Fact]
    public async Task The_offset_past_a_token_is_one_number_whatever_the_operators_are()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Tokens.">
              <Constant type="array{string}" value="[%f,*]" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Constant type="int32" value="0" uid="4203" uid_parent="root" outputs="value:4203.v"/>
              <Node _name="Scan String For Tokens" uid="4202" uid_parent="root" inputs="operators (none):4201.v,offset:4203.v" outputs="offset past token:4202.o"/>
              <Node _name="Build Array" uid="4204" uid_parent="root" inputs="element:4202.o" outputs="appended array:4204.a"/>
              <Indicator _name="offsets" type="array{int32}" value="[]" uid="4205" uid_parent="root" inputs="value:4204.a"/>
            </VI>
            """);
        var bundle = tree.PathOf("bundle");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, tree.PathOf("Probe.vi"), "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        // an array of arrays would be built from a wrongly typed offset: two dimensions
        Assert.DoesNotMatch(@"<Dimension[^>]*/>\s*<Dimension", File.ReadAllText(Path.Combine(bundle, "Probe.xml")));
    }
}
