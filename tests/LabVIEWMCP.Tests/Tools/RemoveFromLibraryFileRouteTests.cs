// RemoveFromLibraryFileRouteTests.cs - lvai_remove_from_library's FILE route (2026-12-06): a VI taken
// out of a library with no LabVIEW. The reference is LabVIEW 2026's own route on the same files that
// day (Fixtures/remove-from-library: `before` with Helper.vi, Inner.vi and Mode.ctl in Lib.lvlib and
// Use.vi outside; `labview` as LabVIEW's disconnect, save and .lvlib edit of Inner.vi left them):
// the leaving VI's owner, every link record's qualified name and library path, the VILB link and the
// typedef labels must be what LabVIEW wrote, and the .lvlib must be LabVIEW's bytes. Not compared:
// VILinkField4, which LabVIEW's save set to 2 on the two qualified VIVI/VICC records (meaning not
// known; the file route leaves it, and the VI loads and runs). SKIPS where the bundled interpreter is
// missing.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class RemoveFromLibraryFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rmlib-" + Guid.NewGuid().ToString("n")[..8]);

    public RemoveFromLibraryFileRouteTests()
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

    private static string Fixture(params string[] parts) =>
        Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "remove-from-library", .. parts]);

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    private string Copy()
    {
        var root = Path.Combine(_dir, "p");
        foreach (var file in Directory.EnumerateFiles(Fixture("before"), "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(root, Path.GetRelativePath(Fixture("before"), file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        return root;
    }

    /// <summary>Every membership fact of a file, in file order: owner, link records, typedef labels.</summary>
    private async Task<List<string>> Facts(string file)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(file, dir, annotate: false, 120, default))!;
        var main = XElement.Load(answer["mainXml"]!.GetValue<string>());
        var facts = new List<string>();
        foreach (var lib in main.Elements("LIBN").Elements("Section").Elements("Library"))
            facts.Add("owner " + lib.Value);
        foreach (var block in new[] { "LIvi", "LIfp", "LIbd" })
            foreach (var record in main.Elements(block).Elements("Section").Elements().Elements())
            {
                var names = record.Elements("LinkSaveQualName").Elements("String").Select(s => s.Value);
                var library = record.Elements("VILSPathRef").Elements("String").Select(s => s.Value);
                facts.Add($"{block} {record.Name} flag {(string?)record.Attribute("LinkSaveFlag")} [{string.Join(",", names)}] lib [{string.Join(",", library)}]");
            }
        foreach (var td in main.Descendants("TypeDesc").Where(t => (string?)t.Attribute("Type") == "TypeDef"))
            facts.Add("typedef [" + string.Join(",", td.Elements("Label").Select(l => (string?)l.Attribute("Text"))) + "]");
        facts.Sort(StringComparer.Ordinal);
        return facts;
    }

    [Fact]
    public async Task The_file_route_writes_what_LabVIEWs_disconnect_saves()
    {
        if (!Ready()) return;
        var root = Copy();
        string F(string name) => Path.Combine(root, name);
        var library = Path.Combine(root, "Lib", "Lib.lvlib");
        var untouched = new[] { "Helper.vi", "Mode.ctl", "Use.vi" }.ToDictionary(n => n, n => File.ReadAllBytes(F(n)));
        var version = SaveVersions.Of(F("Inner.vi"));

        var answer = JsonNode.Parse(await new LibraryTools(null!).RemoveFromLibraryAsync(
            library, F("Inner.vi"), Path.Combine(root, "P.lvproj"), keepInProject: false))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal(4, answer["linksQualified"]!["Inner.vi"]!.GetValue<int>());
        Assert.Equal(version, SaveVersions.Of(F("Inner.vi")));
        Assert.Equal(await Facts(Fixture("labview", "Inner.vi")), await Facts(F("Inner.vi")));
        Assert.Equal(await File.ReadAllBytesAsync(Fixture("labview", "Lib", "Lib.lvlib")), await File.ReadAllBytesAsync(library));
        foreach (var (name, bytes) in untouched) Assert.Equal(bytes, await File.ReadAllBytesAsync(F(name)));
    }

    [Fact]
    public async Task A_called_VI_is_still_refused_before_any_route()
    {
        var root = Copy();
        var answer = JsonNode.Parse(await new LibraryTools(null!).RemoveFromLibraryAsync(
            Path.Combine(root, "Lib", "Lib.lvlib"), Path.Combine(root, "Helper.vi"), Path.Combine(root, "P.lvproj")))!;
        Assert.Equal("hasCallers", answer["errorKind"]!.GetValue<string>());
    }
}
