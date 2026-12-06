// BindConstantsFileRouteTests.cs - lvai_bind_typedef_constants' FILE route (2026-12-06): constants
// wired into a subVI call turned into typedef instances with no LabVIEW and no project. The
// reference is LabVIEW's own bind of the same caller (Fixtures/bind-constants: `Caller plain LV.vi`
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
public sealed class BindConstantsFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bindfile-" + Guid.NewGuid().ToString("n")[..8]);

    public BindConstantsFileRouteTests()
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
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "bind-constants", name);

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

    /// <summary>The TDCC/VICC records (tag, name, path) and the BDEx bytes of a VI.</summary>
    private async Task<(List<string> Links, byte[] BdEx)> LinksOf(string vi)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(vi, dir, annotate: false, 120, default))!;
        var main = XDocument.Load(answer["mainXml"]!.GetValue<string>());
        var links = main.Descendants().Where(e => e.Name.LocalName is "TDCC" or "VICC")
            .Select(e => e.Name.LocalName + " " +
                         string.Join(":", e.Element("LinkSaveQualName")!.Elements().Select(s => s.Value)) + " " +
                         string.Join("/", e.Element("LinkSavePathRef")!.Elements().Select(s => s.Value)) + " " +
                         e.Element("LinkOffsetList")?.Elements().Count())
            .ToList();
        var ex = main.Descendants("BDEx").Single().Element("Section")!.Attribute("File")!.Value;
        return (links, await File.ReadAllBytesAsync(Path.Combine(Path.GetDirectoryName(answer["mainXml"]!.GetValue<string>())!, ex)));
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
