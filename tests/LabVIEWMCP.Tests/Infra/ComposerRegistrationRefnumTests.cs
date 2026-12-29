using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Compose a registration refnum of clusters of user events. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerRegistrationRefnumTests
{
    private static async Task<(XDocument Panel, string Read)?> ComposeAsync(string elements, string trailer = "")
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
        return (XDocument.Load(Path.Combine(bundle, "Probe_FPHb.xml")), await File.ReadAllTextAsync(back));
    }

    [Fact]
    public async Task A_registration_refnum_may_hold_clusters_of_user_events()
    {
        const string type = "ref{EventReg}{cluster{ref{UserEvent}{bool.Stop}.Stop,ref{UserEvent}{double.Count}.Count}.Worker Events}";
        if (await ComposeAsync($$"""
            <Control _name="reg" type="{{type}}" uid="4201" uid_parent="root" value="" outputs="value:4201.v"/>
            <Indicator _name="reg out" type="{{type}}" uid="4202" uid_parent="root" value="" inputs="value:4201.v"/>
            """) is not { } vi) return;
        Assert.Contains($"_name=\"reg out\" type=\"{type}\"", vi.Read);
        // the indicator's part brought its donor's event data along: "Insane Cluster {value}" on load
        Assert.DoesNotContain("measurement", vi.Panel.ToString());
    }
}
