// AddToLibraryFileRouteTests.cs - lvai_add_to_library's FILE route (2026-12-06): existing files put
// into a library with no LabVIEW. The reference is LabVIEW 2026's own route on the same files that
// day (Fixtures/add-to-library: `before` as lvai_create_library left them with Inner.vi a member,
// `labview` as LabVIEW's add of Mode.ctl and Helper.vi and its project close left them): the owner
// each file names, the qualified names and library paths of the link records that point at an added
// file, and the labels of every typedef of an added .ctl must be what LabVIEW wrote, and the .lvlib
// and the .lvproj must be LabVIEW's bytes, and each added file's VILB link to the library (compared
// since 2026-12-07: without it LabVIEW did not enforce a private scope, issue #184). Not compared:
// the order of link records, type-table numbering. SKIPS where the bundled interpreter is
// missing.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class AddToLibraryFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "addlib-" + Guid.NewGuid().ToString("n")[..8]);

    public AddToLibraryFileRouteTests()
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
        Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "add-to-library", .. parts]);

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

    private async Task<List<string>> MembershipFacts(string file)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(file, dir, annotate: false, 120, default))!;
        var main = XElement.Load(answer["mainXml"]!.GetValue<string>());
        var facts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var lib in main.Elements("LIBN").Elements("Section").Elements("Library"))
            facts.Add("owner " + lib.Value);
        foreach (var block in new[] { "LIvi", "LIfp", "LIbd" })
            foreach (var record in main.Elements(block).Elements("Section").Elements().Elements())
            {
                var names = record.Elements("LinkSaveQualName").Elements("String").Select(s => s.Value).ToList();
                if (record.Name == "VILB")
                {
                    // the link to the owner FILE: without it LabVIEW does not enforce the scope (#184)
                    var path = record.Elements("LinkSavePathRef").Elements("String").Select(s => s.Value);
                    facts.Add($"{block} VILB flag {(string?)record.Attribute("LinkSaveFlag")} tp {(string?)record.Element("LinkSavePathRef")?.Attribute("TpVal")} [{string.Join(",", path)}]");
                    continue;
                }
                if (names.LastOrDefault() is not ("Mode.ctl" or "Helper.vi")) continue;
                var library = record.Elements("VILSPathRef").Elements("String").Select(s => s.Value);
                facts.Add($"{block} {record.Name} flag {(string?)record.Attribute("LinkSaveFlag")} [{string.Join(",", names)}] lib [{string.Join(",", library)}]");
            }
        foreach (var td in main.Descendants("TypeDesc").Where(t => (string?)t.Attribute("Type") == "TypeDef"))
        {
            var labels = td.Elements("Label").Select(l => (string?)l.Attribute("Text")).ToList();
            if (labels.LastOrDefault() == "Mode.ctl") facts.Add("typedef [" + string.Join(",", labels) + "]");
        }
        return [.. facts];
    }

    [Fact]
    public async Task The_file_route_writes_the_membership_LabVIEWs_add_saves()
    {
        if (!Ready()) return;
        var root = Copy();
        var library = Path.Combine(root, "Lib", "Lib.lvlib");
        var project = Path.Combine(root, "P.lvproj");
        string F(string name) => Path.Combine(root, name);
        var versions = new[] { "Mode.ctl", "Helper.vi", "Inner.vi", "Use.vi" }.Select(n => SaveVersions.Of(F(n))).ToList();

        var answer = JsonNode.Parse(await new LibraryTools(null!).AddToLibraryAsync(library,
            new JsonArray(new JsonObject { ["path"] = F("Mode.ctl") }, new JsonObject { ["path"] = F("Helper.vi") }).ToJsonString(),
            projectPath: project))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal([F("Use.vi")], answer["callersRewritten"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal([F("Inner.vi")], answer["membersRelabelled"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(2, answer["projectEntriesDropped"]!.AsArray().Count);
        Assert.Empty(answer["projectEntriesToRemove"]!.AsArray());
        Assert.Equal(versions, new[] { "Mode.ctl", "Helper.vi", "Inner.vi", "Use.vi" }.Select(n => SaveVersions.Of(F(n))));
        foreach (var name in new[] { "Mode.ctl", "Helper.vi", "Inner.vi", "Use.vi" })
            Assert.Equal(await MembershipFacts(Fixture("labview", name)), await MembershipFacts(F(name)));
        Assert.Equal(await File.ReadAllBytesAsync(Fixture("labview", "Lib", "Lib.lvlib")), await File.ReadAllBytesAsync(library));
        Assert.Equal(await File.ReadAllTextAsync(Fixture("labview", "P.lvproj")), await File.ReadAllTextAsync(project));
    }

    [Fact]
    public async Task A_class_item_is_left_to_LabVIEWs_route()
    {
        var root = Copy();
        var cls = Path.Combine(root, "C.lvclass");
        await File.WriteAllTextAsync(cls, "<?xml version='1.0' encoding='UTF-8'?>\r\n<LVClass LVVersion=\"26008000\">\r\n</LVClass>");
        var answer = JsonNode.Parse(await new LibraryTools(null!).AddToLibraryAsync(Path.Combine(root, "Lib", "Lib.lvlib"),
            new JsonArray(new JsonObject { ["path"] = cls }).ToJsonString(), projectPath: Path.Combine(root, "P.lvproj"),
            route: "file"))!;
        Assert.Equal("fileRouteRefused", answer["errorKind"]!.GetValue<string>());
        Assert.Contains("itemType", answer.ToJsonString());
    }

    [Fact]
    public void A_private_item_carries_the_scope_property_LabVIEW_writes()
    {
        const string lib = "<?xml version='1.0' encoding='UTF-8'?>\r\n<Library LVVersion=\"26008000\">\r\n" +
                           "\t<Item Name=\"Inner.vi\" Type=\"VI\" URL=\"../../Inner.vi\"/>\r\n</Library>";
        var text = OwnerXmlEdit.AddItems(lib, [("Helper.vi", "../../Helper.vi")], null, privateScope: true);
        Assert.Contains("\t<Item Name=\"Helper.vi\" Type=\"VI\" URL=\"../../Helper.vi\">\r\n" +
                        "\t\t<Property Name=\"NI.LibItem.Scope\" Type=\"Int\">2</Property>\r\n" +
                        "\t</Item>\r\n\t<Item Name=\"Inner.vi\"", text);
        var moved = OwnerXmlEdit.AddItems(lib, [("Helper.vi", "../../Helper.vi")], "Private", privateScope: true);
        Assert.Contains("\t<Item Name=\"Private\" Type=\"Folder\">\r\n" +
                        "\t\t<Item Name=\"Helper.vi\" Type=\"VI\" URL=\"../../Helper.vi\">\r\n" +
                        "\t\t\t<Property Name=\"NI.LibItem.Scope\" Type=\"Int\">2</Property>\r\n" +
                        "\t\t</Item>\r\n\t</Item>", moved);
        Assert.Equal([2], [.. XDocument.Parse(moved).Descendants("Property").Select(p => int.Parse(p.Value))]);
    }
}
