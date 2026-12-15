// NewLibraryFileTests.cs - the file route of lvai_create_library. The reference is LabVIEW's own:
// five libraries LabVIEW 2026 made with Library.Create and Save on 2026-12-14 (Fixtures/new-library),
// unpinned (26.0), pinned to 25.0 and to 20.0, two with a two-line description.
using System.Text;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

public sealed class NewLibraryFileTests
{
    private const string Description = "Line one\nLine two, with a comma: and colon";

    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "new-library", name);

    public static TheoryData<string, string, bool, bool> LabViewsLibraries => new()
    {
        { "Measure A 26.0.lvlib", "26008000", true, false },
        { "Measure B 20.0 described.lvlib", "20008000", false, true },
        { "Measure C 20.0.lvlib", "20008000", false, false },
        { "Measure D 26.0 described.lvlib", "26008000", true, true },
        { "Measure E 25.0.lvlib", "25008000", false, false },
    };

    private static string IconText(string path) =>
        System.Xml.Linq.XDocument.Load(path).Root!.Elements("Property")
            .Single(p => (string?)p.Attribute("Name") == OwnerXmlEdit.IconProperty).Value;

    [Theory]
    [MemberData(nameof(LabViewsLibraries))]
    public void Composed_with_LabVIEWs_icon_text_is_LabVIEWs_file_byte_for_byte(
        string name, string lvVersion, bool sourceVersion, bool described)
    {
        var path = Fixture(name);
        var content = NewLibraryFile.Compose(lvVersion, IconText(path), sourceVersion);
        if (described) content = OwnerXmlEdit.SetDescription(content, Description);
        var bytes = OwnerXmlEdit.Bytes(new OwnerXmlEdit.Text(content, Bom: true));
        Assert.Equal(Encoding.UTF8.GetString(File.ReadAllBytes(path)), Encoding.UTF8.GetString(bytes));
        Assert.Equal(File.ReadAllBytes(path), bytes);
    }

    [Theory]
    [MemberData(nameof(LabViewsLibraries))]
    public void Our_default_icon_inflates_to_LabVIEWs(string name, string lvVersion, bool _, bool __)
    {
        var labview = OwnerIconProperty.Decode(IconText(Fixture(name)));
        var fill = labview.Indices[1 * 32 + 1];
        Assert.Contains(fill, NewLibraryFile.BannerFills);
        var ours = OwnerIconProperty.Decode(OwnerIconProperty.Encode(
            NewLibraryFile.DefaultIcon(OwnerIconProperty.Version(lvVersion), fill)));
        Assert.Equal(labview.Version, ours.Version);
        Assert.Equal(labview.Indices, ours.Indices);
        Assert.Equal(labview.Mask, ours.Mask);
        Assert.Equal(labview.Bits, ours.Bits);
        Assert.Equal(labview.Colours, ours.Colours);
    }

    [Theory]
    [MemberData(nameof(LabViewsLibraries))]
    public void Our_icon_text_for_LabVIEWs_fill_is_LabVIEWs(string name, string lvVersion, bool sourceVersion, bool described)
    {
        var path = Fixture(name);
        var fill = OwnerIconProperty.Decode(IconText(path)).Indices[1 * 32 + 1];
        var ours = NewLibraryFile.IconText(OwnerIconProperty.Version(lvVersion), fill);
        Assert.Equal(IconText(path), ours);
        var content = NewLibraryFile.Compose(lvVersion, ours, sourceVersion);
        if (described) content = OwnerXmlEdit.SetDescription(content, Description);
        Assert.Equal(File.ReadAllBytes(path), OwnerXmlEdit.Bytes(new OwnerXmlEdit.Text(content, Bom: true)));
    }

    [Fact]
    public void Each_stored_stream_inflates_to_the_banner_of_its_fill()
    {
        Assert.Equal(NewLibraryFile.BannerFills.Order(), NewLibraryFile.BannerStreams.Keys.Order());
        foreach (var fill in NewLibraryFile.BannerFills)
        {
            var decoded = OwnerIconProperty.Decode(NewLibraryFile.IconText(0x25008000, fill));
            var expected = NewLibraryFile.DefaultIcon(0x25008000, fill);
            Assert.Equal(0x25008000u, decoded.Version);
            Assert.Equal(expected.Indices, decoded.Indices);
            Assert.Equal(expected.Mask, decoded.Mask);
            Assert.Equal(expected.Bits, decoded.Bits);
            Assert.Equal(expected.Colours, decoded.Colours);
        }
    }

    [Fact]
    public void The_whole_library_parses_and_carries_its_version_in_icon_and_root()
    {
        var bytes = NewLibraryFile.Bytes("Utils.lvlib", "20008000", sourceVersion: false, Description);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var doc = System.Xml.Linq.XDocument.Parse(Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
        Assert.Equal("20008000", (string?)doc.Root!.Attribute("LVVersion"));
        Assert.Empty(doc.Root.Elements("Item"));
        var names = doc.Root.Elements("Property").Select(p => (string?)p.Attribute("Name")).ToList();
        Assert.Equal(["NI.Lib.Description", "NI.Lib.Icon", "NI.Lib.Version", "NI.LV.All.SourceOnly"], names);
        Assert.Equal(0x20008000u, OwnerIconProperty.Decode(IconText(WriteTemp(bytes))).Version);
    }

    [Theory]
    [InlineData("20.0", "20008000")]
    [InlineData("25.0", "25008000")]
    [InlineData("25.3", "25308000")]
    [InlineData("9.0", "09008000")]
    [InlineData("Editor version", null)]
    [InlineData("20.10", null)]
    public void A_pinned_save_version_gives_its_stamp(string pin, string? stamp)
    {
        Assert.Equal(stamp, NewLibraryFile.StampFor(pin));
        if (stamp is not null) Assert.Equal(pin, SaveVersions.FromWord(Convert.ToUInt32(stamp, 16)));
    }

    [Fact]
    public void The_fill_is_one_of_LabVIEWs_and_stable_per_name()
    {
        Assert.Contains(NewLibraryFile.FillFor("Utils.lvlib"), NewLibraryFile.BannerFills);
        Assert.Equal(NewLibraryFile.FillFor("Utils.lvlib"), NewLibraryFile.FillFor("UTILS.lvlib"));
        var fills = Enumerable.Range(0, 40).Select(i => NewLibraryFile.FillFor($"Lib {i}.lvlib")).Distinct().Count();
        Assert.True(fills > 1);
    }

    private const string PinnedProject = """
        <?xml version='1.0' encoding='UTF-8'?>
        <Project Type="Project" LVVersion="20008000">
        	<Property Name="NI.LV.All.SaveVersion" Type="Str">20.0</Property>
        	<Property Name="NI.LV.All.SourceOnly" Type="Bool">true</Property>
        	<Item Name="My Computer" Type="My Computer">
        		<Item Name="Dependencies" Type="Dependencies"/>
        		<Item Name="Build Specifications" Type="Build"/>
        	</Item>
        </Project>

        """;

    [Fact]
    public async Task The_tool_writes_a_pinned_library_and_its_project_entry_with_no_LabVIEW()
    {
        var dir = Directory.CreateTempSubdirectory("newlib").FullName;
        LabVIEWMcp.Tools.LibraryCreateTools.ProjectHeldOverride = _ => Task.FromResult<string?>(null);
        try
        {
            var project = Path.Combine(dir, "P.lvproj");
            LvTextFile.WriteNew(project, PinnedProject.ReplaceLineEndings("\r\n"));
            var library = Path.Combine(dir, "Utils", "Utils.lvlib");
            var answer = System.Text.Json.Nodes.JsonNode.Parse(
                await new LabVIEWMcp.Tools.LibraryCreateTools(null!).CreateLibraryAsync(
                    library, project, description: Description, route: "file"))!;
            Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
            Assert.Equal("file", (string?)answer["route"]);
            Assert.Equal("20008000", (string?)answer["lvVersion"]);
            Assert.True(answer["verify"]!["iconDecodes"]!.GetValue<bool>());

            var lib = System.Xml.Linq.XDocument.Load(library).Root!;
            Assert.Equal("20008000", (string?)lib.Attribute("LVVersion"));
            Assert.DoesNotContain(lib.Elements("Property"), p => (string?)p.Attribute("Name") == "NI.Lib.SourceVersion");
            Assert.Contains("\t\t<Item Name=\"Utils.lvlib\" Type=\"Library\" URL=\"../Utils/Utils.lvlib\"/>\r\n",
                            File.ReadAllText(project));
            Assert.Equal("20.0", SaveVersions.Of(library));
        }
        finally
        {
            LabVIEWMcp.Tools.LibraryCreateTools.ProjectHeldOverride = null;
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void The_entries_the_members_step_dropped_count_as_removed()
    {
        // Branch test 2026-12-15: six VIs left the project folder "Order" through the members
        // step's file route, and the answer read `looseEntriesRemoved: []`.
        var filled = new System.Text.Json.Nodes.JsonObject
        {
            ["projectEntriesDropped"] = new System.Text.Json.Nodes.JsonArray(@"C:\P\Order\Aaa.vi", @"C:\P\Order\Step 10.vi"),
        };
        Assert.Equal(["Aaa.vi", "Step 10.vi"], LabVIEWMcp.Tools.LibraryCreateTools.EntriesDroppedByMembers(filled));
        Assert.Empty(LabVIEWMcp.Tools.LibraryCreateTools.EntriesDroppedByMembers(null));
    }

    [Fact]
    public async Task A_project_LabVIEW_holds_refuses_the_file_route_and_writes_nothing()
    {
        var dir = Directory.CreateTempSubdirectory("newlib").FullName;
        LabVIEWMcp.Tools.LibraryCreateTools.ProjectHeldOverride = _ => Task.FromResult<string?>("held in a test");
        try
        {
            var project = Path.Combine(dir, "P.lvproj");
            LvTextFile.WriteNew(project, PinnedProject.ReplaceLineEndings("\r\n"));
            var before = File.ReadAllBytes(project);
            var library = Path.Combine(dir, "Utils.lvlib");
            var answer = System.Text.Json.Nodes.JsonNode.Parse(
                await new LabVIEWMcp.Tools.LibraryCreateTools(null!).CreateLibraryAsync(library, project, route: "file"))!;
            Assert.Equal("fileRouteRefused", (string?)answer["errorKind"] ?? (string?)answer["error"]);
            Assert.False(File.Exists(library));
            Assert.Equal(before, File.ReadAllBytes(project));
        }
        finally
        {
            LabVIEWMcp.Tools.LibraryCreateTools.ProjectHeldOverride = null;
            Directory.Delete(dir, true);
        }
    }

    private static string WriteTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"newlib-{Guid.NewGuid():N}.lvlib");
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
