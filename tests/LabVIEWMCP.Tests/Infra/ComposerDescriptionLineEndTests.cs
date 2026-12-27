using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A CR LF in a VI description came back as two line feeds - every VI of a DQMH module has one (2026-12-24).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerDescriptionLineEndTests
{
    [Fact]
    public async Task Line_ends_survive()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="First\0D\0ASecond\0AThird">
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        var read = XDocument.Load(back).Root!;
        Assert.Equal(@"First\0D\0ASecond\0AThird", (string?)read.Attribute("description"));
    }
}
