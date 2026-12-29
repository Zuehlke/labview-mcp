using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The frame values of a Case Structure against its selector's type. The stored ranges expected here
/// were read off LabVIEW's own save after {LV.CaseStructure} Frame Names was written (2026-12-24).
/// A range past the type is what made LabVIEW abort on load (ComposerEnumCaseNumberTests).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerCaseFrameValueTests
{
    private static string Probe(string type, string first, string second) => $$"""
        <VI _name="Probe.vi" description="Case frames by number.">
          <Constant _name="s" type="{{type}}" value="0" outputs="value:4201.v" uid="4201" uid_parent="root"/>
          <Structure _name="Case Structure" selectin="4201.v" uid="4210" uid_parent="root">
            <CaseFrame selector="{{first}}" selectout="" uid="4211" uid_parent="4210">
              <Constant _name="a" type="int32" value="10" outputs="value:4212.v" uid="4212" uid_parent="4211"/>
              <Tunnel _id="Out1" inputs="value:4212.v" uid="4213" uid_parent="4211"/>
            </CaseFrame>
            <CaseFrame selector="{{second}}" selectout="" uid="4214" uid_parent="4210">
              <Constant _name="b" type="int32" value="20" outputs="value:4215.v" uid="4215" uid_parent="4214"/>
              <Tunnel _id="Out1" inputs="value:4215.v" uid="4216" uid_parent="4214"/>
            </CaseFrame>
            <Tunnel _id="Out1" outputs="value:4217.v" uid="4217" uid_parent="4210"/>
          </Structure>
          <Indicator _name="Out" type="int32" value="0" inputs="value:4217.v" uid="4218" uid_parent="root"/>
        </VI>
        """;

    [Theory]
    [InlineData("uint8", "6..4", "32", "4,6,1,1")]
    [InlineData("int32", "1, 1", "32", "1,1,0,0")]
    [InlineData("int32", "5, 4..6", "32", "4,6,1,1")]
    [InlineData("uint32", "3000000000", "32", "-1294967296,-1294967296,0,0")]
    [InlineData("uint32", "5..", "32", "5,-1,1,3")]
    [InlineData("int64", "3000000000", "64", "3000000000,3000000000,0,0")]
    [InlineData("int64", "5..", "64", "5,9223372036854775807,1,3")]
    [InlineData("uint64", "5..", "64", "5,-1,1,3")]
    public async Task Ranges_are_stored_as_LabVIEW_stores_them(string type, string frame, string bits, string stored)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, Probe(type, frame, "Default"));
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("probe.vi"), "-m", tree.PathOf("probe-main.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var heap = XElement.Load(Directory.GetFiles(tree.Root, "*_BDHb.xml").Single());
        Assert.Equal([stored], heap.Descendants("SelectRangeArray" + bits).Elements().Select(r => string.Join(",",
            new[] { "start", "end", "startRangeType", "endRangeType" }.Select(k => (string?)r.Element(k)))));
    }

    [Theory]
    [InlineData("uint8", "300", "Default", "outside the selector's type")]
    [InlineData("uint8", "-1", "Default", "outside the selector's type")]
    [InlineData("int8", "100..200", "Default", "outside the selector's type")]
    [InlineData("int32", "1", "Default, 1", "must be unique")]
    [InlineData("int32", "1..5", "Default, 4..8", "must be unique")]
    [InlineData("int32", "Default", "Default, 1", "two frames are Default")]
    public async Task What_no_selector_can_hold_is_refused_by_name(string type, string first, string second, string why)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, Probe(type, first, second));
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.NotEqual(0, Res.Int(composed, "errorCode"));
        Assert.Contains(why, Res.Str(composed, "errorMessage"));
    }

    [Theory]
    [InlineData("uint32", "3000000000..")]
    [InlineData("int64", "..-5, 7")]
    [InlineData("uint64", "3, 18446744073709551615")]
    public async Task A_wide_selector_reads_back_as_it_was_written(string type, string frame)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, Probe(type, frame, "Default"));
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        Assert.Equal(frame, ((string?)XElement.Load(back).Descendants("CaseFrame").First().Attribute("selector"))!.Trim().Replace("\\2C", ","));
    }
}
