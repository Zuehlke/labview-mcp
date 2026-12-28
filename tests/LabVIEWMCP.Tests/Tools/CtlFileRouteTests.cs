// CtlFileRouteTests.cs - lvai_replace_controls' FILE route for .ctl replacements (issue #259,
// 2026-12-18): each control of an EXISTING VI built anew from its .ctl's front-panel object with no
// LabVIEW, as a palette drop builds it. The fixture is the issue's probe composed with classic
// controls (Fixtures/restyle-ctl/Classic Probe.vi): error in/out, numerics, Booleans, strings,
// paths and enums, each a control and an indicator. Checked from the files: block diagram and save
// version unchanged, every control replaced on the file route, drawn only in its .ctl's colours
// (LabVIEW's Replace left classic D2D2D2/FAFAFA there and renamed "Boolean" and "Path" - measured
// with route "labview" on LabVIEW 2026), and Silver's embedded images carried into the VI.
// SKIPS without the bundled interpreter or an installed LabVIEW 2026 palette.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class CtlFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ctlfile-" + Guid.NewGuid().ToString("n")[..8]);

    private static readonly string[] Labels =
        ["error in", "error out", "Numeric", "Numeric Out", "Boolean", "LED", "String", "String Out", "Path", "Path Out", "Enum", "Enum Out"];

    public CtlFileRouteTests()
    {
        Directory.CreateDirectory(_dir);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static bool Ready(string palette) =>
        PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null
        && Directory.Exists(Path.Combine(InstalledLabView.Ni, "LabVIEW 2026", "vi.lib", palette));

    private string Probe()
    {
        var vi = Path.Combine(_dir, "Classic Probe.vi");
        File.Copy(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "restyle-ctl", "Classic Probe.vi"), vi);
        return vi;
    }

    private async Task<(string Main, string Bd)> Extract(string vi)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var main = JsonNode.Parse(await new PyLabviewTools().ExtractAsync(vi, dir, annotate: false, 120, default))!["mainXml"]!.GetValue<string>();
        return (await File.ReadAllTextAsync(main), await File.ReadAllTextAsync(PaletteLookReplace.Heap(main, "BDHb")));
    }

    /// <summary>A label somebody drew wider came back at its text's width: 136 px became 36 (issue #330).</summary>
    [Fact]
    public async Task A_label_drawn_wider_than_its_text_keeps_its_width_however_often_it_is_replaced()
    {
        if (!Ready("NXG_controls")) return;
        var vi = Probe();
        var dir = Path.Combine(_dir, "wide");
        var main = JsonNode.Parse(await new PyLabviewTools().ExtractAsync(vi, dir, annotate: false, 120, default))!["mainXml"]!.GetValue<string>();
        var heap = PaletteLookReplace.Heap(main, "FPHb");
        var panel = XDocument.Load(heap);
        var bounds = Part(panel.Root!, "Numeric", "16").Element("bounds")!;
        var was = bounds.Value.Trim('(', ')', ' ').Split(',').Select(int.Parse).ToArray();
        bounds.Value = $"({was[0]}, {was[1]}, {was[2]}, {was[1] + 180})";
        panel.Save(heap);
        await new PyLabviewTools().RebuildAsync(main, vi, 120, default);
        for (var round = 0; round < 2; round++)
        {
            var answer = JsonNode.Parse(await new ControlLookTools().ReplaceControlsAsync(vi, controlStyle: "fuse", route: "file"))!;
            Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
            var now = Part(await Panel(vi), "Numeric", "16").Element("bounds")!.Value.Trim('(', ')', ' ').Split(',').Select(int.Parse).ToArray();
            Assert.Equal(180, now[3] - now[1]);
        }
    }

    [Theory]
    [InlineData("fuse", "NXG_controls", false)]
    [InlineData("silver", "silver_ctls", true)]     // Silver draws from embedded PNGs: they must come along
    public async Task A_palette_is_built_into_an_existing_VI_from_each_ctl(string style, string palette, bool images)
    {
        if (!Ready(palette)) return;
        var vi = Probe();
        var version = SaveVersions.Of(vi);
        var (_, bdBefore) = await Extract(vi);

        var answer = JsonNode.Parse(await new ControlLookTools().ReplaceControlsAsync(vi, controlStyle: style, route: "file"))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        var entries = answer["replacements"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal(Labels.Order(StringComparer.Ordinal), entries.Select(e => e["control"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        foreach (var e in entries)
        {
            Assert.True(e["replaced"]!.GetValue<bool>(), e.ToJsonString());
            Assert.Equal("file", e["route"]!.GetValue<string>());
            Assert.Empty(e["foreignColours"]!.AsArray());
        }
        Assert.NotNull(answer["backupPath"]);
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
        var (main, bd) = await Extract(vi);
        Assert.Equal(bdBefore, bd);
        Assert.Equal(images, main.Contains("<MNGI>", StringComparison.Ordinal) || main.Contains("<DSIM>", StringComparison.Ordinal));

        // the palette has ONE enum, a control: the indicator is that one as LabVIEW turns it - arrows
        // hidden, the field in the indicator colour and over the arrows' place (2026-12-25)
        var panel = await Panel(vi);
        foreach (var arrow in new[] { "2", "3" })
        {
            Assert.False(Hidden(Part(panel, "Enum", arrow)));
            Assert.True(Hidden(Part(panel, "Enum Out", arrow)));
        }
        var (field, control, indicator) = images ? ("12", "00FAFAFA", "00D2D2D2") : ("9", "00FFFFFF", "00E8EBED");
        Assert.Equal(control, Part(panel, "Enum", field).Element("bgColor")!.Value.Trim());
        Assert.Equal(indicator, Part(panel, "Enum Out", field).Element("bgColor")!.Value.Trim());
        Assert.True(Left(Part(panel, "Enum Out", field)) < Left(Part(panel, "Enum", field)));
        if (images)     // Silver has no path indicator: its control's browse button is hidden
        {
            Assert.False(Hidden(Part(panel, "Path", "8019")));
            Assert.True(Hidden(Part(panel, "Path Out", "8019")));
        }
    }

    private async Task<XElement> Panel(string vi)
    {
        var dir = Path.Combine(_dir, "p-" + Guid.NewGuid().ToString("n")[..6]);
        var main = JsonNode.Parse(await new PyLabviewTools().ExtractAsync(vi, dir, annotate: false, 120, default))!["mainXml"]!.GetValue<string>();
        return XElement.Parse(await File.ReadAllTextAsync(PaletteLookReplace.Heap(main, "FPHb")));
    }

    private static XElement Part(XElement panel, string label, string partId) =>
        panel.Descendants("ddo").Select(d => d.Element("partsList")).OfType<XElement>()
            .Single(l => l.Elements().Any(p => p.Element("partID")?.Value.Trim() == "16"
                                               && p.Element("textRec")?.Element("text")?.Value.Trim() == $"\"{label}\""))
            .Elements().First(p => p.Element("partID")?.Value.Trim() == partId);

    private static bool Hidden(XElement part) => (int.Parse(part.Element("objFlags")!.Value) & 8) != 0;

    private static int Left(XElement part) => int.Parse(part.Element("bounds")!.Value.Trim(' ', '(', ')', '\n').Split(',')[1]);

    [Theory]
    [InlineData("00E8EBED", "00A8ABAE", "00FFFFFF")]
    [InlineData("00D2D2D2", "00FAFAFA", "00CCCCCC")]
    [InlineData(null, "00FFFFFF", "00123456")]       // another palette: nothing is assumed
    public void Only_a_known_palettes_indicator_colour_is_not_foreign(string? expected, params string[] ctl) =>
        Assert.Equal(expected, CtlFileReplace.IndicatorColour(ctl));

    [Fact]
    public async Task Composers_cutting_the_same_ctl_at_once_never_read_half_a_part()
    {
        if (PyLabview.Locate() is not { } py || StatusTools.ScriptsDirectory() is not { } scripts) return;
        var script = Path.Combine(_dir, "publish.py");
        await File.WriteAllTextAsync(script, """
            import os, sys, threading
            sys.path.insert(0, sys.argv[1]); sys.path.insert(0, os.path.dirname(sys.argv[1]))
            import aixml2vi
            d = os.path.dirname(os.path.abspath(__file__)); bad = []; start = threading.Barrier(6)
            def cut(n):
                new = os.path.join(d, "new%d" % n)
                with open(new, "wb") as f: f.write(b"1" * 400000)
                for i in range(60):     # a part nobody has cut yet, by all at once
                    target = os.path.join(d, "part%d.xml" % i); start.wait(30)
                    aixml2vi._publish(new, target)
                    with open(target, "rb") as f: got = f.read()
                    if got != b"1" * 400000: bad.append(len(got))
            def run(n):
                try: cut(n)
                except Exception as e: bad.append(repr(e))
            t = [threading.Thread(target=run, args=(n,)) for n in range(6)]
            [x.start() for x in t]; [x.join() for x in t]
            with open(os.path.join(d, "part0.xml"), "wb"): pass      # left empty by an older version
            aixml2vi._publish(os.path.join(d, "new0"), os.path.join(d, "part0.xml"))
            if os.path.getsize(os.path.join(d, "part0.xml")) != 400000: bad.append("not repaired")
            print("bad", bad, [f for f in os.listdir(d) if f.endswith(".tmp")])
            """);
        var run = await PyLabview.RunAsync(py, script, [Path.Combine(scripts, "aixml-pylabview")], 100, default);
        Assert.Contains("bad [] []", run.StdOut + run.StdErr);
    }

    [Fact]
    public void The_file_routes_results_and_what_went_to_LabVIEW_make_one_answer()
    {
        var file = new JsonObject { ["control"] = "a", ["replaced"] = true, ["route"] = "file", ["typeKept"] = true, ["foreignColours"] = new JsonArray() };
        var skippedOne = new ControlLook.Replacement("b", "B.ctl", "controlStyle", false);
        var outcome = new CtlFileReplace.Outcome([file], [(skippedOne, "typedefInstance", "a typedef")], "backup.vi");
        var step = new JsonObject
        {
            ["ok"] = true,
            ["replacements"] = new JsonArray(new JsonObject
            {
                ["control"] = "b", ["replaced"] = true, ["typeKept"] = true, ["foreignColours"] = new JsonArray("00D2D2D2"),
            }),
        };

        ControlLookTools.MergeFileRoute(step, outcome, fileOnly: false);

        Assert.Equal("mixed", step["route"]!.GetValue<string>());
        Assert.Equal(["file", "labview"], step["replacements"]!.AsArray().Select(r => r!["route"]!.GetValue<string>()));
        Assert.Equal("typedefInstance", step["fileRouteSkipped"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal("backup.vi", step["backupPath"]!.GetValue<string>());
        Assert.True(step["ok"]!.GetValue<bool>());
        Assert.Contains("colours not from their .ctl", step["note"]!.GetValue<string>());

        // with route "file" the refusal is the answer, and nothing went to LabVIEW
        var fileOnly = new JsonObject { ["ok"] = true, ["replacements"] = new JsonArray() };
        ControlLookTools.MergeFileRoute(fileOnly, outcome, fileOnly: true);
        Assert.False(fileOnly["ok"]!.GetValue<bool>());
        Assert.Equal("typedefInstance", fileOnly["replacements"]![1]!["refused"]!.GetValue<string>());
        Assert.Null(fileOnly["fileRouteSkipped"]);
    }
}
