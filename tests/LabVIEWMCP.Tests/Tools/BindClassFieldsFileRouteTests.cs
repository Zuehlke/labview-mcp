// BindClassFieldsFileRouteTests.cs - lvai_bind_class_fields' FILE route (2026-12-06): typedefs bound
// onto a class's private data fields with no LabVIEW. The reference is LabVIEW 2026's own route on the
// same files that day (Fixtures/bind-class-fields: `before` with Pump.lvclass - fields Gain DBL,
// Mode U16, Rate DBL - beside Gain.ctl (DBL) and Mode.ctl (U16) typedefs; `labview` as LabVIEW's
// export, Replace and import left the class): every field's type, the VICC and TDCC links and their
// relative paths must be what LabVIEW wrote. Not compared, by design: the control's data space and
// compiled code (TM80, DFDS, VICD, ...), which the file route drops for LabVIEW to derive on load,
// and NI.Lib.Version / NI.LVClass.Geneology, which LabVIEW's bind bumped and the file route keeps (a
// class without the bump loaded, and LabVIEW's next save left it). SKIPS where the bundled
// interpreter is missing.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class BindClassFieldsFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bindfld-" + Guid.NewGuid().ToString("n")[..8]);

    public BindClassFieldsFileRouteTests()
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
        Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "bind-class-fields", .. parts]);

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

    private static string Bindings(string root, params (string Field, string Ctl)[] pairs) =>
        new JsonArray([.. pairs.Select(p => (JsonNode)new JsonObject
        {
            ["field"] = p.Field,
            ["ctlPath"] = Path.Combine(root, p.Ctl),
        })]).ToJsonString();

    private static string Property(string lvclass, string name) =>
        XDocument.Load(lvclass).Descendants("Property").First(p => (string?)p.Attribute("Name") == name).Value;

    /// <summary>The private data control's link facts and its consolidated types, in a stable order.</summary>
    private async Task<List<string>> Facts(string lvclass)
    {
        var ctl = Path.Combine(_dir, "c-" + Guid.NewGuid().ToString("n")[..6] + ".ctl");
        await File.WriteAllBytesAsync(ctl, LvClass.Unwrap(Property(lvclass, "NI.LVClass.FlattenedPrivateDataCTL")));
        var answer = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(
            ctl, Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]), annotate: false, 120, default))!;
        var main = XElement.Load(answer["mainXml"]!.GetValue<string>());
        var facts = new List<string>();
        foreach (var block in new[] { "LIvi", "LIfp", "LIbd" })
            foreach (var record in main.Elements(block).Elements("Section").Elements().Elements())
            {
                var names = record.Elements("LinkSaveQualName").Elements("String").Select(s => s.Value);
                var path = record.Elements("LinkSavePathRef").Elements("String").Select(s => s.Value);
                facts.Add($"{block} {record.Name} [{string.Join(",", names)}] path [{string.Join(",", path)}]");
            }
        // the pane's type: the private data TypeDef, each field as LabVIEW typed it
        var vctp = main.Element("VCTP")!.Element("Section")!;
        var flat = vctp.Elements("TypeDesc").ToList();
        var conp = int.Parse(main.Element("CONP")!.Element("Section")!.Element("TypeDesc")!.Attribute("TypeID")!.Value);
        var top = vctp.Element("TopLevel")!.Elements("TypeDesc")
            .First(t => (string?)t.Attribute("Index") == conp.ToString());
        var pane = flat[int.Parse(top.Attribute("FlatTypeID")!.Value)];
        foreach (var field in pane.Element("TypeDesc")!.Elements("TypeDesc"))
        {
            var resolved = field.Attribute("TypeID") is { } id ? flat[int.Parse(id.Value)] : field;
            facts.Add("field " + Shape(resolved, flat));
        }
        facts.Sort(StringComparer.Ordinal);
        return facts;
    }

    private static string Shape(XElement t, List<XElement> flat)
    {
        if (t.Attribute("TypeID") is { } id) t = flat[int.Parse(id.Value)];
        var labels = string.Join(",", t.Elements("Label").Select(l => (string?)l.Attribute("Text")));
        var kids = string.Join(";", t.Elements("TypeDesc").Select(k => Shape(k, flat)));
        return $"{t.Attribute("Type")?.Value}:{t.Attribute("Label")?.Value}[{labels}]({kids})";
    }

    [Fact]
    public async Task The_file_route_writes_what_LabVIEWs_bind_saves()
    {
        if (!Ready()) return;
        var root = Copy();
        var lvclass = Path.Combine(root, "Pump", "Pump.lvclass");
        var version = Property(lvclass, "NI.Lib.Version");
        var geneology = Property(lvclass, "NI.LVClass.Geneology");

        var answer = JsonNode.Parse(await new ClassBindTools(null!).BindClassFieldsAsync(
            lvclass, Bindings(root, ("Gain", "Gain.ctl"), ("Mode", "Mode.ctl"))))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.All(answer["boundFields"]!.AsArray(), f => Assert.True(f!["boundInFile"]!.GetValue<bool>()));
        var labview = await Facts(Fixture("labview", "Pump", "Pump.lvclass"));
        Assert.Contains("LIfp TDCC [Gain.ctl] path [,,,Gain.ctl]", labview);
        Assert.Contains("LIvi VICC [Mode.ctl] path [,,,Mode.ctl]", labview);
        Assert.Equal(labview, await Facts(lvclass));
        Assert.NotEqual(labview, await Facts(Fixture("before", "Pump", "Pump.lvclass")));
        Assert.Equal(version, Property(lvclass, "NI.Lib.Version"));
        Assert.Equal(geneology, Property(lvclass, "NI.LVClass.Geneology"));
        var fields = await ClassBindTools.PrivateDataFields.ReadAsync(lvclass, 120, default);
        Assert.Equal(["Gain.ctl", "Mode.ctl", null], fields.TypedefNames);
    }

    [Fact]
    public async Task A_field_not_of_the_typedefs_type_is_refused_on_route_file_and_nothing_is_written()
    {
        if (!Ready()) return;
        var root = Copy();
        var lvclass = Path.Combine(root, "Pump", "Pump.lvclass");
        var before = await File.ReadAllBytesAsync(lvclass);

        var answer = JsonNode.Parse(await new ClassBindTools(null!).BindClassFieldsAsync(
            lvclass, Bindings(root, ("Mode", "Gain.ctl")), route: "file"))!;

        Assert.Equal("fileRouteRefused", answer["errorKind"]!.GetValue<string>());
        Assert.Equal("typeMismatch", answer["detail"]!["reason"]!.GetValue<string>());
        Assert.Equal(before, await File.ReadAllBytesAsync(lvclass));
    }

    [Fact]
    public void Rewrap_keeps_the_class_header_and_round_trips()
    {
        var text = Property(Fixture("before", "Pump", "Pump.lvclass"), "NI.LVClass.FlattenedPrivateDataCTL");
        var ctl = LvClass.Unwrap(text);
        var again = LvClass.Rewrap(text, ctl);
        Assert.Equal(LvClass.DecodeProperty(text), LvClass.DecodeProperty(again));
        Assert.Equal(ctl, LvClass.Unwrap(again));
    }
}
