using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// CtlRef in the Value Change frame of an ARRAY or CLUSTER control: the strict refnum of class 0x000E
/// or 0x001E with the data type inside, as LabVIEW's own save of a composed probe wrote it (7 frames,
/// all identical, 2026-12-24). It was refused as "not measured yet".
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerCompoundCtlRefTests
{
    private static string Probe(string type, string value) => $$"""
        <VI _name="Probe.vi" description="The control reference of a compound control's event.">
          <Control _name="Data" type="{{type}}" value="{{value}}" outputs="value:4201.v" uid="4201" uid_parent="root"/>
          <Constant _name="t" type="int32" value="10" outputs="value:4202.v" uid="4202" uid_parent="root"/>
          <Structure _name="Event Structure" timeoutin="4202.v" uid="4210" uid_parent="root">
            <CaseFrame selector=" Timeout " uid="4211" uid_parent="4210"/>
            <CaseFrame selector=" &quot;Data&quot;\3A Value Change " uid="4212" uid_parent="4210">
              <Node _name="Event Data Node" fields="CtlRef" outputs="CtlRef:4213.r" uid="4213" uid_parent="4212"/>
            </CaseFrame>
          </Structure>
        </VI>
        """;

    [Theory]
    [InlineData("array{int32}", "[]", "0x000E", "Array")]
    [InlineData("cluster{int32.a,string.b}", "[0,]", "0x001E", "Cluster")]
    public async Task The_reference_is_strict_with_the_controls_data_type(string type, string value, string flags, string inner)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, Probe(type, value));
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var main = tree.PathOf("probe-main.xml");
        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("probe.vi"), "-m", main], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        // a nested type is named by its flat TypeID, its position in the consolidated list
        var reference = XElement.Load(main).Descendants("TypeDesc").First(t => (string?)t.Attribute("Label") == "CtlRef");
        Assert.Equal(flags, (string?)reference.Attribute("CtlFlags"));
        var types = reference.Parent!.Elements("TypeDesc").ToList();
        var id = (int)reference.Elements("TypeDesc").Single().Attribute("TypeID")!;
        Assert.Equal(inner, (string?)types[id].Attribute("Type"));
    }
}
