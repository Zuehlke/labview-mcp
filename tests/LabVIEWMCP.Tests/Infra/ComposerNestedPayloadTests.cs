using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A payload field inside a cluster, read from DQMH's Settings Editor tester and then refused (2026-12-24).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerNestedPayloadTests
{
    private const string Tail = "</VI>\n<?lvmcp dynreg uid=\"4300\" net=\"4210.event registration refnum\"?>";

    /// <summary>Compose, read back: the export of the composed VI.</summary>
    private static async Task<string?> RoundTripAsync(string xml)
    {
        if (AixmlComposer.Locate(out _) is null) return null;
        using var tree = new TempTree("lvmcp-composer-");
        await File.WriteAllTextAsync(tree.PathOf("probe.xml"), xml);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(tree.PathOf("probe.xml"), tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        return await File.ReadAllTextAsync(tree.PathOf("back.xml"));
    }

    /// <summary>An Event Data Node reads a field INSIDE a cluster of the payload, named by its path.</summary>
    [Theory]
    [InlineData("Settings.Gain")]
    [InlineData("Gain")] // an export of an older reader
    public async Task A_payload_field_inside_a_cluster_is_read_by_its_path(string field)
    {
        var back = await RoundTripAsync($"""
            <VI _name="Probe.vi" description="Read a nested payload field.">
              <Control _name="Update" type="ref{"{"}UserEvent{"}{"}cluster{"{"}cluster{"{"}string.Name,double.Gain{"}"}.Settings,int32.Code{"}"}.Update{"}"}" value="" outputs="value:4200.v" uid="4200" uid_parent="root"/>
              <Node _name="Register For Events" inputs="event registration refnum:,error in (no error):,event source:4200.v" outputs="event registration refnum:4210.event registration refnum,error out:" uid="4210" uid_parent="root"/>
              <Structure _name="Event Structure" uid="4300" uid_parent="root">
                <CaseFrame selector=" &lt;Update&gt;\3A User Event " uid="4310" uid_parent="4300">
                  <Node _name="Event Data Node" fields="{field}" outputs="{field}:4320.Gain" uid="4320" uid_parent="4310"/>
                  <Indicator _name="Out" type="double" value="0" inputs="value:4320.Gain" uid="4330" uid_parent="4310"/>
                </CaseFrame>
              </Structure>
            """ + "\n" + Tail);
        if (back is null) return;
        Assert.Contains("fields=\"Settings.Gain\"", back);
    }
}
