using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>The parts of a complex waveform are real waveforms. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerComplexWaveformTests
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
    public async Task Complex_To_Re_Im_of_a_waveform_answers_real_waveforms()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="Waveform.">
              <Control _name="w" type="complexdoublewaveform" value="" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Node _name="Complex To Re/Im" uid="4202" uid_parent="root" inputs="x + iy:4201.v" outputs="x:4202.x,y:4202.y"/>
              <Node _name="Build Array" uid="4203" uid_parent="root" inputs="element:4202.x,element:4202.y" outputs="appended array:4203.a"/>
              <Indicator _name="both" type="array{doublewaveform}" value="[]" uid="4204" uid_parent="root" inputs="value:4203.a"/>
            </VI>
            """);
        Assert.Equal("4203.appended array", vi.Descendants("Indicator").Single().Attribute("inputs")!.Value.Split(':')[1]);
    }
}
