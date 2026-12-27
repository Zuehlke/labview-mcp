using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A typedef a LIBRARY owns, and one holding typedefs only as the data of its refnums, composed plain: a DQMH
/// module read and composed again lost all its typedefs, whose .ctl are members of the module's library and whose
/// event clusters hold user events of typedefs (2026-12-24).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerLibraryTypedefTests
{
    private static string Fixture(params string[] parts) =>
        Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", .. parts]);

    [Fact]
    public Task A_librarys_typedef_is_composed_bound() =>
        BindsAsync(Fixture("ctl-kind", "library", "typedef", "Mode.ctl"), "Kinds.lvlib",
            _ => Task.FromResult(("uint16{Off,Slow,Fast}", "0")));

    [Fact]
    public async Task A_typedef_whose_refnums_carry_typedefs_is_composed_bound()
    {
        using var tree = new TempTree("lvmcp-composer-");
        foreach (var f in Directory.GetFiles(Fixture("reader", "typedef-drift")))
        {
            var copy = tree.PathOf(Path.GetFileName(f));
            File.Copy(f, copy);
            File.SetLastWriteTimeUtc(copy, new DateTime(2026, 11, 18, f.EndsWith(".vi", StringComparison.Ordinal) ? 12 : 10, 0, 0, DateTimeKind.Utc));
        }
        await BindsAsync(tree.PathOf("Request Events--cluster.ctl"), "Account Manager.lvlib", async setup =>
        {
            var read = await AixmlComposer.ReadAsync(setup, tree.PathOf("Obtain Request Events.vi"), tree.PathOf("caller.xml"), 120, default);
            Assert.True(read.Written, read.Message);
            var events = XDocument.Load(tree.PathOf("caller.xml")).Descendants("Indicator")
                .Single(e => ((string?)e.Attribute("ctl"))?.EndsWith("Request Events--cluster.ctl", StringComparison.Ordinal) == true);
            return ((string)events.Attribute("type")!, (string)events.Attribute("value")!);
        });
    }

    private static async Task BindsAsync(string ctl, string library, Func<AixmlComposer.Setup, Task<(string, string)>> typeAndValue)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var tools = new AixmlTools();
        var (type, value) = await typeAndValue(setup);

        XElement Terminal(string kind, string name, int uid, XAttribute wire) => new(kind,
            new XAttribute("_name", name), new XAttribute("type", type), new XAttribute("ctl", ctl.Replace("\\", "\\5C")),
            new XAttribute("value", value), new XAttribute("uid", uid),
            new XAttribute("uid_parent", "root"), wire);
        var xml = tree.PathOf("probe.xml");
        new XElement("VI", new XAttribute("_name", "Probe.vi"), new XAttribute("description", "Bound library typedefs."),
            Terminal("Constant", "Fixed", 4200, new XAttribute("outputs", "value:4200.v")),
            Terminal("Indicator", "Out", 4201, new XAttribute("inputs", "value:4200.v"))).Save(xml);
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("probe.vi"), "-m", tree.PathOf("probe-main.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        // one link from the panel and one from the diagram, each under the typedef's qualified name (the typedefs its
        // refnums carry have links of their own, flagged as nested: ComposerRefnumPayloadTypedefTests)
        var links = XElement.Load(tree.PathOf("probe-main.xml")).Descendants("TDCC")
            .Where(l => (string?)l.Attribute("TypedLinkFlags") == "0").ToList();
        Assert.Equal(2, links.Count);
        Assert.All(links, l => Assert.Equal([library, Path.GetFileName(ctl)],
            l.Element("LinkSaveQualName")!.Elements("String").Select(s => s.Value)));

        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        Assert.Equal(2, XDocument.Load(tree.PathOf("back.xml")).Descendants().Count(e => e.Attribute("ctl") is not null));
    }
}
