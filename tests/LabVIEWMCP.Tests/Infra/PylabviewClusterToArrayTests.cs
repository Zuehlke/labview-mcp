using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// aixml2vi.py typed <c>Cluster To Array</c>'s output as its part donor's array of DOUBLE, whatever
/// cluster was wired: a cluster of three strings, indexed into a string case, was refused as
/// "Case Structure: string selectors on a NumFloat64 wire" - in two ATM cold builds in a row
/// (docs/cold-build-atm-pc-cold-1.md and -cold-2.md, §3.4). The probe below is that shape and
/// reproduced the refusal before the fix (2026-12-08); composed, LabVIEW ran it as expected.
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class PylabviewClusterToArrayTests
{
    private static bool ComposerHere() => AixmlComposer.Locate(out _) is not null;

    private static string Probe(string fields) => $$"""
        <VI _name="C2A.vi" description="Cluster To Array probe.">
          <Control _name="Menu" type="cluster{{{fields}}}" value="[a,b,c]" outputs="value:4200.value" uid="4200" uid_parent="root"/>
          <Control _name="Item" type="int32" value="0" outputs="value:4201.value" uid="4201" uid_parent="root"/>
          <Node _name="Cluster To Array" inputs="cluster:4200.value" outputs="array:4210.array" uid="4210" uid_parent="root"/>
          <Node _name="Index Array" inputs="array:4210.array,index:4201.value" outputs="element:4211.element" uid="4211" uid_parent="root"/>
          <Structure _name="Case Structure" selectin="4211.element" uid="4220" uid_parent="root">
            <CaseFrame label="a" selector="&quot;a&quot;" selectout="" uid="4221" uid_parent="4220">
              <Constant _name="one" outputs="value:4222.value" type="int32" uid="4222" uid_parent="4221" value="1"/>
              <Tunnel _id="Out1" inputs="value:4222.value" uid="4223" uid_parent="4221"/>
            </CaseFrame>
            <CaseFrame label="other" selector="Default" selectout="" uid="4224" uid_parent="4220">
              <Constant _name="zero" outputs="value:4225.value" type="int32" uid="4225" uid_parent="4224" value="0"/>
              <Tunnel _id="Out1" inputs="value:4225.value" uid="4226" uid_parent="4224"/>
            </CaseFrame>
            <Tunnel _id="Out1" outputs="value:4230.value" uid="4230" uid_parent="4220"/>
          </Structure>
          <Indicator _name="Code" type="int32" value="0" inputs="value:4230.value" uid="4240" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public async Task Cluster_To_Array_of_strings_feeds_a_string_case()
    {
        if (!ComposerHere()) return;
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("c2a.xml");
        await File.WriteAllTextAsync(xml, Probe("string.A,string.B,string.C"));

        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, server.TempPath("c2a.vi"), checkExecutable: false, backend: "pylabview");

        Assert.Equal(0, Res.Int(composed, "errorCode"));
    }

    [Fact]
    public async Task Cluster_To_Array_refuses_a_cluster_of_mixed_types()
    {
        if (!ComposerHere()) return;
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("c2a-mixed.xml");
        await File.WriteAllTextAsync(xml, Probe("string.A,int32.B,string.C"));

        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, server.TempPath("c2a-mixed.vi"), checkExecutable: false, backend: "pylabview");

        Assert.NotEqual(0, Res.Int(composed, "errorCode"));
        Assert.Contains("fields differ in type", Res.Str(composed, "errorMessage"));
    }
}
