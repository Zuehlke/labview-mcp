// BindTypedefFileRouteTests.cs - the FILE routes of lvai_bind_typedef_constants and lvai_bind_pane_typedef (2026-12-06): constants
// wired into a subVI call turned into typedef instances with no LabVIEW and no project. The
// reference is LabVIEW's own bind of the same caller (Fixtures/bind-typedef: `Caller plain LV.vi`
// saved by LabVIEW 2026, `Caller bound LV.vi` the same after the LabVIEW route). LabVIEW renumbers
// uids and heap types on its save, which the script does not reproduce, so the comparison is of
// what decides the load: the link records and the BDEx block - a stale BDEx count was the
// "VI has an error of type 200" of the first attempt. SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class BindTypedefFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bindfile-" + Guid.NewGuid().ToString("n")[..8]);

    public BindTypedefFileRouteTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Types"));
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "bind-typedef", name);

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    /// <summary>The caller beside its callee and typedefs, as the links expect them.</summary>
    private string Stage(string caller)
    {
        foreach (var f in new[] { "Sub.vi", @"Types\Config.ctl", @"Types\Gain.ctl" })
            File.Copy(Fixture(f), Path.Combine(_dir, f), overwrite: true);
        var vi = Path.Combine(_dir, caller);
        File.Copy(Fixture(caller), vi, overwrite: true);
        return vi;
    }

    /// <summary>The TDCC/VICC records (block, tag, name, path, holders) and the BDEx and FPEx
    /// bytes of a VI.</summary>
    private async Task<(List<string> Links, byte[] BdEx, byte[] FpEx)> LinksOf(string vi)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(vi, dir, annotate: false, 120, default))!;
        var main = XDocument.Load(answer["mainXml"]!.GetValue<string>());
        var links = main.Descendants().Where(e => e.Name.LocalName is "TDCC" or "VICC")
            .Select(e => e.Parent!.Name.LocalName + " " + e.Name.LocalName + " " +
                         string.Join(":", e.Element("LinkSaveQualName")!.Elements().Select(s => s.Value)) + " " +
                         string.Join("/", e.Element("LinkSavePathRef")!.Elements().Select(s => s.Value)) + " " +
                         e.Element("LinkOffsetList")?.Elements().Count())
            .ToList();
        var folder = Path.GetDirectoryName(answer["mainXml"]!.GetValue<string>())!;
        byte[] Ex(string block) => File.ReadAllBytes(Path.Combine(folder,
            main.Descendants(block).Single().Element("Section")!.Attribute("File")!.Value));
        return (links, Ex("BDEx"), Ex("FPEx"));
    }

    private static string Bindings(params (string Terminal, string Ctl)[] pairs) =>
        new JsonArray([.. pairs.Select(p => (JsonNode)new JsonObject { ["terminal"] = p.Terminal, ["ctlPath"] = p.Ctl })])
            .ToJsonString();

    /// <summary>
    /// The pane bind: `Config in`, `Gain` and the indicator `Config out` of PaneSub, as
    /// lvai_bind_pane_typedef's LabVIEW route bound them on 2026-12-06 (`PaneSub bound LV.vi`):
    /// the same TDCC records in LIfp, no VICC, FPEx 0 -> 2, the saved pane carrying each .ctl,
    /// and the dot LabVIEW drew where `Gain` (now a typedef) feeds the plain `Gain out`.
    /// </summary>
    [Fact]
    public async Task The_pane_file_route_binds_controls_and_an_indicator_as_LabVIEWs_bind_does()
    {
        if (!Ready()) return;
        var vi = Stage("PaneSub plain LV.vi");
        var version = SaveVersions.Of(vi);
        var types = Path.Combine(_dir, "Types");
        var answer = JsonNode.Parse(await new TypedefTools(null!).BindPaneTypedefAsync(vi, Bindings(
            ("Config in", Path.Combine(types, "Config.ctl")), ("Gain", Path.Combine(types, "Gain.ctl")),
            ("Config out", Path.Combine(types, "Config.ctl")))))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal(3, answer["savedPaneTypedefs"]!.AsArray().Count);
        var gain = answer["bound"]!.AsArray().Single(b => (string?)b!["terminal"] == "Gain")!;
        Assert.True(gain["dots"]![0]!["dot"]!.GetValue<bool>());
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));

        var mine = await LinksOf(vi);
        var labview = await LinksOf(Fixture("PaneSub bound LV.vi"));
        Assert.Equal(labview.Links.Order(), mine.Links.Order());
        Assert.Equal(labview.FpEx, mine.FpEx);
        Assert.Equal(labview.BdEx, mine.BdEx);
    }

    [Fact]
    public async Task A_pane_control_already_bound_is_refused_on_the_file_route_and_nothing_is_written()
    {
        if (!Ready()) return;
        var vi = Stage("PaneSub bound LV.vi");
        var before = await File.ReadAllBytesAsync(vi);
        var answer = JsonNode.Parse(await new TypedefTools(null!).BindPaneTypedefAsync(vi,
            Bindings(("Gain", Path.Combine(_dir, "Types", "Gain.ctl"))), route: "file"))!;
        Assert.Equal("fileRouteRefused", answer["errorKind"]!.GetValue<string>());
        Assert.Contains("alreadyBound", answer.ToJsonString());
        Assert.Equal(before, await File.ReadAllBytesAsync(vi));
    }

    /// <summary>
    /// A CLASS MEMBER is bound in the file too (2026-12-06). The reference is LabVIEW's own bind
    /// of the same wizard accessor (`class/Write Gain bound LV.vi`): its Gain wire runs through the
    /// error case's tunnel into a Bundle By Name element, which LabVIEW dotted. LabVIEW also
    /// rewrote the member's cached NI.ClassItem.State in the .lvclass; the file route leaves the
    /// class alone, and the member loaded executable that way (measured live).
    /// </summary>
    [Fact]
    public async Task A_class_member_is_bound_in_the_file_as_LabVIEW_binds_it_and_the_class_is_untouched()
    {
        if (!Ready()) return;
        string Cls(params string[] p) => Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "bind-typedef", "class", .. p]);
        Directory.CreateDirectory(Path.Combine(_dir, "Pump"));
        foreach (var f in new[] { "Gain.ctl", @"Pump\Pump.lvclass", @"Pump\Write Gain.vi" })
            File.Copy(Cls(f), Path.Combine(_dir, f), overwrite: true);
        var vi = Path.Combine(_dir, "Pump", "Write Gain.vi");
        var cls = Path.Combine(_dir, "Pump", "Pump.lvclass");
        var classBefore = await File.ReadAllBytesAsync(cls);
        var version = SaveVersions.Of(vi);

        var answer = JsonNode.Parse(await new TypedefTools(null!).BindPaneTypedefAsync(vi,
            Bindings(("Gain", Path.Combine(_dir, "Gain.ctl"))), lvclassPath: cls))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        var dots = answer["bound"]![0]!["dots"]!.AsArray();
        Assert.Contains(dots, d => d!["sink"]!.GetValue<string>() == "bundleElement" && d["dot"]!.GetValue<bool>());
        Assert.Contains(dots, d => d!["sink"]!.GetValue<string>() == "caseTunnel");
        Assert.Equal(classBefore, await File.ReadAllBytesAsync(cls));
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));

        var mine = await LinksOf(vi);
        var labview = await LinksOf(Cls("Write Gain bound LV.vi"));
        Assert.Equal(labview.Links.Order(), mine.Links.Order());
        Assert.Equal(labview.FpEx, mine.FpEx);
        Assert.Equal(labview.BdEx, mine.BdEx);
    }

    [Fact]
    public async Task The_file_route_binds_both_constants_with_the_links_LabVIEWs_bind_writes()
    {
        if (!Ready()) return;
        var vi = Stage("Caller plain LV.vi");
        var version = SaveVersions.Of(vi);
        var answer = JsonNode.Parse(await new TypedefTools(null!).BindTypedefConstantsAsync(
            vi, "Sub.vi", "Config in,Gain"))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal(0, answer["coercedAfter"]!.GetValue<int>());
        Assert.Equal(2, answer["bound"]!.AsArray().Count);
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));

        var mine = await LinksOf(vi);
        var labview = await LinksOf(Fixture("Caller bound LV.vi"));
        Assert.Equal(labview.Links.Order(), mine.Links.Order());
        Assert.Equal(labview.BdEx, mine.BdEx);
    }

    /// <summary>A constant LabVIEW already bound: the file route refuses by name and writes nothing
    /// (without route: "file" LabVIEW's route takes it and replaces it again).</summary>
    /// <summary>
    /// The file route refuses, LabVIEW's route would take it, and no projectPath came: the answer
    /// names the file route's reason (`projectPathNeeded`), not a bare "needs projectPath", which
    /// read as if the file route needed the project (acceptance F3, 2026-12-07). Nothing written.
    /// </summary>
    [Fact]
    public async Task A_file_route_refusal_without_projectPath_names_the_refusal_and_writes_nothing()
    {
        if (!Ready()) return;
        var vi = Stage("PaneSub bound LV.vi");
        var before = await File.ReadAllBytesAsync(vi);
        var answer = JsonNode.Parse(await new TypedefTools(null!).BindPaneTypedefAsync(vi,
            Bindings(("Gain", Path.Combine(_dir, "Types", "Gain.ctl")))))!;
        Assert.Equal("projectPathNeeded", answer["errorKind"]!.GetValue<string>());
        Assert.Contains("alreadyBound", answer["error"]!.GetValue<string>());
        Assert.Equal("alreadyBound", (string?)answer["detail"]!["fileRouteSkipped"]!["reason"]);
        Assert.Equal(before, await File.ReadAllBytesAsync(vi));
    }

    [Fact]
    public async Task A_constant_already_bound_is_refused_on_the_file_route_and_nothing_is_written()
    {
        if (!Ready()) return;
        var vi = Stage("Caller bound LV.vi");
        var before = await File.ReadAllBytesAsync(vi);
        var answer = JsonNode.Parse(await new TypedefTools(null!).BindTypedefConstantsAsync(
            vi, "Sub.vi", "Gain", route: "file"))!;
        Assert.Equal("fileRouteRefused", answer["errorKind"]!.GetValue<string>());
        Assert.Contains("alreadyBound", answer.ToJsonString());
        Assert.Equal(before, await File.ReadAllBytesAsync(vi));
    }

    /// <summary>The count a BDEx/FPEx block opens with.</summary>
    private static int Count(byte[] ex) => ex[0] << 24 | ex[1] << 16 | ex[2] << 8 | ex[3];

    /// <summary>
    /// A COMPOSED caller writes BDEx empty (count 0) beside its three IUVI records, which LabVIEW
    /// loads. The route grew that 0 to 1 beside four records, and LabVIEW refused the file:
    /// Error 74, load error 6 "Could not load block diagram", while the answer said ok
    /// (acceptance of 2026-12-07, F1). LabVIEW's own bind of the same caller
    /// (`composed/F/Format Reading bound LV.vi`) writes 4 - one zero entry per LIbd record.
    /// </summary>
    [Fact]
    public async Task A_composed_callers_empty_BDEx_is_written_with_one_entry_per_link_as_LabVIEW_writes_it()
    {
        if (!Ready()) return;
        string Comp(params string[] p) => Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "bind-typedef", "composed", .. p]);
        Directory.CreateDirectory(Path.Combine(_dir, "F"));
        File.Copy(Comp("Types", "Mode.ctl"), Path.Combine(_dir, "Types", "Mode.ctl"), overwrite: true);
        foreach (var f in new[] { "Average.vi", "Scale Value.vi", "Mode Name.vi" })
            File.Copy(Comp("F", f), Path.Combine(_dir, "F", f), overwrite: true);
        var vi = Path.Combine(_dir, "F", "Format Reading.vi");
        File.Copy(Comp("F", "Format Reading plain.vi"), vi, overwrite: true);
        Assert.Equal(0, Count((await LinksOf(vi)).BdEx));

        var answer = JsonNode.Parse(await new TypedefTools(null!).BindTypedefConstantsAsync(
            vi, "Mode Name.vi", "Mode", route: "file"))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        var mine = await LinksOf(vi);
        var labview = await LinksOf(Comp("F", "Format Reading bound LV.vi"));
        Assert.Equal(4, Count(labview.BdEx));
        Assert.Equal(labview.BdEx, mine.BdEx);
    }

    /// <summary>
    /// A class member's panel holds an FPPI record (the class control's link) and FPEx 0. The
    /// route grew it to 1 beside two records, and LabVIEW refused the file: Error 74, load error
    /// 3 "Could not load front panel", the whole class broken, while the answer said ok and
    /// verified (acceptance of 2026-12-07, F2). The count is the block's records: 2.
    /// </summary>
    [Fact]
    public async Task A_class_members_FPEx_counts_every_front_panel_link_after_the_bind()
    {
        if (!Ready()) return;
        string Mem(params string[] p) => Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "bind-typedef", "member", .. p]);
        var cls = Path.Combine(_dir, "Classes", "Sensor");
        Directory.CreateDirectory(cls);
        File.Copy(Mem("Types", "Mode.ctl"), Path.Combine(_dir, "Types", "Mode.ctl"), overwrite: true);
        foreach (var f in new[] { "Sensor.lvclass", "Set Mode.vi" })
            File.Copy(Mem("Classes", "Sensor", f), Path.Combine(cls, f), overwrite: true);
        var vi = Path.Combine(cls, "Set Mode.vi");
        Assert.Equal(0, Count((await LinksOf(vi)).FpEx));

        var answer = JsonNode.Parse(await new TypedefTools(null!).BindPaneTypedefAsync(vi,
            Bindings(("Mode", Path.Combine(_dir, "Types", "Mode.ctl"))),
            lvclassPath: Path.Combine(cls, "Sensor.lvclass"), route: "file"))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        var fpEx = (await LinksOf(vi)).FpEx;
        Assert.Equal(2, Count(fpEx));
        Assert.Equal(4 + 4 * 2, fpEx.Length);
        Assert.All(fpEx[4..], b => Assert.Equal(0, b));
    }

    [Fact]
    public async Task A_subVI_not_on_the_diagram_is_refused_with_the_names_there()
    {
        if (!Ready()) return;
        var vi = Stage("Caller plain LV.vi");
        var answer = JsonNode.Parse(await new TypedefTools(null!).BindTypedefConstantsAsync(
            vi, "Nope.vi", "Gain", route: "file"))!;
        Assert.Equal("fileRouteRefused", answer["errorKind"]!.GetValue<string>());
        Assert.Contains("subViNotOnDiagram", answer.ToJsonString());
        Assert.Contains("Sub.vi", answer["error"]!.GetValue<string>());
    }

    /// <summary>G2 of the second branch acceptance (2026-12-07): LabVIEW's route needs an active
    /// project, and the tool had no projectPath - unlike bind_pane_typedef and set_representation.
    /// A projectPath that names no file is refused before anything is read or opened.</summary>
    [Fact]
    public async Task A_projectPath_that_names_no_file_is_refused()
    {
        if (!Ready()) return;
        var vi = Stage("Caller plain LV.vi");
        var before = await File.ReadAllBytesAsync(vi);
        var answer = JsonNode.Parse(await new TypedefTools(null!).BindTypedefConstantsAsync(
            vi, "Sub.vi", "Gain", projectPath: Path.Combine(Path.GetDirectoryName(vi)!, "nowhere.lvproj")))!;
        Assert.Equal("badArguments", answer["errorKind"]!.GetValue<string>());
        Assert.Equal(before, await File.ReadAllBytesAsync(vi));
    }

    [Fact]
    public void The_scripts_refusal_line_becomes_a_kind_and_a_detail()
    {
        var (answer, kind, detail) = TypedefTools.BindRefusal("note\nCANNOT BIND (libraryTypedef): T.ctl is a member of L.lvlib\n");
        Assert.Null(answer);
        Assert.Equal("libraryTypedef", kind);
        Assert.Equal("T.ctl is a member of L.lvlib", detail);
        Assert.Equal("scriptFailed", TypedefTools.BindRefusal("Traceback ...").Kind);
    }
}
