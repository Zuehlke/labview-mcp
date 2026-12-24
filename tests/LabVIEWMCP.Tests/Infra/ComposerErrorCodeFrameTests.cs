using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// An error case with frames for single error codes was refused as an enum case on a cluster.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerErrorCodeFrameTests
{
    private static async Task<XElement> TwiceAsync(TempTree tree, string aixml)
    {
        var tools = new AixmlTools();
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, aixml);
        foreach (var (from, name) in new[] { (xml, "probe"), (tree.PathOf("probe.back.xml"), "again") })
        {
            var composed = await tools.ConvertAixmlToViAsync(from, tree.PathOf(name + ".vi"), checkExecutable: false);
            Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
            await tools.ConvertViToAixmlAsync(tree.PathOf(name + ".vi"), tree.PathOf(name + ".back.xml"));
        }
        return XDocument.Load(tree.PathOf("again.back.xml")).Root!;
    }

    [Fact]
    public async Task An_error_case_keeps_its_frames_for_single_codes()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        string[] selectors = ["No Error", @"Error 1..5", @"Error 6\2C 10\2C 20", @"Error -9..-3\2C 100..", "Default"];
        var vi = await TwiceAsync(tree, $"""
            <VI _name="Probe.vi" description="Error codes.">
              <Constant type="{"cluster{bool.status,int32.code,string.source}"}" value="[true,7,]" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Structure _name="Case Structure" uid="4210" uid_parent="root" selectin="4201.v">
                {string.Concat(selectors.Select((x, i) => $"<CaseFrame selector=\"{x}\" uid=\"{4220 + i}\" uid_parent=\"4210\" selectout=\"\"/>"))}
              </Structure>
            </VI>
            """);
        Assert.Equal(selectors, vi.Descendants("CaseFrame").Select(f => f.Attribute("selector")!.Value));
    }
}
