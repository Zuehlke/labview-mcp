using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The root class LabVIEW Object on a panel, as a constant and inside a constant: it is built in, so there is no
/// .lvclass to find and no link record to write.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerLabVIEWObjectTests
{
    private static async Task<string> ComposeAsync(TempTree tree, string xml, string vi)
    {
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, vi, checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var back = Path.ChangeExtension(vi, ".back.xml");
        await new AixmlTools().ConvertViToAixmlAsync(vi, back);
        return back;
    }

    /// <summary>compose, read, and compose what was read: the edit route with nothing edited</summary>
    private static async Task<string> FirstExportAsync(TempTree tree, string aixml)
    {
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, aixml);
        var first = await ComposeAsync(tree, xml, tree.PathOf("probe.vi"));
        await ComposeAsync(tree, first, tree.PathOf("again.vi"));
        return await File.ReadAllTextAsync(first);
    }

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
    public async Task The_root_class_on_a_panel_needs_no_class_file()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var back = await FirstExportAsync(tree, """
            <VI _name="Probe.vi" description="Root class probe.">
              <Control _name="object" type="ref{UDClassInst}" value="" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Indicator _name="object out" type="ref{UDClassInst}" value="" uid="4202" uid_parent="root" inputs="value:4201.v"/>
            </VI>
            <?lvmcp classes uid="4201" names="LabVIEW Object"?>
            <?lvmcp classes uid="4202" names="LabVIEW Object"?>
            """);
        Assert.Contains("names=\"LabVIEW Object\"", back);
    }

    [Fact]
    public async Task The_root_class_is_composed_as_a_constant_and_flagged_as_the_root()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="LabVIEW Object.">
              <Constant _name="Task" type="ref{UDClassInst}" value="" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Indicator _name="out" type="ref{UDClassInst}" value="" uid="4202" uid_parent="root" inputs="value:4201.v"/>
            </VI>
            <?lvmcp classes uid="4201" names="LabVIEW Object"?>
            <?lvmcp classes uid="4202" names="LabVIEW Object"?>
            """);
        // Without the bit LabVIEW loads the VI broken, though it composes and reads back the same.
        var bundle = PyLabview.Locate();
        Assert.NotNull(bundle);
        var dir = Directory.CreateDirectory(tree.PathOf("x")).FullName;
        var extract = await PyLabview.RunAsync(bundle!, bundle!.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("again.vi"), "-m", Path.Combine(dir, "again.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        foreach (var heap in new[] { "*_FPHb.xml", "*_BDHb.xml" })
        {
            var obj = XElement.Load(Directory.GetFiles(dir, heap).Single()).DescendantsAndSelf()
                .Single(e => e.Attribute("class")?.Value == "udClassDDO");
            Assert.NotEqual(0, int.Parse(obj.Element("objFlags")!.Value) & 0x200000);
        }
    }

    [Fact]
    public async Task An_array_constant_of_the_root_class_is_composed()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="Objects.">
              <Constant type="array{ref{UDClassInst}}" value="[]" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Node _name="Array Size" uid="4203" uid_parent="root" inputs="array:4201.v" outputs="size(s):4203.s"/>
              <Indicator _name="n" type="int32" value="0" uid="4202" uid_parent="root" inputs="value:4203.s"/>
            </VI>
            <?lvmcp classes uid="4201" names="LabVIEW Object"?>
            """);
        Assert.Equal("array{ref{UDClassInst}}", vi.Element("Constant")!.Attribute("type")!.Value);
    }
}
