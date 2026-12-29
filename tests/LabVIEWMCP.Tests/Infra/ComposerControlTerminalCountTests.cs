using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A control counts its own terminals and locals, not those of the VI its part was cut from.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerControlTerminalCountTests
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

    [Theory]
    [InlineData("Control", "int16", "stdSlide", "0")]
    [InlineData("Indicator", "int32", "stdSlide", "0")]
    [InlineData("Control", "array{complexextended}", null, "[]")]
    public async Task A_control_counts_its_own_terminals_not_its_parts(string tag, string type, string? cls, string value)
    {
        // One terminal and one local are 2. A higher count is a null terminal, which ends LabVIEW on load.
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var net = tag == "Control" ? "outputs" : "inputs";
        await TwiceAsync(tree, $"""
            <VI _name="Probe.vi" description="Terminals.">
              <{tag} _name="c" type="{type}" value="{value}" uid="4201" uid_parent="root" {net}="value:"/>
              <Node _name="Local Variable" uid="4202" uid_parent="root" element="c" outputs="c:4202.v"/>
              <Indicator _name="o" type="{type}" value="{value}" uid="4203" uid_parent="root" inputs="value:4202.v"/>
            </VI>
            """ + (cls is null ? "" : $"\n<?lvmcp fpclass uid=\"4201\" class=\"{cls}\"?>\n"));
        var bundle = PyLabview.Locate();
        Assert.NotNull(bundle);
        var dir = Directory.CreateDirectory(tree.PathOf("x")).FullName;
        var extract = await PyLabview.RunAsync(bundle!, bundle!.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("again.vi"), "-m", Path.Combine(dir, "again.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var counts = XElement.Load(Directory.GetFiles(dir, "*_FPHb.xml").Single()).Descendants("termListLength")
            .Where(t => t.Parent!.Attribute("class")?.Value == "fPDCO").Select(t => t.Value.Trim()).Order();
        Assert.Equal(["1", "2"], counts);
    }
}
