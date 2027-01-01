// AddClassFieldFileRouteTests.cs - lvai_add_class_field's FILE route (2026-12-06): scalar fields
// added to a class with no LabVIEW. The reference is LabVIEW 2026's own add on the same class that day
// (Fixtures/add-class-field: Pump.lvclass at 1.0.0.1 with Gain, Mode, Rate, then LabVIEW's add of
// string.Hersteller and int32.Baujahr at 1.0.0.2): the class version, the fields and the mutation
// history must be LabVIEW's - the history byte for byte except the private data TypeDef's Flag1, the
// type's modification time, which is the moment of the add. A file route that KEPT the old Flag1
// loaded, but LabVIEW took the grown type for the old one: the accessor wizard then built
// `Read Hersteller.vi` around an Unbundle By Name of Gain (measured 2026-12-06, docs/lvclass-creation.md
// §10i). SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class AddClassFieldFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "addfld-" + Guid.NewGuid().ToString("n")[..8]);

    public AddClassFieldFileRouteTests()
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

    private static string Fixture(string version) => Path.Combine(
        RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "add-class-field", $"Pump-{version}.lvclass");

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    private string Copy()
    {
        var target = Path.Combine(_dir, "Pump", "Pump.lvclass");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Fixture("1.0.0.1"), target);
        return target;
    }

    private static string Text(string path) => File.ReadAllText(path);
    private static byte[] History(string text) => LvClass.DecodeProperty(ClassGeneology.Property.Match(text).Groups[2].Value);
    private static byte[] Control(string text) => LvClass.Unwrap(ClassGeneology.PrivateData.Match(text).Groups[2].Value);

    /// <summary>The private data TypeDef's Flag1, the u32 after its 4-byte TD header.</summary>
    private static uint Flag1(byte[] control, string classFile)
    {
        var typedef = ClassGeneology.EntryTypes(control, classFile).Types[^1];
        return (uint)(typedef[4] << 24 | typedef[5] << 16 | typedef[6] << 8 | typedef[7]);
    }

    [Fact]
    public async Task The_file_route_writes_what_LabVIEWs_add_saves()
    {
        if (!Ready()) return;
        var lvclass = Copy();
        var before = File.ReadAllBytes(lvclass);

        var answer = JsonNode.Parse(await new ClassFieldTools().AddClassFieldAsync(
            lvclass, fields: "string.Hersteller,int32.Baujahr"))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal(3, answer["nextFromField"]!.GetValue<int>());
        var ours = Text(lvclass);
        var labview = Text(Fixture("1.0.0.2"));
        Assert.Equal(ClassGeneology.LibVersion.Match(labview).Groups[2].Value, ClassGeneology.LibVersion.Match(ours).Groups[2].Value);
        Assert.Equal(ClassGeneology.EntryTypes(Control(labview), "Pump.lvclass").Labels,
                     ClassGeneology.EntryTypes(Control(ours), "Pump.lvclass").Labels);

        // the history: LabVIEW's, but for the four Flag1 bytes of the new entry's TypeDef
        var flag = Flag1(Control(ours), "Pump.lvclass");
        Assert.True(flag > Flag1(Control(Text(Fixture("1.0.0.1"))), "Pump.lvclass"), "Flag1 must move on: it is the type's modification time");
        var written = History(ours);
        var expected = History(labview);
        Assert.Equal(expected.Length, written.Length);
        var differing = Enumerable.Range(0, written.Length).Where(i => written[i] != expected[i]).ToList();
        Assert.True(differing.Count <= 4 && (differing.Count == 0 || differing[^1] - differing[0] < 4),
            "the histories differ beyond Flag1 at " + string.Join(",", differing));

        ClassStamp.AssertNotApplied(lvclass);
        ClassStamp.AssertInStep(Fixture("1.0.0.2"));   // as LabVIEW leaves it

        // the rest of the class file is untouched
        Assert.Equal(XDocument.Parse(Encoding(before)).Descendants("Item").Count(), XDocument.Load(lvclass).Descendants("Item").Count());
    }

    /// <summary>
    /// A class in a project PINNED older than the LabVIEW that wrote its private data control - NI's
    /// provider writes the running LabVIEW's version in a pinned project too. The route composed at the
    /// pin and refused every such class as `versionMismatch` (acceptance F4, 2026-12-07); it composes in
    /// the control's own version now, and the control keeps it.
    /// </summary>
    [Fact]
    public async Task A_class_in_a_project_pinned_older_than_its_control_is_added_in_the_controls_version()
    {
        if (!Ready()) return;
        var lvclass = Copy();
        File.WriteAllText(Path.Combine(_dir, "Pinned.lvproj"), """
            <?xml version='1.0' encoding='UTF-8'?>
            <Project Type="Project" LVVersion="25008000"><Property Name="NI.LV.All.SaveVersion" Type="Str">25.0</Property><Item Name="My Computer" Type="My Computer"><Item Name="Pump.lvclass" Type="LVClass" URL="../Pump/Pump.lvclass"/></Item></Project>
            """);
        Assert.Equal("25.0", SaveVersions.PinFor(lvclass)?.Version);
        var controlVersion = ControlVersion(Text(lvclass));
        Assert.NotEqual("25.0", controlVersion);

        var answer = JsonNode.Parse(await new ClassFieldTools().AddClassFieldAsync(
            lvclass, fields: "int32.Retries=3", route: "file"))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal(controlVersion, ControlVersion(Text(lvclass)));
    }

    private string ControlVersion(string text)
    {
        var ctl = Path.Combine(_dir, "pd-" + Guid.NewGuid().ToString("n")[..6] + ".ctl");
        File.WriteAllBytes(ctl, Control(text));
        return SaveVersions.Of(ctl)!;
    }

    private static string Encoding(byte[] bytes) => new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true).ReadToEnd();

    [Fact]
    public async Task A_field_the_history_cannot_flatten_is_refused_and_nothing_is_written()
    {
        if (!Ready()) return;
        var lvclass = Copy();
        var before = File.ReadAllBytes(lvclass);

        var answer = JsonNode.Parse(await new ClassFieldTools().AddClassFieldAsync(
            lvclass, fields: "timestamp.Stamp", route: "file"))!;

        Assert.Equal("fileRouteRefused", answer["errorKind"]?.GetValue<string>());
        Assert.Equal("fieldType", answer["detail"]?["reason"]?.GetValue<string>());
        Assert.Equal(before, File.ReadAllBytes(lvclass));
    }
}
