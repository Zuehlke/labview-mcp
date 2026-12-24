using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// `Disabled` of a Property Node reads like a uint8 and is an ENUM of three items. Numeric frames on
/// that wire were written as they stood - `3`, or 255 for an open end - and LabVIEW aborted on load
/// ("Fatal insanities", fpsane.cpp 560; 2026-12-24, experiments/semantic-oracle, seed 140145).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerEnumCaseNumberTests
{
    private static string Probe(string first, string second) => $$"""
        <VI _name="Probe.vi" description="Numeric frames on an enum wire.">
          <Control _name="Level" type="int32" value="0" outputs="value:4201.v" uid="4201" uid_parent="root"/>
          <Node _name="Property Node" fields="read+Disabled" type="{LV.Digital}" link="Level" inputs="error in (no error):" outputs="error out:,Disabled:4202.v" uid="4202" uid_parent="root"/>
          <Structure _name="Case Structure" selectin="4202.v" uid="4210" uid_parent="root">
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

    [Fact]
    public async Task Numbers_become_the_enums_items_and_an_open_end_its_last_one()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, Probe("0", "1.."));
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("probe.vi"), "-m", tree.PathOf("probe-main.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var heap = XElement.Load(Directory.GetFiles(tree.Root, "*_BDHb.xml").Single());
        Assert.Equal(["0-0", "1-2"], heap.Descendants("SelectRangeArray32").Elements()
            .Select(r => $"{(string?)r.Element("start")}-{(string?)r.Element("end")}"));
    }

    [Theory]
    [InlineData("0", "Default, 3")]
    [InlineData("0", "Default, 5..")]
    public async Task A_number_past_the_last_item_is_refused_by_name(string first, string second)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, Probe(first, second));
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.NotEqual(0, Res.Int(composed, "errorCode"));
        Assert.Contains("ENUM of 3 items", Res.Str(composed, "errorMessage"));
        Assert.Contains("outside the 3 items of the enum", Res.Str(composed, "errorMessage"));
    }
}
