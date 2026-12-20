using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A composed Case Structure's selector label shows the frame on display and sits where LabVIEW
/// puts it (issue #238). The composer copied the harvested template's label - its text ("b",
/// Default) and its left-aligned bounds - and LabVIEW does not lay the label out on load, so the
/// real frame name was drawn cut off at the left edge until the user changed the frame. LabVIEW's
/// rule, from the issue's ~3 500 structures and our own sweep of 141 in 120 vi.lib VIs
/// (2026-12-14): 15 px high, left edge ceil((W - w) / 2) - 6 but at least 8. The expected bounds
/// below are LabVIEW 2025's own save of the issue's repro after a frame change; the error case
/// is 54 px wide on both frames. SKIPS where the bundled interpreter or the composer is missing.
/// </summary>
public sealed class ComposerCaseSelectorLabelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "casesel-" + Guid.NewGuid().ToString("n")[..8]);

    public ComposerCaseSelectorLabelTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string CaseOn(string uid, string control, string type, string first, string second) => $"""
          <Control _name="{control}" outputs="value:{uid}1.value" type="{type}" uid="{uid}1" uid_parent="root"/>
          <Structure _name="Case Structure" selectin="{uid}1.value" uid="{uid}2" uid_parent="root">
            <CaseFrame selector="{first}" selectout="" uid="{uid}3" uid_parent="{uid}2">
              <Constant _name="a{uid}" outputs="value:{uid}4.value" type="int32" uid="{uid}4" uid_parent="{uid}3" value="1"/>
              <Tunnel _id="Out1" inputs="value:{uid}4.value" uid="{uid}5" uid_parent="{uid}3"/>
            </CaseFrame>
            <CaseFrame selector="{second}" selectout="" uid="{uid}6" uid_parent="{uid}2">
              <Constant _name="b{uid}" outputs="value:{uid}7.value" type="int32" uid="{uid}7" uid_parent="{uid}6" value="2"/>
              <Tunnel _id="Out1" inputs="value:{uid}7.value" uid="{uid}8" uid_parent="{uid}6"/>
            </CaseFrame>
            <Tunnel _id="Out1" outputs="value:{uid}9.value" uid="{uid}9" uid_parent="{uid}2"/>
          </Structure>
          <Indicator _name="out{uid}" inputs="value:{uid}9.value" type="int32" uid="{uid}0" uid_parent="root" value="0"/>
        """;

    private static readonly string Document =
        "<VI _name=\"caselabel.vi\" description=\"Case selector labels\">\n"
        + CaseOn("420", "mode", "uint16{Alpha,Beta}", "&quot;Alpha&quot;", "&quot;Beta&quot;")
        + CaseOn("430", "n", "int32", "0, Default", "1")
        + CaseOn("440", "flag", "bool", "True", "False")
        + CaseOn("450", "error in", "cluster{bool.status,int32.code,string.source}", "No Error", "Error ..")
        + "</VI>\n";

    [Fact]
    public async Task Every_case_label_shows_the_displayed_frame_centred_as_LabVIEW_lays_it_out()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var xml = Path.Combine(_dir, "caselabel.xml");
        var vi = Path.Combine(_dir, "caselabel.vi");
        await File.WriteAllTextAsync(xml, Document);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            ["--parts", setup.PartsDirectory, xml, vi], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var back = Path.Combine(_dir, "x", "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(back)!);
        var extract = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", back], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var heap = XElement.Load(Path.Combine(_dir, "x", "a_BDHb.xml"));
        var labels = heap.Descendants()
            .Where(e => (string?)e.Attribute("class") == "select" && e.Element("selString") is not null)
            .Select(e => (Width: Width(e.Element("bounds")!.Value),
                          Bounds: e.Element("selString")!.Element("bounds")!.Value,
                          Text: e.Element("selString")!.Element("textRec")!.Element("text")!.Value))
            .ToList();
        Assert.Equal(4, labels.Count);
        Assert.All(labels, l => Assert.Equal(200, l.Width));   // the structures the issue measured
        Assert.Contains(("\" \"Alpha\" \"", "(0, 70, 15, 118)"), labels.Select(l => (l.Text, l.Bounds)));
        Assert.Contains(("\" 0, Default \"", "(0, 64, 15, 124)"), labels.Select(l => (l.Text, l.Bounds)));
        Assert.Contains(("\" True \"", "(0, 76, 15, 112)"), labels.Select(l => (l.Text, l.Bounds)));
        Assert.Contains(("\" No Error \"", "(0, 67, 15, 121)"), labels.Select(l => (l.Text, l.Bounds)));
    }

    /// <summary>An Event Structure's label is placed by the same rule: the template's, cut from a
    /// 543 px structure, sat at 171 - outside the composed 200 px structure, and after our layout
    /// right of its border (the user's screenshot, 2026-12-14). Its height stays the template's.</summary>
    [Fact]
    public async Task An_event_structure_label_is_centred_too()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var xml = Path.Combine(_dir, "ev.xml");
        var vi = Path.Combine(_dir, "ev.vi");
        File.WriteAllText(xml, AixmlShorthand.Expand(File.ReadAllText(RepoTree.Path("scripts", "aixml-skeletons", "event-timeout.xml"))).Xml);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            ["--parts", setup.PartsDirectory, xml, vi], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var back = Path.Combine(_dir, "xe", "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(back)!);
        var extract = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", back], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var ev = XElement.Load(Path.Combine(_dir, "xe", "a_BDHb.xml")).Descendants()
            .Single(e => (string?)e.Attribute("class") == "eventStruct");
        var w = Width(ev.Element("bounds")!.Value);
        var label = ev.Element("selString")!;
        var b = label.Element("bounds")!.Value.Trim('(', ')', ' ').Split(',').Select(s => int.Parse(s.Trim())).ToArray();
        Assert.Equal("\" [0] \"OK\": Value Change \"", label.Element("textRec")!.Element("text")!.Value);
        Assert.Equal(Math.Max(8, (w - (b[3] - b[1]) + 1) / 2 - 6), b[1]);
        Assert.True(b[3] <= w, $"the label ends at {b[3]}, inside the {w} px structure");
    }

    private static int Width(string bounds)
    {
        var b = bounds.Trim('(', ')', ' ').Split(',').Select(s => int.Parse(s.Trim())).ToArray();
        return b[3] - b[1];
    }
}
