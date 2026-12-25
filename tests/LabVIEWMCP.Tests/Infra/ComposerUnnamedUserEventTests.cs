using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Take an unnamed user event as the registration's only one. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerUnnamedUserEventTests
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

    [Fact]
    public async Task An_unnamed_user_event_is_the_registrations_only_one()
    {
        // NI's SM Wait for Transition.vi: the refnum control's event carries no label, the frame says ` User Event `
        if (await ComposeAsync("""
            <Control _name="Reg" type="ref{EventReg}{ref{UserEvent}{string.Msg}}" uid="4201" uid_parent="root" value="" outputs="value:4201.v"/>
            <Structure _name="Event Structure" uid="4203" uid_parent="root">
              <Tunnel _id="In1" uid="4204" uid_parent="4203" inputs="value:4201.v"/>
              <CaseFrame selector=" User Event " uid="4205" uid_parent="4203">
                <Tunnel _id="In1" uid="4206" uid_parent="4205" outputs="value:"/>
                <Node _name="Event Data Node" uid="4207" uid_parent="4205" fields="Msg" outputs="Msg:4207.d"/>
                <Indicator _name="last" type="string" uid="4208" uid_parent="4205" value="" inputs="value:4207.d"/>
              </CaseFrame>
            </Structure>
            """) is not { } vi) return;
        Assert.Contains("User Event \"", vi.Read);
        Assert.Contains("fields=\"Msg\"", vi.Read);
    }
}
