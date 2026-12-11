// OwnerXmlEditTests.cs - the file route of lvai_set_class_description and lvai_move_to_folder.
// The reference is LabVIEW's own save: Dosing Line.lvlib (kept for 20.0) as it was, and as
// LabVIEW 2026 saved it after a description and four folder moves on the LabVIEW route
// (2026-12-05). The same edits through OwnerXmlEdit must give the same BYTES.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

[Collection("StaleInMemoryGuard")]
public sealed class OwnerXmlEditTests : IDisposable
{
    private const string Text = "Größe in °C – driver for a serial voltmeter.\nSecond line & <tag>.";
    private readonly string _dir = Directory.CreateTempSubdirectory("owneredit").FullName;

    public OwnerXmlEditTests()
    {
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));
        OwnerMemoryGuard.ActiveProjectOverride = () => Task.FromResult<string?>(null);
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        OwnerMemoryGuard.ActiveProjectOverride = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", name);

    [Fact]
    public void A_description_and_four_moves_give_LabVIEWs_bytes()
    {
        var text = OwnerXmlEdit.Load(Fixture(@"owner-edit\Dosing Line.lvlib"));
        var c = OwnerXmlEdit.SetDescription(text.Content, Text);
        c = OwnerXmlEdit.MoveToFolder(c, "API", ["Scale Flow.vi"]);
        c = OwnerXmlEdit.MoveToFolder(c, "Format", ["Format Flow.vi"]);
        Assert.Equal(File.ReadAllBytes(Fixture(@"owner-edit\Dosing Line step1 by-labview.lvlib")),
                     OwnerXmlEdit.Bytes(text with { Content = c }));
        c = OwnerXmlEdit.MoveToFolder(c, "Alpha", ["Dosing Main.vi"]);
        c = OwnerXmlEdit.MoveToFolder(c, "API", ["High Flow.vi"]);
        Assert.Equal(File.ReadAllBytes(Fixture(@"owner-edit\Dosing Line by-labview.lvlib")),
                     OwnerXmlEdit.Bytes(text with { Content = c }));
    }

    [Fact]
    public void A_class_description_goes_before_the_icon_and_nothing_else_changes()
    {
        var before = OwnerXmlEdit.Load(Fixture(@"housekeeping\Customer.lvclass")).Content;
        var after = OwnerXmlEdit.SetDescription(before, "One\nTwo");
        var lines = after.Split('\n');
        var at = Array.FindIndex(lines, l => l.StartsWith("\t<Property Name=\"NI.Lib.Description\""));
        Assert.True(at > 0);
        Assert.Equal("Two</Property>", lines[at + 1].TrimEnd('\r'));   // the file's own line ending
        Assert.Equal(before, string.Join('\n', lines.Take(at).Concat(lines.Skip(at + 2))));
        Assert.Equal("One\nTwo", System.Xml.Linq.XDocument.Parse(after).Root!.Elements("Property")
            .First(p => (string?)p.Attribute("Name") == "NI.Lib.Description").Value);
        // a second write replaces it in place
        Assert.Equal(OwnerXmlEdit.SetDescription(before, "Three"), OwnerXmlEdit.SetDescription(after, "Three"));
    }

    [Fact]
    public void A_move_keeps_a_property_definition_and_the_private_data_where_they_are()
    {
        var path = Path.Combine(_dir, "Customer.lvclass");
        File.Copy(Fixture(@"housekeeping\Customer.lvclass"), path);
        var before = OwnerFile.Read(path);
        var after = OwnerXmlEdit.MoveToFolder(OwnerXmlEdit.Load(path).Content, "Accessors", ["Actor Core.vi"]);
        File.WriteAllText(path, after);
        var moved = OwnerFile.Read(path);
        Assert.Equal("Accessors", moved.Item("Actor Core.vi")!.ParentName);
        Assert.Equal(before.Items.Select(i => i.Name).Order(), moved.Items.Select(i => i.Name).Order());
        Assert.Equal("Waiting to Order Dispatcher",
                     moved.Item("Write Waiting to Order Dispatcher.vi")!.ParentName);
        // the private data control is still the first item after the parent libraries
        var items = System.Xml.Linq.XDocument.Parse(after).Root!.Elements("Item").ToList();
        Assert.Equal("Class Private Data", (string?)items[1].Attribute("Type"));
    }

    [Fact]
    public async Task The_tools_write_the_file_when_LabVIEW_holds_nothing()
    {
        var lib = Path.Combine(_dir, "Dosing Line.lvlib");
        File.Copy(Fixture(@"owner-edit\Dosing Line.lvlib"), lib);
        var d = JsonNode.Parse(await new OwnerDescriptionTools(null!).SetClassDescriptionAsync(lib, Text))!;
        Assert.True(d["ok"]!.GetValue<bool>(), d.ToJsonString());
        Assert.Equal("file", d["route"]!.GetValue<string>());
        var m = JsonNode.Parse(await new FolderTools(null!).MoveToFolderAsync(lib, "API", "[\"Scale Flow.vi\"]"))!;
        Assert.True(m["ok"]!.GetValue<bool>(), m.ToJsonString());
        Assert.Equal("file", m["route"]!.GetValue<string>());
        m = JsonNode.Parse(await new FolderTools(null!).MoveToFolderAsync(lib, "Format", "[\"Format Flow.vi\"]"))!;
        Assert.True(m["ok"]!.GetValue<bool>(), m.ToJsonString());
        Assert.True(m["folderCreated"]!.GetValue<bool>());
        Assert.Equal(File.ReadAllBytes(Fixture(@"owner-edit\Dosing Line step1 by-labview.lvlib")), File.ReadAllBytes(lib));
    }

    [Fact]
    public async Task A_forced_file_route_refuses_an_owner_the_active_project_lists()
    {
        var lib = Path.Combine(_dir, "Dosing Line.lvlib");
        File.Copy(Fixture(@"owner-edit\Dosing Line.lvlib"), lib);
        var project = Path.Combine(_dir, "P.lvproj");
        File.WriteAllText(project, """
            <?xml version='1.0' encoding='UTF-8'?>
            <Project Type="Project" LVVersion="20008000">
            	<Item Name="My Computer" Type="My Computer">
            		<Item Name="Dosing Line.lvlib" Type="Library" URL="../Dosing Line.lvlib"/>
            	</Item>
            </Project>
            """);
        OwnerMemoryGuard.ActiveProjectOverride = () => Task.FromResult<string?>(project);
        var before = File.ReadAllBytes(lib);

        var answer = JsonNode.Parse(await new FolderTools(null!).MoveToFolderAsync(
            lib, "API", "[\"Scale Flow.vi\"]", route: "file"))!;

        Assert.Equal("ownerInMemory", answer["errorKind"]!.GetValue<string>());
        Assert.Equal(before, File.ReadAllBytes(lib));
    }

    [Fact]
    public async Task A_forced_file_route_refuses_an_owner_below_an_auto_populating_folder()
    {
        // issue #199: the project holds the library through ONE folder item with a URL and no
        // children; the library sits two folder levels below it
        var libDir = Path.Combine(_dir, "Lib", "Sub", "Deeper");
        Directory.CreateDirectory(libDir);
        var lib = Path.Combine(libDir, "Dosing Line.lvlib");
        File.Copy(Fixture(@"owner-edit\Dosing Line.lvlib"), lib);
        var project = Path.Combine(_dir, "P.lvproj");
        File.WriteAllText(project, """
            <?xml version='1.0' encoding='UTF-8'?>
            <Project Type="Project" LVVersion="20008000">
            	<Item Name="My Computer" Type="My Computer">
            		<Item Name="Lib" Type="Folder" URL="../Lib">
            			<Property Name="NI.DISK" Type="Bool">true</Property>
            		</Item>
            	</Item>
            </Project>
            """);
        OwnerMemoryGuard.ActiveProjectOverride = () => Task.FromResult<string?>(project);
        var before = File.ReadAllBytes(lib);

        var answer = JsonNode.Parse(await new OwnerDescriptionTools(null!).SetClassDescriptionAsync(
            lib, "x", route: "file"))!;

        Assert.Equal("ownerInMemory", answer["errorKind"]!.GetValue<string>());
        Assert.Equal(before, File.ReadAllBytes(lib));
    }

    [Fact]
    public void A_virtual_folder_or_a_sibling_folder_does_not_hold_the_owner()
    {
        var lib = Path.Combine(_dir, "Lib", "R.lvlib");
        var project = Path.Combine(_dir, "P.lvproj");
        File.WriteAllText(project, """
            <?xml version='1.0' encoding='UTF-8'?>
            <Project Type="Project" LVVersion="20008000">
            	<Item Name="My Computer" Type="My Computer">
            		<Item Name="Lib" Type="Folder"/>
            		<Item Name="Libs" Type="Folder" URL="../Libs">
            			<Property Name="NI.DISK" Type="Bool">true</Property>
            		</Item>
            	</Item>
            </Project>
            """);

        Assert.False(OwnerMemoryGuard.Lists(project, lib));
    }

    [Fact]
    public async Task A_member_VI_in_memory_holds_the_owner()
    {
        var lib = Path.Combine(_dir, "Dosing Line.lvlib");
        File.Copy(Fixture(@"owner-edit\Dosing Line.lvlib"), lib);
        var member = Path.GetFullPath(Path.Combine(lib, @"..\SubVIs\Scale Flow.vi"));
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase) { [member] = ("main", false) });

        var answer = JsonNode.Parse(await new OwnerDescriptionTools(null!).SetClassDescriptionAsync(
            lib, "x", route: "file"))!;

        Assert.Equal("ownerInMemory", answer["errorKind"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_unknown_route_is_refused()
    {
        var answer = JsonNode.Parse(await new FolderTools(null!).MoveToFolderAsync(
            Fixture(@"owner-edit\Dosing Line.lvlib"), "API", "[\"Scale Flow.vi\"]", route: "disk"))!;
        Assert.Equal("badArguments", answer["errorKind"]!.GetValue<string>());
    }
}
