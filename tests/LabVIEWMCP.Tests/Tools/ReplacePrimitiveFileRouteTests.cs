// ReplacePrimitiveFileRouteTests.cs - lvai_replace_primitive's FILE route (2026-12-06): a primitive
// replaced inside the VI with no LabVIEW. The reference is LabVIEW's own Replace of the same node
// on the same VI (Fixtures/replace-primitive: Base.vi, and Swap1.vi / Swap3.vi as LabVIEW 2026
// saved them after Add -> Subtract and Less? -> Greater Or Equal?). LabVIEW re-creates the node
// with fresh uids at the front of the node list, so the files are compared node by node by
// position: primResID, primIndex on the node and on every terminal, dco classes and termBounds,
// and which positions each wire joins. SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class ReplacePrimitiveFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "primfile-" + Guid.NewGuid().ToString("n")[..8]);

    public ReplacePrimitiveFileRouteTests()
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

    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "replace-primitive", name);

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    private string Copy(string fixture)
    {
        var vi = Path.Combine(_dir, fixture);
        File.Copy(Fixture(fixture), vi);
        return vi;
    }

    /// <summary>Every primitive of the diagram as "bounds: resID index [class termBounds index]...",
    /// and every wire as the sorted bounds of the nodes it joins - uid-free.</summary>
    private async Task<List<string>> Diagram(string vi)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(vi, dir, annotate: false, 120, default))!;
        var main = answer["mainXml"]!.GetValue<string>();
        var bd = XDocument.Load(Path.Combine(dir, Path.GetFileNameWithoutExtension(main) + "_BDHb.xml"));
        var owner = new Dictionary<string, string>();   // term uid -> its node's bounds
        var lines = new List<string>();
        foreach (var prim in bd.Descendants().Where(e => (string?)e.Attribute("class") == "prim"))
        {
            var bounds = (string?)prim.Element("bounds") ?? "";
            var terms = prim.Element("termList")?.Elements().ToList() ?? [];
            foreach (var t in terms) owner[(string)t.Attribute("uid")!] = bounds;
            lines.Add($"{bounds}: {(string?)prim.Element("primResID")} {(string?)prim.Element("primIndex")} " +
                      string.Join(" ", terms.Select(t => t.Element("dco")).Select(d =>
                          $"[{(string?)d?.Attribute("class")} {(string?)d?.Element("termBounds")} {(string?)d?.Element("primIndex")}]")));
        }
        foreach (var signal in bd.Descendants().Where(e => (string?)e.Attribute("class") == "signal"))
            lines.Add("wire " + string.Join(" | ", signal.Element("termList")!.Elements()
                .Select(t => owner.GetValueOrDefault((string)t.Attribute("uid")!, "terminal")).Order()));
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    [Theory]
    [InlineData("Add", "Subtract", "Swap1.vi")]
    [InlineData("Less?", "Greater Or Equal?", "Swap3.vi")]
    public async Task The_file_route_writes_what_LabVIEWs_Replace_saves(string from, string to, string labview)
    {
        if (!Ready()) return;
        var vi = Copy("Base.vi");
        var version = SaveVersions.Of(vi);
        var answer = JsonNode.Parse(await new InPlaceEditTools(null!).ReplacePrimitiveAsync(vi, from, to))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal(1, answer["replaced"]!.GetValue<int>());
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
        Assert.Equal(await Diagram(Fixture(labview)), await Diagram(vi));
    }

    /// <summary>A file pinned to LabVIEW 20.0 stays 20.0 - LabVIEW's route saved 26.0 into it.</summary>
    [Fact]
    public async Task A_pinned_VI_keeps_its_save_version_and_every_match_is_replaced()
    {
        if (!Ready()) return;
        var vi = Copy("Prim File 20.vi");
        Assert.Equal("20.0", SaveVersions.Of(vi));
        var answer = JsonNode.Parse(await new InPlaceEditTools(null!).ReplacePrimitiveAsync(vi, "And", "Exclusive Or"))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal(2, answer["replaced"]!.GetValue<int>());
        Assert.Equal(0, answer["fromAfter"]!.GetValue<int>());
        Assert.Equal(2, answer["toAfter"]!.GetValue<int>());
        Assert.Equal("20.0", SaveVersions.Of(vi));
    }

    /// <summary>What the file route cannot judge is refused by name with route "file", the file untouched:
    /// a conversion changes the output type, Or's terminals are another size than Exclusive Or's,
    /// and LabVIEW's traversal order (which `occurrences` counts) is not heap order.</summary>
    [Theory]
    [InlineData("Base.vi", "To Unsigned Word Integer", "To Long Integer", null, "notOneFamily")]
    [InlineData("Prim File 20.vi", "And", "Or", null, "shapeDiffers")]
    [InlineData("Prim File 20.vi", "Add", "Subtract", "1", "occurrenceOrder")]
    [InlineData("Base.vi", "Add", "No Such Primitive", null, "unknownPrimitive")]
    public async Task What_the_file_route_cannot_judge_is_refused_and_nothing_is_written(
        string fixture, string from, string to, string? occurrences, string reason)
    {
        if (!Ready()) return;
        var vi = Copy(fixture);
        var before = await File.ReadAllBytesAsync(vi);
        var answer = JsonNode.Parse(await new InPlaceEditTools(null!).ReplacePrimitiveAsync(
            vi, from, to, occurrences, route: "file"))!;
        Assert.Equal("fileRouteRefused", answer["errorKind"]!.GetValue<string>());
        Assert.Equal(reason, answer["detail"]!["reason"]!.GetValue<string>());
        Assert.Equal(before, await File.ReadAllBytesAsync(vi));
    }

    [Fact]
    public void A_dry_run_a_malleable_VI_and_unreadable_occurrences_are_named_before_anything_is_read()
    {
        Assert.Equal("dryRun", InPlaceEditTools.ReplaceFileUnfit(@"C:\p\A.vi", true, null)?.Kind);
        Assert.Equal("fileKind", InPlaceEditTools.ReplaceFileUnfit(@"C:\p\A.vim", false, null)?.Kind);
        Assert.Equal("occurrences", InPlaceEditTools.ReplaceFileUnfit(@"C:\p\A.vi", false, "0,x")?.Kind);
        Assert.Equal("occurrences", InPlaceEditTools.ReplaceFileUnfit(@"C:\p\A.vi", false, "1,1")?.Kind);
        Assert.Null(InPlaceEditTools.ReplaceFileUnfit(@"C:\p\A.vi", false, "all"));
        Assert.Null(InPlaceEditTools.ReplaceFileUnfit(@"C:\p\A.vit", false, "0, 1"));
    }
}
