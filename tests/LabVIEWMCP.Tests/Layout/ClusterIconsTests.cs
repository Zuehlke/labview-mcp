using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The layout's file route views every expanded cluster constant as an icon, as the composer writes
/// one since 2026-12-08 (lvbd_cluster_icons.py; the user's review that day: the ATM AF main VI,
/// generated before, kept its full `Display` cluster after the layout). Fixture: the ATM main VI's
/// heap (Fixtures/layout/file-route/atm-main), two expanded cluster constants in it. SKIPS where
/// the bundled interpreter is missing.
/// </summary>
public sealed class ClusterIconsTests
{
    private const int Icon = 0x10000000;

    private static IEnumerable<XElement> ClusterConstants(string heap) =>
        XDocument.Load(heap).Descendants().Where(e => (string?)e.Attribute("class") == "bDConstDCO")
            .Select(d => d.Element("ddo")).OfType<XElement>().Where(d => (string?)d.Attribute("class") == "stdClust");

    private static async Task<(string Heap, PyLabview.Run Run)?> Run(params string[] extra)
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return null;
        var dir = Path.Combine(Path.GetTempPath(), "LabVIEWMCP-tests", "clustericons", Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        var heap = Path.Combine(dir, "x_BDHb.xml");
        File.Copy(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "file-route", "atm-main", "x_BDHb.xml"), heap);
        var script = RepoTree.Path("scripts", "lvbd_cluster_icons.py");
        var run = await PyLabview.RunAsync(bundle, script, [heap, .. extra], 120, CancellationToken.None);
        return (heap, run);
    }

    [Fact]
    public async Task Every_cluster_constant_becomes_an_icon_and_nothing_else_changes()
    {
        if (await Run() is not { } r) return;
        Assert.True(r.Run.ExitCode == 0, r.Run.StdErr + r.Run.StdOut);
        Assert.Contains("clusters as icons 2", r.Run.StdOut);
        var before = File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "file-route", "atm-main", "x_BDHb.xml"));
        var after = File.ReadAllLines(r.Heap);
        Assert.Equal(before.Length, after.Length);
        // only flags, boxes and the saved size: every changed line holds one of those
        var changed = before.Zip(after).Where(p => p.First != p.Second).ToList();
        Assert.NotEmpty(changed);
        Assert.All(changed, p => Assert.Matches(@"^\s*<(objFlags|bounds|savedSize|fgColor)>[^<]*</\1>\s*$", p.Second));
        foreach (var ddo in ClusterConstants(r.Heap))
        {
            Assert.NotEqual(0, int.Parse((string)ddo.Element("objFlags")!) & Icon);
            var b = ((string)ddo.Element("bounds")!).Trim('(', ')').Split(',').Select(int.Parse).ToArray();
            Assert.Equal((16, 22), (b[2] - b[0], b[3] - b[1]));
        }
    }

    [Fact]
    public async Task A_second_run_finds_nothing_left()
    {
        if (await Run() is not { } r) return;
        var bundle = PyLabview.Locate()!;
        var again = await PyLabview.RunAsync(bundle, RepoTree.Path("scripts", "lvbd_cluster_icons.py"), [r.Heap], 120, CancellationToken.None);
        Assert.Contains("clusters as icons 0", again.StdOut);
    }

    /// <summary>The queue element constant of the Car Wash main VI: a 38 px icon whose label stayed 97 px
    /// down, in a box of 107 x 112 - the layout planned its wire from the middle of nothing (2026-12-22).
    /// The label stands left of the icon now, and the icon where it was on the diagram.</summary>
    [Fact]
    public async Task A_labelled_typedef_constant_is_as_big_as_its_icon_and_its_label()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var dir = Path.Combine(Path.GetTempPath(), "LabVIEWMCP-tests", "clustericons", Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        var heap = Path.Combine(dir, "x_BDHb.xml");
        File.Copy(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "cluster-icons", "labelled-typedef-constant.xml"), heap);
        var script = RepoTree.Path("scripts", "lvbd_cluster_icons.py");
        static int[] Bounds(XElement e) => ((string)e.Element("bounds")!).Trim('(', ')').Split(',').Select(int.Parse).ToArray();
        static (XElement Holder, XElement Body, XElement Label) Read(string file)
        {
            var holder = XDocument.Load(file).Descendants("ddo").First(d => (string?)d.Attribute("class") == "typeDef");
            var parts = holder.Element("partsList")!.Elements().ToList();
            return (holder, parts.Single(p => (string?)p.Attribute("class") == "stdClust"), parts.Single(p => (string?)p.Attribute("class") == "label"));
        }
        var was = Read(heap);
        var run = await PyLabview.RunAsync(bundle, script, [heap], 120, CancellationToken.None);
        Assert.Contains("clusters as icons 1", run.StdOut);
        var now = Read(heap);
        var (h0, b0, h, b, l) = (Bounds(was.Holder), Bounds(was.Body), Bounds(now.Holder), Bounds(now.Body), Bounds(now.Label));
        Assert.Equal((38, 38), (b[2] - b[0], b[3] - b[1]));
        Assert.Equal((h0[0] + b0[0], h0[1] + b0[1]), (h[0] + b[0], h[1] + b[1]));
        Assert.True(l[3] <= b[1] && l[0] >= 0 && l[2] <= 38, "the label stands left of the icon");
        Assert.Equal((38, b[3]), (h[2] - h[0], h[3] - h[1]));
        var again = await PyLabview.RunAsync(bundle, script, [heap], 120, CancellationToken.None);
        Assert.Contains("clusters as icons 0", again.StdOut);
    }

    [Fact]
    public async Task Check_writes_nothing()
    {
        if (await Run("--check") is not { } r) return;
        Assert.Contains("clusters as icons 2", r.Run.StdOut);
        Assert.Equal(File.ReadAllText(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "file-route", "atm-main", "x_BDHb.xml")),
                     File.ReadAllText(r.Heap));
    }
}
