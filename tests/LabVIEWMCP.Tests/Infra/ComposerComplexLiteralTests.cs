using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A purely imaginary literal was split between the parts: the sign before the imaginary part was
/// optional, so `10i` composed as 1 + 0i and `2.5i` as 2 + 0.5i, with no refusal (2026-12-24,
/// experiments/semantic-oracle). SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerComplexLiteralTests
{
    [Theory]
    [InlineData("10i", "0+10i")]
    [InlineData("2.5i", "0+2.5i")]
    [InlineData("-12i", "0-12i")]
    [InlineData("1+2i", "1+2i")]
    public async Task An_imaginary_literal_stays_imaginary(string written, string read)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Complex literal probe.">
              <Constant _name="Z" type="complexdouble" value="{written}" outputs="value:1.z" uid="4201" uid_parent="root"/>
              <Indicator _name="R" type="complexdouble" value="0+0i" inputs="value:1.z" uid="4202" uid_parent="root"/>
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        Assert.Contains($"value=\"{read}\"", await File.ReadAllTextAsync(back));
    }
}
