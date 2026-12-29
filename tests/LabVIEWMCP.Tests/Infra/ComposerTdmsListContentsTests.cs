using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Type TDMS List Contents by its group name input. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerTdmsListContentsTests
{
    private static async Task<(XDocument Heap, XDocument Main, string Read)?> ComposeAsync(string elements, string trailer = "")
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Probe.\">\n{elements}\n</VI>\n{trailer}");
        var (vi, back, bundle) = (tree.PathOf("Probe.vi"), tree.PathOf("back.xml"), tree.PathOf("bundle"));
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, vi, "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return (XDocument.Load(Path.Combine(bundle, "Probe_BDHb.xml")), XDocument.Load(Path.Combine(bundle, "Probe.xml")),
            await File.ReadAllTextAsync(back));
    }

    [Theory]
    [InlineData("group name:4201.v", 1)]
    [InlineData("group name:", 2)]
    public async Task TDMS_List_Contents_answers_one_groups_channels_as_a_1D_array(string group, int dimensions)
    {
        var index = dimensions == 1 ? "index:" : "index (row):4203.v,index (col):4203.v";
        if (await ComposeAsync($$"""
            <Constant _name="group" type="string" uid="4201" uid_parent="root" value="G" outputs="value:4201.v"/>
            <Constant _name="at" type="int32" uid="4203" uid_parent="root" value="0" outputs="value:4203.v"/>
            <Control _name="file" type="ref{TDMSFile}" uid="4202" uid_parent="root" value="" outputs="value:4202.v"/>
            <Node _name="TDMS List Contents" uid="4210" uid_parent="root" inputs="tdms file:4202.v,{{group}}" outputs="group/channel names:4210.n"/>
            <Node _name="Index Array" uid="4211" uid_parent="root" inputs="array:4210.n,{{index}}" outputs="element:4211.e"/>
            <Indicator _name="first" type="string" uid="4220" uid_parent="root" value="" inputs="value:4211.e"/>
            """) is not { } vi) return;
        Assert.Contains("inputs=\"value:4211.element\"", vi.Read);
    }
}
