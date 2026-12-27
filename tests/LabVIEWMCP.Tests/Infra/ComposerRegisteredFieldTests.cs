using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// User events named by the cluster field they are registered from, and a datatype that comes through a
/// tunnel: read from DQMH's modules and then refused (2026-12-24).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerRegisteredFieldTests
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

    /// <summary>A module's Main.vi registers the fields of its request cluster one by one: the event is named by the
    /// FIELD, whatever its payload is called, also when the field comes through a tunnel.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_registered_cluster_field_names_the_event(bool tunnel)
    {
        const string register = "<Node _name=\"Register For Events\" inputs=\"event registration refnum:,error in (no error):,event source:NET\" outputs=\"event registration refnum:4210.event registration refnum,error out:\" uid=\"4210\" uid_parent=\"PARENT\"/>";
        const string handler = """
            <Structure _name="Event Structure" uid="4300" uid_parent="PARENT">
              <CaseFrame selector=" &lt;Calibrate&gt;\3A User Event " uid="4310" uid_parent="4300">
                <Node _name="Event Data Node" fields="Code" outputs="Code:4320.Code" uid="4320" uid_parent="4310"/>
                <Indicator _name="Out" type="int32" value="0" inputs="value:4320.Code" uid="4330" uid_parent="4310"/>
              </CaseFrame>
            </Structure>
            """;
        var body = tunnel
            ? "<Structure _name=\"While Loop\" count=\"4250.value\" uid=\"4250\" uid_parent=\"root\">"
              + "<Tunnel _id=\"In1\" uid=\"4251\" uid_parent=\"4250\" inputs=\"value:4201.Calibrate\" outputs=\"value:4251.v\"/>"
              + (register + handler).Replace("NET", "4251.v").Replace("PARENT", "4250")
              + "<Constant type=\"bool\" value=\"true\" outputs=\"value:4260.v\" uid=\"4260\" uid_parent=\"4250\"/>"
              + "<Condition inputs=\"value:4260.v\" value=\"stop\" uid=\"4261\" uid_parent=\"4250\"/></Structure>"
            : (register + handler).Replace("NET", "4201.Calibrate").Replace("PARENT", "root");
        var back = await RoundTripAsync("""
            <VI _name="Probe.vi" description="Register one field of a cluster of events.">
              <Control _name="Requests" type="cluster{ref{UserEvent}{cluster{int32.Code}.Stop Argument}.Stop,ref{UserEvent}{cluster{int32.Code}.Calibrate Argument}.Calibrate}" value="[,]" outputs="value:4200.v" uid="4200" uid_parent="root"/>
              <Node _name="Unbundle By Name" fields="Calibrate" inputs="input cluster:4200.v" outputs="Calibrate:4201.Calibrate" uid="4201" uid_parent="root"/>
            """ + "\n" + body + "\n" + Tail);
        if (back is null) return;
        Assert.Contains("&lt;Calibrate&gt;\\3A User Event ", back);
    }

    /// <summary>The label that names an event is the source's, also when a tunnel lies in between.</summary>
    [Fact]
    public async Task Create_User_Event_takes_its_name_through_a_tunnel()
    {
        var back = await RoundTripAsync("""
            <VI _name="Probe.vi" description="Create an event inside a loop.">
              <Constant _name="Progress" type="int32" value="0" outputs="value:4200.v" uid="4200" uid_parent="root"/>
              <Structure _name="While Loop" count="4250.value" uid="4250" uid_parent="root">
                <Tunnel _id="In1" uid="4251" uid_parent="4250" inputs="value:4200.v" outputs="value:4251.v"/>
                <Node _name="Create User Event" inputs="user event datatype:4251.v,error in:" outputs="user event:4202.user event,error out:" uid="4202" uid_parent="4250"/>
                <Node _name="Destroy User Event" inputs="user event:4202.user event,error in:" outputs="error out:" uid="4203" uid_parent="4250"/>
                <Constant type="bool" value="true" outputs="value:4260.v" uid="4260" uid_parent="4250"/>
                <Condition inputs="value:4260.v" value="stop" uid="4261" uid_parent="4250"/>
              </Structure>
            </VI>
            """);
        if (back is null) return;
        Assert.Contains("_name=\"Create User Event\"", back);
    }
}
