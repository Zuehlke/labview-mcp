using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A DQMH event cluster's user events carry typedefs. The bound cluster was typed with them and its refnum objects
/// were not, which LabVIEW logged as `Insane Cluster {value}, owner=Type Definition` at every load (2026-12-25).
/// LabVIEW saves such a payload as a typedef holder inside the refnum, linked as a nested one: 534 of 534 in the DQMH
/// VIs, and in the fixture, which LabVIEW saved. SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerRefnumPayloadTypedefTests
{
    [Fact]
    public async Task A_typedef_a_user_event_carries_is_a_holder_with_the_link_LabVIEW_writes()
    {
        if (AixmlComposer.Locate(out _) is not { } setup || PyLabview.Locate() is not { } bundle) return;
        using var tree = new TempTree("lvmcp-composer-");
        foreach (var f in Directory.GetFiles(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader", "typedef-drift")))
        {
            var copy = tree.PathOf(Path.GetFileName(f));
            File.Copy(f, copy);
            File.SetLastWriteTimeUtc(copy, new DateTime(2026, 11, 18, f.EndsWith(".vi", StringComparison.Ordinal) ? 12 : 10, 0, 0, DateTimeKind.Utc));
        }
        var original = tree.PathOf("Obtain Request Events.vi");
        var read = await AixmlComposer.ReadAsync(setup, original, tree.PathOf("caller.xml"), 120, default);
        Assert.True(read.Written, read.Message);
        var events = XDocument.Load(tree.PathOf("caller.xml")).Descendants("Indicator")
            .Single(e => ((string?)e.Attribute("ctl"))?.EndsWith("Request Events--cluster.ctl", StringComparison.Ordinal) == true);

        XElement Terminal(string kind, string name, int uid, XAttribute wire) => new(kind,
            new XAttribute("_name", name), events.Attribute("type")!, events.Attribute("ctl")!, events.Attribute("value")!,
            new XAttribute("uid", uid), new XAttribute("uid_parent", "root"), wire);
        new XElement("VI", new XAttribute("_name", "Probe.vi"), new XAttribute("description", "Typedefs in refnums."),
            Terminal("Constant", "Fixed", 4200, new XAttribute("outputs", "value:4200.v")),
            Terminal("Indicator", "Out", 4201, new XAttribute("inputs", "value:4200.v"))).Save(tree.PathOf("probe.xml"));
        var composed = await new AixmlTools().ConvertAixmlToViAsync(tree.PathOf("probe.xml"), tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        // what LabVIEW links from the panel: the event cluster itself (0) and every payload typedef in it (2048)
        var expected = Links(await ExtractAsync(bundle, tree, original, "labview"), "LIfp");
        Assert.Equal("Request Events--cluster.ctl 0", Assert.Single(expected, l => l.EndsWith(" 0", StringComparison.Ordinal)));
        Assert.True(expected.Count > 1, string.Join(", ", expected));
        var ours = await ExtractAsync(bundle, tree, tree.PathOf("probe.vi"), "ours");
        Assert.Equal(expected, Links(ours, "LIfp"));
        Assert.Equal(expected, Links(ours, "LIbd"));
    }

    private static List<string> Links(XElement main, string block) => main.Descendants(block).Single().Descendants("TDCC")
        .Select(l => l.Element("LinkSaveQualName")!.Elements("String").Last().Value + " " + (string?)l.Attribute("TypedLinkFlags"))
        .Order(StringComparer.Ordinal).ToList();

    private static async Task<XElement> ExtractAsync(PyLabview.Bundle bundle, TempTree tree, string vi, string name)
    {
        var xml = tree.PathOf(name + ".xml");
        var run = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", xml], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return XElement.Load(xml);
    }
}
