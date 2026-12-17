using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// An error cluster constant is composed the way NI places one - viewed as an icon, framed in the
/// error colour - not as a full cluster in pink (user-forum feedback, 2026-11-11: "an Error Cluster
/// constant viewed as an Icon but the color is pink, not brown"). The values are NI's own, read off
/// Constant-to-Constant Resampling.vi and rendered on LabVIEW 2026; the flags alone gave a PINK icon,
/// so the frame colour is asserted too. SKIPS where the bundled interpreter or the composer is missing.
/// </summary>
public sealed class ErrorConstantLookTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "errconst-" + Guid.NewGuid().ToString("n")[..8]);

    public ErrorConstantLookTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task<XElement?> ComposedClusterAsync(string type, string value = "[false,0,]", string? ctl = null)
    {
        var setup = AixmlComposer.Locate(out _);
        var bundle = PyLabview.Locate();
        if (setup is null || bundle is null) return null;
        var xml = Path.Combine(_dir, "probe.xml");
        var vi = Path.Combine(_dir, "Probe.vi");
        var bind = ctl is null ? "" : $" ctl=\"{ctl.Replace("\\", "\\5C")}\"";
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="x">
              <Constant _name="c" outputs="value:4230.value" type="{type}" uid="4230" uid_parent="root" value="{value}"{bind}/>
              <Indicator _name="o" inputs="value:4230.value" type="{type}" uid="4231" uid_parent="root" value="{value}"/>
            </VI>
            """);
        var composed = await AixmlComposer.ComposeAsync(setup, xml, vi, [], 300, default);
        Assert.True(composed.Written, composed.Message);
        var x = Path.Combine(_dir, "x");
        Directory.CreateDirectory(x);
        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", Path.Combine(x, "Probe.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var heap = XElement.Load(Directory.GetFiles(x, "*_BDHb.xml").Single());
        var ddo = heap.Descendants("ddo").Single(d => (string?)d.Attribute("uid") == "4230");
        // a bound constant: the typedef holder takes the uid, the cluster is its body part
        return (string?)ddo.Attribute("class") == "typeDef"
            ? ddo.Element("partsList")!.Elements().Single(p => (string?)p.Attribute("class") == "stdClust")
            : ddo;
    }

    private static string Frame(XElement ddo) =>
        ddo.Element("partsList")!.Elements().Single(p => (string?)p.Element("partID") == "9").Element("fgColor")!.Value;

    [Fact]
    public async Task An_error_cluster_constant_is_an_icon_in_the_error_colour()
    {
        if (await ComposedClusterAsync("cluster{bool.status,int32.code,string.source}") is not { } ddo) return;
        var flags = long.Parse(ddo.Element("objFlags")!.Value);
        Assert.NotEqual(0, flags & 0x10000000);                     // View Cluster as Icon
        Assert.Equal("007F7F00", Frame(ddo));
        Assert.Equal("(16, 22)", Size(ddo.Element("bounds")!.Value));
    }

    // EVERY cluster constant is viewed as an icon since 2026-12-08 (the user: "Konstanten im Block
    // Diagram nur als Icon darstellen"), in its own frame colour - written as LabVIEW 2026 saved
    // three such constants of the user's ATM main VI: 0x10000020, 16 x 22, the pane at part 28,
    // savedSize the expanded box. Until then a cluster other than the error cluster kept the full
    // look and this test asserted it.
    [Fact]
    public async Task Any_other_cluster_is_an_icon_in_its_own_colour()
    {
        if (await ComposedClusterAsync("cluster{bool.flag,int32.n,string.name}") is not { } ddo) return;
        var flags = long.Parse(ddo.Element("objFlags")!.Value);
        Assert.Equal(0x10000020, flags & 0x10000020);
        Assert.Equal(0, flags & 0x01000000);                        // the error constant's bit only
        Assert.Equal("00FF00FF", Frame(ddo));
        Assert.Equal("(16, 22)", Size(ddo.Element("bounds")!.Value));
        var pane = ddo.Element("paneHierarchy")!;
        Assert.Equal("(3, 3, 13, 19)", pane.Element("bounds")!.Value);
        Assert.Equal(0, long.Parse(pane.Element("objFlags")!.Value) & 0x4);
        Assert.NotEqual("(16, 22)", Size(ddo.Element("savedSize")!.Value));   // the expanded box
    }

    // A numeric-only cluster constant is framed BROWN, as NI's examples save it (00993300 on
    // {double,double}, {uint16,int16}, {uint32,uint32}; user feedback 2026-12-07). A cluster that
    // holds a cluster is pink on LabVIEW's wire, so its frame stays pink; the inner one is brown.
    [Fact]
    public async Task A_numeric_only_cluster_constant_has_the_brown_frame()
    {
        if (await ComposedClusterAsync("cluster{double.fpass,int32.n}", "[100,8]") is not { } ddo) return;
        Assert.Equal("00993300", Frame(ddo));
    }

    [Fact]
    public async Task A_cluster_holding_a_numeric_cluster_is_pink_around_a_brown_one()
    {
        if (await ComposedClusterAsync("cluster{double.a,cluster{uint16.b,int8.c}.inner}", "[1,[2,3]]") is not { } outer) return;
        Assert.Equal("00FF00FF", Frame(outer));
        var inner = outer.Descendants("SL__arrayElement").Single(e => (string?)e.Attribute("class") == "stdClust");
        Assert.Equal("00993300", Frame(inner));
    }

    // A cluster constant BOUND to a typedef (ctl=) is an icon too, in LabVIEW's own 38 x 38 box: it
    // draws the .ctl's 32 x 32 icon there, which the plain cluster's 16 x 22 box clipped into a pink
    // frame (user forum, 2026-12-13). This test asserted "stays expanded" until 2026-12-17, when the
    // Sprinkler main VI stood with two full clusters (the user's review).
    [Fact]
    public async Task A_typedef_cluster_constant_is_an_icon_in_the_typedefs_box()
    {
        var ctl = RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "bind-typedef", "Types", "Config.ctl");
        if (await ComposedClusterAsync("cluster{double.Gain,string.Name}", "[1,]", ctl) is not { } ddo) return;
        Assert.Equal(0x10000020, long.Parse(ddo.Element("objFlags")!.Value) & 0x10000020);
        Assert.Equal("(0, 0, 38, 38)", ddo.Element("bounds")!.Value);
        Assert.Equal("(38, 38)", Size(ddo.Parent!.Parent!.Element("bounds")!.Value));   // the holder
        var pane = ddo.Element("paneHierarchy")!;
        Assert.Equal("(3, 3, 35, 35)", pane.Element("bounds")!.Value);
        Assert.NotEqual(0, long.Parse(pane.Element("objFlags")!.Value) & 0x4);           // kept, as NI's
        Assert.NotEqual("(0, 0)", Size(ddo.Element("savedSize")!.Value));                // the expanded box
    }

    private static string Size(string bounds)
    {
        var v = bounds.Trim('(', ')').Split(',').Select(s => int.Parse(s.Trim())).ToArray();
        return $"({v[2] - v[0]}, {v[3] - v[1]})";
    }
}
