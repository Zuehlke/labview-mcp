using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Unregister an event with Not A Refnum. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerUnregisterEventTests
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
    public async Task Not_A_Refnum_unregisters_an_event()
    {
        // run in LabVIEW: the event fired afterwards does not arrive, the Event Structure times out
        if (await ComposeAsync("""
            <FixedConst _name="NREF" uid="4201" uid_parent="root" outputs="value:4201.v"/>
            <Constant _name="Tick" type="int32" uid="4202" uid_parent="root" value="7" outputs="value:4202.v"/>
            <Node _name="Create User Event" uid="4211" uid_parent="root" inputs="user event datatype:4202.v" outputs="user event:4211.u"/>
            <Node _name="Register For Events" uid="4212" uid_parent="root" inputs="event source:4211.u" outputs="event registration refnum:4212.r"/>
            <Node _name="Register For Events" uid="4213" uid_parent="root" inputs="event registration refnum:4212.r,event source:4201.v" outputs="event registration refnum:4213.r"/>
            """) is not { } vi) return;
        Assert.Matches("uid=\"4213\"[^>]*event source:4201.value", vi.Read);
    }
}
