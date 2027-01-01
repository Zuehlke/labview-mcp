// ClassFieldEditToolsTests.cs - lvai_remove_class_field's FILE route against LabVIEW 2026's own
// delete of the same field (Fixtures/remove-class-field, measured 2026-12-15), the refusals of the
// remove and rename tools that need no LabVIEW, and the text edits both share. The file-route test
// SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class ClassFieldEditToolsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rmfld-" + Guid.NewGuid().ToString("n")[..8]);

    public ClassFieldEditToolsTests()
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

    private static string Fixtures => Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "remove-class-field");
    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    /// <summary>A copy of the fixture project; answers the .lvclass and the .lvproj.</summary>
    private (string Class, string Project) Copy()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Pump"));
        foreach (var f in Directory.GetFiles(Path.Combine(Fixtures, "Pump")))
            File.Copy(f, Path.Combine(_dir, "Pump", Path.GetFileName(f)));
        File.Copy(Path.Combine(Fixtures, "RemoveField.lvproj"), Path.Combine(_dir, "RemoveField.lvproj"));
        return (Path.Combine(_dir, "Pump", "Pump.lvclass"), Path.Combine(_dir, "RemoveField.lvproj"));
    }

    private static byte[] History(string text) => LvClass.DecodeProperty(ClassGeneology.Property.Match(text).Groups[2].Value);
    private static byte[] Control(string text) => LvClass.Unwrap(ClassGeneology.PrivateData.Match(text).Groups[2].Value);

    [Fact]
    public async Task The_file_route_writes_what_LabVIEWs_delete_saves_and_takes_the_accessors()
    {
        if (!Ready()) return;
        var (lvclass, project) = Copy();

        var answer = JsonNode.Parse(await new ClassFieldEditTools().RemoveClassFieldAsync(
            lvclass, fields: "Gain", projectPath: project))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        var ours = File.ReadAllText(lvclass);
        var labview = File.ReadAllText(Path.Combine(Fixtures, "Pump-deleted-by-labview.lvclass"));
        Assert.Equal(ClassGeneology.LibVersion.Match(labview).Groups[2].Value, ClassGeneology.LibVersion.Match(ours).Groups[2].Value);
        Assert.Equal(ClassGeneology.EntryTypes(Control(labview), "Pump.lvclass").Labels,
                     ClassGeneology.EntryTypes(Control(ours), "Pump.lvclass").Labels);

        // the history: LabVIEW's, but for the four Flag1 bytes of the new entry's TypeDef
        var written = History(ours);
        var expected = History(labview);
        Assert.Equal(expected.Length, written.Length);
        var differing = Enumerable.Range(0, written.Length).Where(i => written[i] != expected[i]).ToList();
        Assert.True(differing.Count <= 4 && (differing.Count == 0 || differing[^1] - differing[0] < 4),
            "the histories differ beyond Flag1 at " + string.Join(",", differing));

        ClassStamp.AssertNotApplied(lvclass);

        // the accessors: items, Property Definition and files gone; the others stay
        var items = XDocument.Parse(ours).Descendants("Item").Select(i => (string?)i.Attribute("Name")).ToList();
        Assert.DoesNotContain("Read Gain.vi", items);
        Assert.DoesNotContain("Write Gain.vi", items);
        Assert.DoesNotContain("Gain", items);
        Assert.Contains("Read Rate.vi", items);
        Assert.Contains("Rate", items);
        Assert.False(File.Exists(Path.Combine(_dir, "Pump", "Read Gain.vi")));
        Assert.True(File.Exists(Path.Combine(_dir, "Pump", "Read Rate.vi")));
    }

    [Fact]
    public async Task A_field_its_kept_accessors_still_use_is_refused_and_nothing_is_written()
    {
        if (!Ready()) return;
        var (lvclass, project) = Copy();
        var before = File.ReadAllBytes(lvclass);

        var answer = JsonNode.Parse(await new ClassFieldEditTools().RemoveClassFieldAsync(
            lvclass, fields: "Gain", projectPath: project, removeAccessors: false))!;

        Assert.Equal("fieldInUse", answer["errorKind"]?.GetValue<string>());
        var members = answer["detail"]!["members"]!.AsObject().Select(kv => Path.GetFileName(kv.Key)).Order().ToList();
        Assert.Equal(["Read Gain.vi", "Write Gain.vi"], members);
        Assert.Equal(before, File.ReadAllBytes(lvclass));
    }

    /// <summary>A copy of the dynamic-dispatch caller fixture: Motor.lvclass, its accessors and
    /// ModeCaller.vi outside the class calling Read Mode.vi (README there).</summary>
    private (string Class, string Project) CopyDynCaller()
    {
        var source = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "remove-class-field-dyncaller");
        foreach (var f in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_dir, Path.GetRelativePath(source, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        return (Path.Combine(_dir, "Motor", "Motor.lvclass"), Path.Combine(_dir, "DynCaller.lvproj"));
    }

    [Fact]
    public void A_dynamic_dispatch_call_of_an_accessor_is_found_through_its_class_link()
    {
        var (lvclass, project) = CopyDynCaller();
        var accessors = new[] { "Read Mode.vi", "Write Mode.vi" }.Select(n => Path.Combine(_dir, "Motor", n)).ToList();

        // the failure as measured: by path alone the caller is invisible
        Assert.Empty(ClassFieldEditTools.AccessorCallers(project, accessors));

        var blocking = ClassFieldEditTools.AccessorCallers(project, accessors, lvclass);
        var callers = blocking[accessors[0]]!.AsArray().Select(c => Path.GetFileName(c!.GetValue<string>())).ToList();
        Assert.Equal(["ModeCaller.vi"], callers);
        Assert.Null(blocking[accessors[1]]);                 // nothing calls Write Mode.vi
    }

    [Fact]
    public async Task A_class_inside_a_library_is_removed_by_the_file_route()
    {
        // PCTests, 2026-12-15: Message.lvclass in PC Framework.lvlib went to LabVIEW's route
        // (notPrivateData, then geneologyUnread on its earlier-names tail)
        if (!Ready()) return;
        var source = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "remove-class-field-inlib");
        foreach (var f in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_dir, Path.GetRelativePath(source, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        var lvclass = Path.Combine(_dir, "Message", "Message.lvclass");
        var answer = JsonNode.Parse(await new ClassFieldEditTools().RemoveClassFieldAsync(
            lvclass, fields: "Tag", projectPath: Path.Combine(_dir, "InLib.lvproj"), route: "file"))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        var text = File.ReadAllText(lvclass);
        Assert.Equal(["Command", "Amount", "Priority"], ClassGeneology.EntryTypes(Control(text), "Message.lvclass").Labels);
        Assert.Contains("PC Framework.lvlib", text);
    }

    [Fact]
    public async Task A_field_whose_accessor_a_VI_calls_by_dynamic_dispatch_is_not_removed()
    {
        if (!Ready()) return;
        var (lvclass, project) = CopyDynCaller();
        var before = File.ReadAllBytes(lvclass);

        var answer = JsonNode.Parse(await new ClassFieldEditTools().RemoveClassFieldAsync(
            lvclass, fields: "Mode", projectPath: project))!;

        Assert.Equal("hasCallers", answer["errorKind"]?.GetValue<string>());
        Assert.Contains("ModeCaller.vi", answer.ToJsonString());
        Assert.Equal(before, File.ReadAllBytes(lvclass));
        Assert.True(File.Exists(Path.Combine(_dir, "Motor", "Read Mode.vi")));
    }

    [Fact]
    public async Task Unknown_and_taken_names_are_refused_by_the_rename()
    {
        var (lvclass, project) = Copy();
        var tools = new ClassFieldEditTools();

        var unknown = JsonNode.Parse(await tools.RenameClassFieldAsync(lvclass, "Nope", "Other", project))!;
        Assert.Equal("fieldNotFound", unknown["errorKind"]?.GetValue<string>());
        var taken = JsonNode.Parse(await tools.RenameClassFieldAsync(lvclass, "Gain", "rate", project))!;
        Assert.Equal("fieldAlreadyPresent", taken["errorKind"]?.GetValue<string>());
        var dotted = JsonNode.Parse(await tools.RenameClassFieldAsync(lvclass, "Gain", "a.b", project))!;
        Assert.Equal("badArguments", dotted["errorKind"]?.GetValue<string>());

        // Read Gain.vi would become Read Rate.vi, which exists: refused by name
        File.Copy(Path.Combine(_dir, "Pump", "Read Rate.vi"), Path.Combine(_dir, "Pump", "Read Flow.vi"));
        var collision = JsonNode.Parse(await tools.RenameClassFieldAsync(lvclass, "Gain", "Flow", project))!;
        Assert.Equal("accessorNameTaken", collision["errorKind"]?.GetValue<string>());
    }

    [Fact]
    public void The_accessors_of_a_field_are_its_Property_Definition_and_the_wizards_names()
    {
        var owner = OwnerFile.Read(Path.Combine(Fixtures, "Pump", "Pump.lvclass"));
        Assert.Equal(["Read Gain.vi", "Write Gain.vi"],
            ClassFieldEditTools.AccessorsOf(owner, "Gain").Select(Path.GetFileName).Order().ToList());
        var renames = ClassFieldEditTools.AccessorRenames(owner, "Gain", "Flow");
        Assert.Equal(["Read Flow.vi", "Write Flow.vi"], renames.Select(r => Path.GetFileName(r.To)).Order().ToList());
    }

    [Fact]
    public void Removing_member_items_takes_an_emptied_Property_Definition_and_keeps_the_rest_byte_for_byte()
    {
        var path = Path.Combine(Fixtures, "Pump", "Pump.lvclass");
        var text = LvTextFile.Read(path).Text;
        var gain = new[] { "Read Gain.vi", "Write Gain.vi" }.Select(n => Path.Combine(Fixtures, "Pump", n)).ToList();

        var (edited, removed, definitions) = ClassFieldEditTools.RemoveMemberItems(text, path, gain);

        Assert.Equal(["Read Gain.vi", "Write Gain.vi"], removed);
        Assert.Equal(["Gain"], definitions);
        var after = XDocument.Parse(edited);
        Assert.Equal(XDocument.Parse(text).Descendants("Item").Count() - 3, after.Descendants("Item").Count());
        // everything outside the removed block is unchanged
        var start = text.IndexOf("<Item Name=\"Gain\" Type=\"Property Definition\">", StringComparison.Ordinal);
        Assert.StartsWith(text[..text.LastIndexOf('\n', start)], edited);

        // only one of two accessors leaving keeps the definition
        var (_, _, kept) = ClassFieldEditTools.RemoveMemberItems(text, path, [gain[0]]);
        Assert.Empty(kept);
    }

    [Fact]
    public void Renaming_a_Property_Definition_renames_its_name_long_name_and_short_name_only()
    {
        var text = File.ReadAllText(Path.Combine(Fixtures, "Pump", "Pump.lvclass"));
        var edited = ClassFieldEditTools.RenamePropertyDefinition(text, "Gain", "Flow");
        var definition = XDocument.Parse(edited).Descendants("Item")
            .Single(i => (string?)i.Attribute("Type") == "Property Definition" && (string?)i.Attribute("Name") == "Flow");
        Assert.All(definition.Elements("Property").Where(p => ((string?)p.Attribute("Name"))!.EndsWith("Name")),
            p => Assert.Equal("Flow", p.Value));
        Assert.Contains("Read Gain.vi", edited);
        Assert.Equal(text.Length + 3 * ("Flow".Length - "Gain".Length), edited.Length);
    }

    [Fact]
    public void The_fields_an_export_bundles_and_unbundles_are_read_as_top_level_names()
    {
        var export = XDocument.Parse("""
            <VI _name="x.vi" description="">
              <Node _name="Unbundle By Name" fields="Rate,Config.Gain" uid="1" uid_parent="root"/>
              <Node _name="Bundle By Name" fields="A\3Ab" uid="2" uid_parent="root"/>
              <Node _name="Add" uid="3" uid_parent="root"/>
            </VI>
            """);
        Assert.Equal(["A:b", "Config", "Rate"], ClassFieldEditTools.FieldsNamed(export).Order().ToList());
    }

    [Fact]
    public async Task Classes_leave_a_library_in_a_call_of_their_own()
    {
        var before = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "remove-from-library", "before");
        var library = Path.Combine(before, "Lib", "Lib.lvlib");
        var vi = Path.Combine(Fixtures, "Pump", "Read Rate.vi");
        var answer = JsonNode.Parse(await new LibraryTools().RemoveFromLibraryAsync(library,
            Path.Combine(Fixtures, "Pump", "Pump.lvclass") + "\n" + vi, Path.Combine(before, "P.lvproj")))!;
        Assert.Equal("badArguments", answer["errorKind"]?.GetValue<string>());
        Assert.Contains("call of their own", answer["error"]!.GetValue<string>());
    }

    /// <summary>
    /// A typedef holding the changed one is a caller too: the VI helper answers 1035 for every .ctl,
    /// so its line must not decide, and a caller not saved carries its reason (2026-12-25).
    /// </summary>
    [Fact]
    public void Resave_callers_judges_a_ctl_by_its_own_save_and_names_each_reason()
    {
        string[] callers = [@"C:\p\Job.ctl", @"C:\p\Bad.ctl", @"C:\p\Use.vi", @"C:\p\Locked.vi", @"C:\p\Gone.vi"];
        var lines = ClassMembershipTools.ParseLines([
            "0\t0\t0\t0\t1035\t\tJob.ctl", "0\t0\t0\t1\t0\tC:\\p\\USE.vi\tUse.vi", "0\t0\t0\t1\t8\tC:\\p\\Locked.vi\tLocked.vi"]);
        var (saved, notSaved) = ResaveCallersTools.Verdict(callers, lines,
            new Dictionary<string, int> { [callers[0]] = 0, [callers[1]] = 7 }, null);

        Assert.Equal([callers[0], callers[2]], saved);
        Assert.Equal([7, 8, null], notSaved.Select(n => (int?)n!["errorCode"]));
        Assert.All(notSaved, n => Assert.False(string.IsNullOrEmpty((string?)n!["reason"])));
    }

    [Fact]
    public async Task Resave_callers_refuses_a_file_it_cannot_take_and_answers_nothing_to_do_without_callers()
    {
        var (lvclass, project) = Copy();
        var tools = new ResaveCallersTools();
        var wrong = JsonNode.Parse(await tools.ResaveCallersAsync(lvclass, project))!;
        Assert.Equal("badArguments", wrong["errorKind"]?.GetValue<string>());

        // nothing the project lists links Read Gain.vi: answered from the files, LabVIEW untouched
        var none = JsonNode.Parse(await tools.ResaveCallersAsync(Path.Combine(_dir, "Pump", "Read Gain.vi"), project))!;
        Assert.True(none["ok"]!.GetValue<bool>(), none.ToJsonString());
        Assert.Empty(none["callersSaved"]!.AsArray());
    }
}
