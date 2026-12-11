// AddToClassFileRouteTests.cs - lvai_add_to_class's FILE route (2026-12-06): existing files put into
// a class with no LabVIEW. The reference is LabVIEW 2026's own route on the same files that day
// (Fixtures/add-to-class: `before` as composed, `labview` as LabVIEW's add and caller save left
// them): the owner each file names, the qualified names and library paths of the link records that
// point at an added file, and the labels of every typedef of an added .ctl must be what LabVIEW
// wrote, and so must each added file's VILB link to the class (compared since 2026-12-07, issue
// #184). Not compared: a member VI's link to the private data control, which LabVIEW adds on any
// save, the order of link records, type-table numbering.
// SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class AddToClassFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "addcls-" + Guid.NewGuid().ToString("n")[..8]);

    public AddToClassFileRouteTests()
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
        Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "add-to-class", .. parts]);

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

    /// <summary>What membership changes in a file: its owner, the names its links to the added files
    /// carry, and its typedef labels - as sorted, de-duplicated lines.</summary>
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
        var classPath = Path.Combine(root, "Pump", "Pump.lvclass");
        var mode = Path.Combine(root, "Mode.ctl");
        var helper = Path.Combine(root, "Helper.vi");
        var use = Path.Combine(root, "Use.vi");
        var versions = new[] { mode, helper, use }.Select(SaveVersions.Of).ToList();

        // no callerPaths: the offline scan finds Use.vi, and the file route rewrites it
        var answer = JsonNode.Parse(await new ClassMembershipTools(null!).AddToClassAsync(
            classPath, new JsonArray(mode, helper).ToJsonString(), Path.Combine(root, "P.lvproj"), folder: "Types"))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal([use], answer["callersRewritten"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(2, answer["projectEntriesDropped"]!.AsArray().Count);
        Assert.Equal(versions, new[] { mode, helper, use }.Select(SaveVersions.Of));
        foreach (var name in new[] { "Mode.ctl", "Helper.vi", "Use.vi" })
            Assert.Equal(await MembershipFacts(Fixture("labview", name)), await MembershipFacts(Path.Combine(root, name)));

        var owner = OwnerFile.Read(classPath);
        Assert.Equal(["Types"], owner.ItemAt(mode)!.Folders);
        Assert.Equal(["Types"], owner.ItemAt(helper)!.Folders);
        var project = await File.ReadAllTextAsync(Path.Combine(root, "P.lvproj"));
        Assert.DoesNotContain("Mode.ctl", project);
        Assert.Contains("Use.vi", project);
    }

    /// <summary>
    /// A class inside a library: the added VI's LIBN names the WHOLE chain, as LabVIEW wrote it into
    /// a member it saved (labview/Total.vi). Fixtures/add-to-nested-class is the real artefact of
    /// 2026-12-07 (Accept2: Rack.lvclass in Lab.lvlib, Rack Helper.vi before the add); the route
    /// wrote LIBN `Rack.lvclass` alone there, and the class and every caller broke "Missing subVI"
    /// while the answer said verified.
    /// </summary>
    [Fact]
    public async Task A_class_inside_a_library_gets_the_whole_owner_chain()
    {
        if (!Ready()) return;
        var root = Path.Combine(_dir, "n");
        var nested = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "add-to-nested-class");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(nested, "before"), "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(root, Path.GetRelativePath(Path.Combine(nested, "before"), file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        var classPath = Path.Combine(root, "Classes", "Rack", "Rack.lvclass");
        var helper = Path.Combine(root, "Classes", "Rack", "Rack Helper.vi");
        Assert.Equal(["Lab.lvlib", "Rack.lvclass"], OwnerMembershipFileRoute.OwnerChain(classPath));

        var answer = JsonNode.Parse(await new ClassMembershipTools(null!).AddToClassAsync(
            classPath, new JsonArray(helper).ToJsonString(), Path.Combine(root, "P.lvproj")))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal(ViFile.Owners(Path.Combine(nested, "labview", "Total.vi")), ViFile.Owners(helper));
        Assert.Equal(["Lab.lvlib", "Rack.lvclass"], ViFile.Owners(helper));
        // G5 (FixDemo, 2026-12-07): the project lists the LIBRARY, not the class, and the helper
        // loose; its own entry goes as when the project lists the class itself
        Assert.Equal([helper], answer["projectEntriesDropped"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.DoesNotContain("Rack Helper.vi", File.ReadAllText(Path.Combine(root, "P.lvproj")));
    }

    [Fact]
    public void The_owner_chain_of_a_loose_owner_is_the_owner_alone()
    {
        var path = Path.Combine(_dir, "Loose.lvclass");
        File.WriteAllText(path, "<?xml version='1.0'?><LVClass LVVersion=\"21008000\"/>");
        Assert.Equal(["Loose.lvclass"], OwnerMembershipFileRoute.OwnerChain(path));
    }

    [Fact]
    public async Task An_unknown_route_is_refused_before_anything_is_read()
    {
        var answer = JsonNode.Parse(await new ClassMembershipTools(null!).AddToClassAsync(
            @"C:\nowhere\X.lvclass", "[]", @"C:\nowhere\P.lvproj", route: "files"))!;
        Assert.Equal("badArguments", answer["errorKind"]!.GetValue<string>());
    }

    [Fact]
    public void AddItems_lists_bare_items_in_name_order_and_moves_them_into_a_folder()
    {
        const string cls = "<?xml version='1.0' encoding='UTF-8'?>\r\n<LVClass LVVersion=\"26008000\">\r\n" +
                           "\t<Item Name=\"Pump.ctl\" Type=\"Class Private Data\" URL=\"Pump.ctl\"/>\r\n" +
                           "\t<Item Name=\"Zeta.vi\" Type=\"VI\" URL=\"../Zeta.vi\"/>\r\n</LVClass>";
        var root = OwnerXmlEdit.AddItems(cls, [("Mode.ctl", "../../Mode.ctl"), ("Alpha.vi", "../Alpha.vi")], null);
        Assert.Contains("\t<Item Name=\"Alpha.vi\" Type=\"VI\" URL=\"../Alpha.vi\"/>\r\n" +
                        "\t<Item Name=\"Mode.ctl\" Type=\"VI\" URL=\"../../Mode.ctl\"/>\r\n" +
                        "\t<Item Name=\"Zeta.vi\"", root);
        Assert.StartsWith("<?xml", root);
        Assert.Contains("Pump.ctl\" Type=\"Class Private Data\" URL=\"Pump.ctl\"/>\r\n\t<Item Name=\"Alpha.vi\"", root);

        var folder = OwnerXmlEdit.AddItems(cls, [("Mode.ctl", "../../Mode.ctl")], "Types");
        Assert.Contains("\t<Item Name=\"Types\" Type=\"Folder\">\r\n\t\t<Item Name=\"Mode.ctl\" Type=\"VI\" URL=\"../../Mode.ctl\"/>\r\n\t</Item>", folder);
        Assert.Throws<FormatException>(() => OwnerXmlEdit.AddItems(cls, [("Zeta.vi", "../Zeta.vi")], null));
    }

    [Fact]
    public void Project_entries_go_only_where_the_project_lists_the_class()
    {
        var root = Path.Combine(_dir, "proj");
        Directory.CreateDirectory(Path.Combine(root, "C"));
        var project = Path.Combine(root, "P.lvproj");
        var lines = "<?xml version='1.0' encoding='UTF-8'?>\r\n<Project Type=\"Project\" LVVersion=\"26008000\">\r\n" +
                    "\t<Item Name=\"My Computer\" Type=\"My Computer\">\r\n" +
                    "\t\t<Item Name=\"C.lvclass\" Type=\"LVClass\" URL=\"../C/C.lvclass\"/>\r\n" +
                    "\t\t<Item Name=\"A.vi\" Type=\"VI\" URL=\"../A.vi\"/>\r\n" +
                    "\t\t<Item Name=\"B.vi\" Type=\"VI\" URL=\"../B.vi\"/>\r\n\t</Item>\r\n</Project>";
        File.WriteAllText(project, lines);
        var a = Path.Combine(root, "A.vi");

        Assert.Empty(OwnerMembershipFileRoute.DropProjectEntries(project, Path.Combine(root, "Other.lvclass"), [a]));
        Assert.Equal([a], OwnerMembershipFileRoute.DropProjectEntries(project, Path.Combine(root, "C", "C.lvclass"), [a]));
        var after = File.ReadAllText(project);
        Assert.DoesNotContain("A.vi", after);
        Assert.Contains("\t\t<Item Name=\"B.vi\" Type=\"VI\" URL=\"../B.vi\"/>\r\n", after);
    }

    [Fact]
    public void Project_entries_go_where_the_project_lists_a_library_that_holds_the_class()
    {
        var root = Path.Combine(_dir, "projlib");
        Directory.CreateDirectory(Path.Combine(root, "C"));
        File.WriteAllText(Path.Combine(root, "L.lvlib"), "<?xml version='1.0'?><Library LVVersion=\"21008000\"/>");
        File.WriteAllText(Path.Combine(root, "C", "C.lvclass"),
            "<?xml version='1.0'?><LVClass LVVersion=\"21008000\">" +
            "<Property Name=\"NI.Lib.ContainingLib\" Type=\"Str\">L.lvlib</Property>" +
            "<Property Name=\"NI.Lib.ContainingLibPath\" Type=\"Str\">../../L.lvlib</Property></LVClass>");
        File.WriteAllText(Path.Combine(root, "Loose.lvclass"), "<?xml version='1.0'?><LVClass LVVersion=\"21008000\"/>");
        var project = Path.Combine(root, "P.lvproj");
        File.WriteAllText(project, "<?xml version='1.0' encoding='UTF-8'?>\r\n<Project Type=\"Project\" LVVersion=\"21008000\">\r\n" +
                                   "\t<Item Name=\"My Computer\" Type=\"My Computer\">\r\n" +
                                   "\t\t<Item Name=\"L.lvlib\" Type=\"Library\" URL=\"../L.lvlib\"/>\r\n" +
                                   "\t\t<Item Name=\"A.vi\" Type=\"VI\" URL=\"../A.vi\"/>\r\n\t</Item>\r\n</Project>");
        var a = Path.Combine(root, "A.vi");

        Assert.Equal([Path.Combine(root, "L.lvlib"), Path.Combine(root, "C", "C.lvclass")],
            OwnerMembershipFileRoute.OwnerChainPaths(Path.Combine(root, "C", "C.lvclass")));
        Assert.Empty(OwnerMembershipFileRoute.DropProjectEntries(project, Path.Combine(root, "Loose.lvclass"), [a]));
        Assert.Equal([a], OwnerMembershipFileRoute.DropProjectEntries(project, Path.Combine(root, "C", "C.lvclass"), [a]));
        Assert.DoesNotContain("A.vi", File.ReadAllText(project));
    }

    /// <summary>
    /// The real `.lvproj` of the ATM P/C OO run 3 (2026-12-11) as it was before
    /// `lvai_add_to_library scope=private` took its last two SubVIs on this route: LabVIEW's route
    /// had taken the other 7. The drop left `SubVIs` as an empty open/close pair. A folder that
    /// was empty before (`Keep`, added here) is the user's and must stay.
    /// </summary>
    [Fact]
    public void A_project_folder_this_drop_empties_goes_with_its_entries()
    {
        var root = Path.Combine(_dir, "atm3");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "ATM.lvlib"), "<?xml version='1.0'?><Library LVVersion=\"26008000\"/>");
        var project = Path.Combine(root, "ATM PC OO 3.lvproj");
        const string tests = "\t\t<Item Name=\"Tests\" Type=\"Folder\">\r\n" +
                             "\t\t\t<Item Name=\"Run ATM Tests.vi\" Type=\"VI\" URL=\"../Tests/Run ATM Tests.vi\"/>\r\n" +
                             "\t\t\t<Item Name=\"Write Accounts Fixture.vi\" Type=\"VI\" URL=\"../Tests/Write Accounts Fixture.vi\"/>\r\n" +
                             "\t\t</Item>\r\n";
        const string keep = "\t\t<Item Name=\"Keep\" Type=\"Folder\">\r\n\t\t</Item>\r\n";
        File.WriteAllText(project, "﻿<?xml version='1.0' encoding='UTF-8'?>\r\n<Project Type=\"Project\" LVVersion=\"26008000\">\r\n" +
                                   "\t<Item Name=\"My Computer\" Type=\"My Computer\">\r\n" +
                                   "\t\t<Property Name=\"specify.custom.address\" Type=\"Bool\">false</Property>\r\n" +
                                   "\t\t<Item Name=\"SubVIs\" Type=\"Folder\">\r\n" +
                                   "\t\t\t<Item Name=\"Pressed Button Index.vi\" Type=\"VI\" URL=\"../SubVIs/Main/Pressed Button Index.vi\"/>\r\n" +
                                   "\t\t\t<Item Name=\"Set Controls Disabled.vi\" Type=\"VI\" URL=\"../SubVIs/UI/Set Controls Disabled.vi\"/>\r\n" +
                                   "\t\t</Item>\r\n" + tests + keep +
                                   "\t\t<Item Name=\"Accounts.txt\" Type=\"Document\" URL=\"../Accounts.txt\"/>\r\n" +
                                   "\t\t<Item Name=\"ATM.lvlib\" Type=\"Library\" URL=\"../ATM.lvlib\"/>\r\n" +
                                   "\t\t<Item Name=\"Automatic Teller Machine (ATM).vi\" Type=\"VI\" URL=\"../Automatic Teller Machine (ATM).vi\"/>\r\n" +
                                   "\t\t<Item Name=\"Dependencies\" Type=\"Dependencies\"/>\r\n" +
                                   "\t\t<Item Name=\"Build Specifications\" Type=\"Build\"/>\r\n" +
                                   "\t</Item>\r\n</Project>\r\n");
        string[] items = [Path.Combine(root, "SubVIs", "Main", "Pressed Button Index.vi"),
                          Path.Combine(root, "SubVIs", "UI", "Set Controls Disabled.vi")];

        var folders = new List<string>();
        Assert.Equal(items, OwnerMembershipFileRoute.DropProjectEntries(project, Path.Combine(root, "ATM.lvlib"), items, folders));

        Assert.Equal(["SubVIs"], folders);
        var after = File.ReadAllText(project);
        Assert.DoesNotContain("SubVIs", after);
        Assert.Contains("<Property Name=\"specify.custom.address\" Type=\"Bool\">false</Property>\r\n" + tests + keep, after);
        Assert.StartsWith("﻿<?xml", after);
        Assert.NotNull(XDocument.Parse(after.TrimStart('﻿')).Root);
    }
}
