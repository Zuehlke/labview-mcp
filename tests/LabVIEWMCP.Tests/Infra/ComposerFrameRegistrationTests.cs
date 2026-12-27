using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A re-registration inside an event frame, read from DQMH's API testers and then refused (2026-12-24).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerFrameRegistrationTests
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

    /// <summary>The API testers register again in their Module Did Init frame: the frame's left dynamic terminal
    /// feeds Register For Events, whose output goes to the right one.</summary>
    [Fact]
    public async Task A_registration_made_again_inside_a_frame_keeps_both_wires()
    {
        var back = await RoundTripAsync("""
            <VI _name="Probe.vi" description="Register again inside the frame.">
              <Control _name="Tick" type="ref{UserEvent}{int32.Tick}" value="" outputs="value:4200.v" uid="4200" uid_parent="root"/>
              <Node _name="Register For Events" inputs="event registration refnum:,error in (no error):,event source:4200.v" outputs="event registration refnum:4210.event registration refnum,error out:" uid="4210" uid_parent="root"/>
              <Structure _name="Event Structure" uid="4300" uid_parent="root">
                <Tunnel _id="In1" uid="4301" uid_parent="4300" inputs="value:4200.v"/>
                <CaseFrame selector=" &lt;Tick&gt;\3A User Event " uid="4310" uid_parent="4300">
                  <Tunnel _id="In1" uid="4311" uid_parent="4310" outputs="value:4311.v"/>
                  <Node _name="Register For Events" inputs="event registration refnum:4310.dyn,error in (no error):,event source:4311.v" outputs="event registration refnum:4320.event registration refnum,error out:" uid="4320" uid_parent="4310"/>
                </CaseFrame>
              </Structure>
            """ + "\n" + Tail + "\n<?lvmcp dynframe uid=\"4310\" in=\"4310.dyn\" out=\"4320.event registration refnum\"?>");
        if (back is null) return;
        var frame = Regex.Match(back, "<\\?lvmcp dynframe uid=\"\\d+\" in=\"([^\"]+)\" out=\"([^\"]+)\"\\?>");
        Assert.True(frame.Success, back);
        Assert.Contains("inputs=\"event registration refnum:" + frame.Groups[1].Value + ",", back);
        Assert.Contains("outputs=\"event registration refnum:" + frame.Groups[2].Value + ",", back);
    }
}
