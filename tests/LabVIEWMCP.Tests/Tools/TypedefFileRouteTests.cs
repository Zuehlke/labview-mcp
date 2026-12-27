// TypedefFileRouteTests.cs - lvai_create_typedef's FILE route (2026-12-06): a typedef .ctl composed
// with no LabVIEW. The reference is LabVIEW 2026's own save of lvai_create_typedef for the same
// type (Fixtures/typedef-file, saved that day): what makes a .ctl a typedef - the catalogue's
// flags, the TypeDef at the head of the type table, the connector pane naming it, the empty
// diagram - must be what LabVIEW wrote. Not compared: data-space types LabVIEW adds to the table
// (a composed VI carries none either, and LabVIEW loads both), uids, positions, hashes.
// SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class TypedefFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tdfile-" + Guid.NewGuid().ToString("n")[..8]);

    public TypedefFileRouteTests()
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
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "typedef-file", name);

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    /// <summary>What makes a .ctl a typedef, read from its extract as lines to compare.</summary>
    private async Task<List<string>> TypedefFacts(string ctl)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools().ExtractAsync(ctl, dir, annotate: false, 120, default))!;
        var mainXml = answer["mainXml"]!.GetValue<string>();
        var stem = Path.Combine(dir, Path.GetFileNameWithoutExtension(mainXml));
        var main = XElement.Load(mainXml);
        var lvsr = main.Element("LVSR")!.Element("Section")!;
        string Attrs(XElement? e, params string[] names) =>
            e is null ? "-" : string.Join(" ", names.Select(n => $"{n}={(string?)e.Attribute(n)}"));
        static string Tree(XElement e) =>
            new XElement(e.Name, e.Attributes().Where(a => a.Name != "Signature"),
                         e.Elements().Select(Tree)).ToString(SaveOptions.DisableFormatting);
        var facts = new List<string>
        {
            "type " + (string?)main.Attribute("Type"),
            "section " + (string?)lvsr.Attribute("Name"),
            "execution " + Attrs(lvsr.Element("Execution"), "TypeDefVI", "StrictTypeDefVI"),
            "execution2 " + Attrs(lvsr.Element("Execution2"), "InlinableDiagram", "SourceOnly"),
            "buttons " + Tree(lvsr.Element("ButtonsHidden")!),
            "instrument " + Attrs(lvsr.Element("Instrument"), "Type", "InStBit23"),
            "bdpw " + (main.Element("BDPW") is not null),
            "strg " + (main.Element("STRG") is not null),
            "livi " + Tree(main.Element("LIvi")!.Element("Section")!),
            "conp " + Tree(main.Element("CONP")!.Element("Section")!),
            "cpc2 " + Tree(main.Element("CPC2")!.Element("Section")!),
            "typedef " + Tree(ConsolidatedType(main.Element("VCTP")!.Element("Section")!, 1)),
        };
        var fp = XElement.Load(stem + "_FPHb.xml");
        var dcos = fp.Descendants().Where(e => (string?)e.Attribute("class") == "fPDCO").ToList();
        facts.Add("panel controls " + dcos.Count);
        facts.Add("panel terminal " + dcos.Any(d => d.Element("termListLength") is not null));
        var bd = XElement.Load(stem + "_BDHb.xml");
        foreach (var e in bd.DescendantsAndSelf()) e.Attribute("uid")?.Remove();
        facts.Add("diagram " + bd.ToString(SaveOptions.DisableFormatting));
        return facts;
    }

    /// <summary>A consolidated type by its TypeID, every flat-table reference in it expanded - the
    /// flat order differs between LabVIEW's table and the composer's.</summary>
    private static XElement ConsolidatedType(XElement vctp, int typeId)
    {
        var flat = vctp.Elements("TypeDesc").ToList();
        var index = vctp.Element("TopLevel")!.Elements("TypeDesc")
            .Single(t => (int)t.Attribute("Index")! == typeId);
        XElement Expand(XElement t)
        {
            if (t.Attribute("TypeID") is { } id && t.Attribute("Type") is null)
                return Expand(flat[(int)id]);
            return new XElement(t.Name, t.Attributes(), t.Elements().Select(Expand));
        }
        return Expand(flat[(int)index.Attribute("FlatTypeID")!]);
    }

    /// <summary>
    /// Three of LabVIEW's saves of that day: a DBL, a U16 enum and a cluster of two DBL. The
    /// composed .ctl carries the same typedef facts, no compiled code, the running version.
    /// </summary>
    [Theory]
    [InlineData("Gain.ctl", "double")]
    [InlineData("Mode.ctl", "uint16{Off,Voltage,Current}")]
    [InlineData("Limits.ctl", "cluster{double.Min,double.Max}")]
    public async Task The_file_route_composes_the_typedef_LabVIEW_saves(string name, string type)
    {
        if (!Ready()) return;
        var ctl = Path.Combine(_dir, name);
        var answer = JsonNode.Parse(await new TypedefCreateTools().CreateTypedefAsync(ctl, type))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.False(BulkTools.ContainsCompiledCode(ctl));
        Assert.Equal(await TypedefFacts(Fixture(name)), await TypedefFacts(ctl));
    }

    /// <summary>A .ctl beside a project pinned to LabVIEW 2020 is written in 2020's version.</summary>
    [Fact]
    public async Task A_pinned_project_keeps_its_save_version()
    {
        if (!Ready()) return;
        File.WriteAllText(Path.Combine(_dir, "P.lvproj"), """
            <?xml version='1.0' encoding='UTF-8'?>
            <Project Type="Project" LVVersion="20008000"><Property Name="NI.LV.All.SaveVersion" Type="Str">20.0</Property><Item Name="My Computer" Type="My Computer"/></Project>
            """);
        var ctl = Path.Combine(_dir, "Gain.ctl");
        var answer = JsonNode.Parse(await new TypedefCreateTools().CreateTypedefAsync(ctl, "double"))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("20.0", SaveVersions.Of(ctl));
        Assert.Equal("20.0", answer["savedAs"]!.GetValue<string>());
    }

    /// <summary>
    /// NESTED (2026-12-26): a cluster whose elements are typedefs - one of them holding typedefs itself,
    /// one .ctl twice - is bound in the file with no project: a TDCC per .ctl, no VICC, both edit bits,
    /// each element a TypeDef in the type table, as LabVIEW 2026 saved the same three files.
    /// </summary>
    [Fact]
    public async Task Element_typedefs_are_bound_in_the_file_as_LabVIEW_saves_them()
    {
        if (!Ready()) return;
        async Task<string> Make(string name, string type, params (string Label, string Ctl)[] elements)
        {
            var ctl = Path.Combine(_dir, name);
            var map = new JsonObject();
            foreach (var (label, path) in elements) map[label] = path;
            var answer = JsonNode.Parse(await new TypedefCreateTools().CreateTypedefAsync(
                ctl, type, elementTypedefsJson: elements.Length > 0 ? map.ToJsonString() : null, route: "file"))!;
            Assert.True(answer["ok"]?.GetValue<bool>() == true, answer.ToJsonString());
            Assert.Equal("file", answer["route"]!.GetValue<string>());
            return ctl;
        }
        const string side = "uint16{Left,Right}";
        var sideCtl = await Make("Menu Side.ctl", side);
        var item = $"cluster{{string.Label,{side}.Side}}";
        var itemCtl = await Make("Menu Item.ctl", item, ("Side", sideCtl));
        var outer = await Make("Outer.ctl", $"cluster{{{side}.From,{item}.Picked,{side}.To}}",
                               ("From", sideCtl), ("Picked", itemCtl), ("To", sideCtl));

        var answer = JsonNode.Parse(await new PyLabviewTools().ExtractAsync(outer, Path.Combine(_dir, "x"), false, 120, default))!;
        var main = XElement.Load(answer["mainXml"]!.GetValue<string>());
        Assert.Empty(main.Element("LIvi")!.Descendants("VICC"));
        var links = main.Element("LIfp")!.Descendants("TDCC").ToDictionary(
            t => t.Element("LinkSaveQualName")!.Element("String")!.Value, t => t);
        Assert.Equal(["Menu Item.ctl", "Menu Side.ctl"], links.Keys.Order());
        // From, To and the one inside Picked
        Assert.Equal(3, main.Element("LIfp")!.Descendants("TDCC")
            .Where(t => t.Element("LinkSaveQualName")!.Element("String")!.Value == "Menu Side.ctl")
            .SelectMany(t => t.Descendants("Offset")).Count());
        var instrument = main.Element("LVSR")!.Element("Section")!.Element("Instrument")!;
        Assert.Equal(("1", "1"), ((string?)instrument.Attribute("InStBit13"), (string?)instrument.Attribute("InStBit23")));
        var typedef = ConsolidatedType(main.Element("VCTP")!.Element("Section")!, 1);
        Assert.Equal(["Outer.ctl", "Menu Side.ctl", "Menu Item.ctl", "Menu Side.ctl", "Menu Side.ctl"],
            typedef.DescendantsAndSelf().Where(t => (string?)t.Attribute("Type") == "TypeDef")
                   .Select(t => (string?)t.Elements("Label").Last().Attribute("Text")));
        Assert.False(BulkTools.ContainsCompiledCode(outer));
    }

    /// <summary>The file route needs no project for element typedefs; LabVIEW's Replace does, and says so first.</summary>
    [Fact]
    public async Task LabVIEWs_route_for_element_typedefs_still_asks_for_the_project()
    {
        if (!Ready()) return;
        var ctl = Path.Combine(_dir, "Item.ctl");
        var answer = JsonNode.Parse(await new TypedefCreateTools().CreateTypedefAsync(ctl,
            "cluster{uint16{Off,Voltage,Current}.Mode}",
            elementTypedefsJson: new JsonObject { ["Mode"] = Fixture("Mode.ctl") }.ToJsonString(), route: "labview"))!;
        Assert.Equal("projectNeeded", answer["errorKind"]!.GetValue<string>());
        Assert.False(File.Exists(ctl));
    }

    [Fact]
    public async Task A_strict_typedef_is_refused_on_the_file_route_and_nothing_is_written()
    {
        if (!Ready()) return;
        var ctl = Path.Combine(_dir, "Strict.ctl");
        var answer = JsonNode.Parse(await new TypedefCreateTools().CreateTypedefAsync(
            ctl, "double", strict: true, route: "file"))!;
        Assert.Equal("fileRouteRefused", answer["errorKind"]!.GetValue<string>());
        Assert.Equal("strict", answer["detail"]!["reason"]!.GetValue<string>());
        Assert.False(File.Exists(ctl));
    }

    [Fact]
    public void What_the_file_route_never_takes_is_named_before_anything_is_read()
    {
        var plain = new TypedefCreateTools.Request(@"C:\p\T.ctl", "double", "T", false, [], null);
        Assert.Null(TypedefCreateTools.TypedefFileUnfit(plain, 0));
        Assert.Equal("strict", TypedefCreateTools.TypedefFileUnfit(plain with { Strict = true }, 0)!.Value.Kind);
        Assert.Null(TypedefCreateTools.TypedefFileUnfit(
            plain with { Elements = [new("Mode", 0, @"C:\p\Mode.ctl")] }, 0));
        Assert.Equal("classObjects", TypedefCreateTools.TypedefFileUnfit(plain, 1)!.Value.Kind);
        Assert.Equal("refnumElement", TypedefCreateTools.TypedefFileUnfit(
            plain with { Refnum = TypedefCreateTools.RefnumMakers.Values.First() }, 0)!.Value.Kind);
    }
}
