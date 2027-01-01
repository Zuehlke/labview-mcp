// NewClassFileTests.cs - the file route of lvai_create_class, lvai_create_interface and the class
// side of lvai_create_accessors (2026-12-24). The reference is LabVIEW's own: classes and interfaces
// its project providers made that day (Fixtures/new-class), and the same classes after its accessor
// wizard ran (Fixtures/new-class/accessors). docs/lvclass-creation.md §11.
using System.Text;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

[Collection("StaleInMemoryGuard")]
public sealed class NewClassFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "newclass-" + Guid.NewGuid().ToString("n")[..8]);

    public NewClassFileTests()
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
        Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "new-class", .. parts]);

    private static string Class(string name) => Fixture(name, name + ".lvclass");

    /// <summary>A class exactly as it is on disk, without the BOM.</summary>
    private static string Raw(string path) => Encoding.UTF8.GetString(File.ReadAllBytes(path)).TrimStart('\uFEFF');

    private static string IconText(string path) =>
        System.Xml.Linq.XDocument.Load(path).Root!.Elements("Property")
            .Single(p => (string?)p.Attribute("Name") == OwnerXmlEdit.IconProperty).Value;

    private static byte[] Control(string text) => LvClass.Unwrap(ClassGeneology.PrivateData.Match(text).Groups[2].Value);
    private static byte[] History(string text) => LvClass.DecodeProperty(ClassGeneology.Property.Match(text).Groups[2].Value);

    private static NewClassFile.Parent Parent(string name, bool isInterface) =>
        new($"{name}.lvclass", $"../../{name}/{name}.lvclass", isInterface);

    /// <summary>Class, its fields as (type, default), its parents as (name, interface?).</summary>
    public static TheoryData<string, string[], string[], string[]> Classes => new()
    {
        { "Empty", [], [], [] },
        { "Stat", ["string", "double"], [], [] },
        { "Child", ["int32"], ["Prop"], [] },
        { "Impl", ["int32"], ["Prop"], ["Lever"] },
        { "Prop", ["string", "double"], [], [] },
        { "Wide", ["string", "double=1.5", "int32=3", "bool", "path", "timestamp", "single", "uint8",
                   "uint16{Off,Slow,Fast}=2", "cluster{string.Id,double.Balance}=[,0]"], [], [] },
        // typedefs in typedefs and arrays in them; Row.ctl is used three times and its history entries once
        { "Ref", ["double=1.5", "cluster{string.Name,uint16{Off,Slow,Fast}.Kind,array{string}.Tags}", "uint16{Off,Slow,Fast}",
                  "cluster{cluster{string.Name,uint16{Off,Slow,Fast}.Kind,array{string}.Tags}.First,cluster{string.Name,uint16{Off,Slow,Fast}.Kind,array{string}.Tags}.Second,array.2{double}.Grid}",
                  "cluster{array{cluster{string.Name,int32.Count}}.Items,bool.Busy}"], [], [] },
    };

    [Theory]
    [MemberData(nameof(Classes))]
    public void A_class_composed_around_LabVIEWs_private_data_is_LabVIEWs_file(
        string name, string[] fields, string[] parentClass, string[] interfaces)
    {
        var labview = Raw(Class(name));
        var control = Control(labview);
        byte[] defaults = [.. fields.SelectMany(f => NewClassFile.Flatten(f.Split('=')[0], f.Contains('=') ? f.Split('=')[1] : null))];
        var ours = NewClassFile.Compose(name, "26008000", "26008000", IconText(Class(name)), control, fields.Length > 0, defaults,
            [.. parentClass.Select(p => Parent(p, false)), .. interfaces.Select(i => Parent(i, true))]);

        Assert.Equal(Convert.ToHexString(History(labview)), Convert.ToHexString(History(ours)));
        Assert.Equal(labview, ours);
    }

    [Theory]
    [InlineData("Lever")]
    [InlineData("Turn", "Lever")]
    public void An_interface_is_LabVIEWs_file(string name, params string[] parents)
    {
        var ours = NewClassFile.Compose(name, "26008000", "26008000", IconText(Class(name)), null, false, [],
                                        [.. parents.Select(p => Parent(p, true))]);
        Assert.Equal(Raw(Class(name)), ours);
    }

    [Fact]
    public void A_class_for_an_older_LabVIEW_carries_no_source_version()
    {
        var control = Control(Raw(Class("Empty")));
        var ours = NewClassFile.Compose("Empty", "20008000", "26008000", IconText(Class("Empty")), control, false, [], []);
        Assert.Contains("LVVersion=\"20008000\"", ours);
        Assert.DoesNotContain("NI.Lib.SourceVersion", ours);
    }

    [Theory]
    [InlineData("array.x{double}", "", "fieldType")]
    [InlineData("array{double}", "[1,2]", "fieldDefault")]
    [InlineData("cluster{string.Id,double.Balance}", "[1]", "fieldDefault")]
    [InlineData("cluster{string.Id,double.Balance}", "x", "fieldDefault")]
    public void A_default_the_history_cannot_carry_is_refused(string type, string value, string kind) =>
        Assert.Equal(kind, Assert.Throws<ClassGeneology.Refused>(() => NewClassFile.Flatten(type, value)).Kind);

    [Theory]
    [InlineData("array{double}", null, 4)]
    [InlineData("array.2{string}", "[]", 8)]
    public void An_empty_array_is_its_lengths(string type, string? value, int bytes) =>
        Assert.Equal(new byte[bytes], NewClassFile.Flatten(type, value));

    [Fact]
    public void An_element_type_ends_at_the_first_dot_outside_its_braces()
    {
        Assert.Equal("cluster{string.Id}", NewClassFile.ElementType("cluster{string.Id}.Entry"));
        Assert.Equal("double", NewClassFile.ElementType("double.A.B"));
        Assert.Equal("array.2{double}", NewClassFile.ElementType("array.2{double}.Grid"));
    }

    // ================================================================== the accessors' entries

    private static IEnumerable<OwnerXmlEdit.Accessor> Accessors(bool dynamic, bool errorTerminals, string[] fields) =>
        from field in fields
        from read in new[] { true, false }
        let name = $"{(read ? "Read" : "Write")} {field}.vi"
        select new OwnerXmlEdit.Accessor(name, "../" + name, field, dynamic ? 0 : 0x1000000,
            AccessorFileRoute.InvokeUsage(dynamic, read, errorTerminals), dynamic ? 1116209664 : 1116209152);

    [Theory]
    [InlineData("Prop", "Prop", true, true, "Properties", true)]
    [InlineData("Stat", "Stat", false, true, null, false)]
    [InlineData("Bare", "Bare", true, false, null, false)]
    public void Accessors_are_listed_as_LabVIEWs_wizard_lists_them(
        string before, string after, bool dynamic, bool errorTerminals, string? folder, bool properties)
    {
        var ours = OwnerXmlEdit.AddAccessors(Raw(Class(before)), [.. Accessors(dynamic, errorTerminals, ["Name", "Gain"])],
                                             folder, properties);
        // two LabVIEW runs made the two files, so their private data and history carry different times
        // (and LabVIEW's second save writes the first one's \r\r\n as two line ends)
        static string NoTimes(string xml) => System.Text.RegularExpressions.Regex.Replace(
            ClassGeneology.PrivateData.Replace(ClassGeneology.Property.Replace(xml, "#"), "#"), "[\r\n]+", "\n");
        Assert.Equal(NoTimes(Raw(Fixture("accessors", after + ".lvclass"))), NoTimes(ours));
    }

    // ================================================================== the tools' own sequence

    private static bool Ready()
    {
        if (PyLabview.Locate() is null || StatusTools.ScriptsDirectory() is null || AixmlComposer.Locate(out _) is null) return false;
        try { return ClassFileRoute.RunningStamp() == "26008000"; }
        catch (LabViewVersionStamp.UnknownVersionException) { return false; }
    }

    private string Copy(string name)
    {
        var target = Path.Combine(_dir, name, name + ".lvclass");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Class(name), target);
        return target;
    }

    [Fact]
    public async Task A_child_class_is_written_with_no_LabVIEW_and_reads_back()
    {
        if (!Ready()) return;
        var parent = Copy("Prop");
        var made = await ClassFileRoute.CreateAsync(new(Path.Combine(_dir, "Kid", "Kid.lvclass"),
            LvClass.ParseFields("string.Label=abc,double.Gain=1.5").ToList(), parent, [], null), 120, CancellationToken.None);
        Assert.True(made.Kind is null, $"{made.Kind}: {made.Detail}");
        var info = LvClass.Read(Path.Combine(_dir, "Kid", "Kid.lvclass"));
        Assert.Equal("1.0.0.2", made.Step!["classVersion"]!.GetValue<string>());
        Assert.Contains("Prop.lvclass", Raw(info.Path));
        ClassStamp.AssertNotApplied(info.Path);     // without it an EXE of LabVIEW 2025 ended at startup (issue #333)
        ClassStamp.AssertInStep(Class("Child"));
        // the reference for the same question is LabVIEW's Child.lvclass: same shape, same property order
        static string Shape(string xml) => string.Join("\n", System.Text.RegularExpressions.Regex
            .Matches(xml, "<(?:Property|Item) Name=\"([^\"]*)\"").Select(m => m.Groups[1].Value));
        Assert.Equal(Shape(Raw(Class("Child"))), Shape(Raw(info.Path)).Replace("Kid.ctl", "Child.ctl"));
    }

    [Fact]
    public async Task What_the_route_does_not_know_is_refused_and_leaves_nothing()
    {
        if (!Ready()) return;
        var lever = Copy("Lever");
        var target = Path.Combine(_dir, "Bad", "Bad.lvclass");
        foreach (var (request, kind) in new (ClassFileRoute.Request, string)[]
                 {
                     (new(target, [], lever, [], null), "parentIsInterface"),
                     (new(target, [new LvClass.Field("variant", "Values")], null, [], null), "fieldDefault"),
                     (new(Path.Combine(_dir, "Bad", "B\u0416d.lvclass"), [], null, [], null), "nameNotCp1252"),
                 })
        {
            var made = await ClassFileRoute.CreateAsync(request, 120, CancellationToken.None);
            Assert.Null(made.Step);
            Assert.Equal(kind, made.Kind);
        }
        Assert.False(Directory.Exists(Path.Combine(_dir, "Bad")) && Directory.GetFiles(Path.Combine(_dir, "Bad")).Length > 0);
    }

    [Fact]
    public async Task Accessors_are_composed_listed_and_never_written_over_a_file()
    {
        if (!Ready()) return;
        var cls = Copy("Prop");
        AccessorFileRoute.Request Ask() => new(cls, true, true, true, true, false, "", 0, null, false);
        var (answer, kind, detail) = await AccessorFileRoute.CreateAsync(Ask(), 180, CancellationToken.None);
        Assert.True(answer is not null, $"{kind}: {detail}");
        var folder = Path.GetDirectoryName(cls)!;
        Assert.Equal(["Read Gain.vi", "Read Name.vi", "Write Gain.vi", "Write Name.vi"],
                     Directory.GetFiles(folder, "*.vi").Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(4, LvClass.Read(cls).Members.Count(m => m.Name.EndsWith(".vi")));

        // a second call finds them listed; the same files unlisted are the caller's
        var bytes = File.ReadAllBytes(cls);
        (answer, _, _) = await AccessorFileRoute.CreateAsync(Ask(), 180, CancellationToken.None);
        Assert.NotNull(answer);
        Assert.Equal(bytes, File.ReadAllBytes(cls));
        File.Copy(Class("Prop"), cls, overwrite: true);
        (answer, _, _) = await AccessorFileRoute.CreateAsync(Ask(), 180, CancellationToken.None);
        Assert.Contains("accessorFileExists", answer);
    }

    /// <summary>
    /// ATM run 45: `ATM Session.lvclass` went to LabVIEW because its typedefs hold a typedef and an array.
    /// Ref.lvclass is LabVIEW's own with the same fields; its history differs from ours in one time.
    /// </summary>
    [Fact]
    public async Task Typedef_fields_that_hold_typedefs_and_arrays_are_written_in_the_file()
    {
        if (!Ready()) return;
        var types = Path.Combine(_dir, "Types");
        Directory.CreateDirectory(types);
        foreach (var ctl in Directory.GetFiles(Path.Combine(Path.GetDirectoryName(Class("Ref"))!, "..", "RefTypes")))
            File.Copy(ctl, Path.Combine(types, Path.GetFileName(ctl)));
        var bound = new System.Text.Json.Nodes.JsonObject();
        foreach (var (field, ctl) in new[] { ("Row", "Row"), ("Mode", "Kind"), ("Pair", "Pair"), ("Rows", "Rows") })
            bound[field] = Path.Combine(types, ctl + ".ctl");
        var answer = await new ClassTools().CreateClassAsync("Ref", Path.Combine(_dir, "Ref"),
            "double.Gain=1.5,typedef.Row,typedef.Mode,typedef.Pair,typedef.Rows", bound.ToJsonString(),
            projectPath: Path.Combine(_dir, "App.lvproj"), route: "file");
        Assert.True(Res.Bool(answer, "ok"), answer);

        var ours = Path.Combine(_dir, "Ref", "Ref.lvclass");
        var (labview, made) = (History(Raw(Class("Ref"))), History(Raw(ours)));
        Assert.Equal(labview.Length, made.Length);
        Assert.InRange(labview.Zip(made).Count(b => b.First != b.Second), 0, 4);
        Assert.Contains("\"typedef\"", await new ClassTools().DescribeClassAsync(ours));

        ClassStamp.AssertNotApplied(ours);

        // every .ctl is a field of its own there: a direct link each
        var links = await LinkFlagsAsync(ours);
        Assert.Equal(["Kind.ctl:0", "Pair.ctl:0", "Row.ctl:0", "Rows.ctl:0"], links);

        // Pair alone: Row.ctl and the Kind.ctl inside it are bound in another typedef only
        answer = await new ClassTools().CreateClassAsync("Two", Path.Combine(_dir, "Two"), "typedef.Pair",
            new System.Text.Json.Nodes.JsonObject { ["Pair"] = Path.Combine(types, "Pair.ctl") }.ToJsonString(),
            projectPath: Path.Combine(_dir, "App.lvproj"), route: "file");
        Assert.True(Res.Bool(answer, "ok"), answer);
        Assert.Equal(["Kind.ctl:2048", "Pair.ctl:0", "Row.ctl:2048"], await LinkFlagsAsync(Path.Combine(_dir, "Two", "Two.lvclass")));
    }

    /// <summary>
    /// ATM run 46: `Display.ctl` with its `Card In?` went to LabVIEW. And route "file" keeps LabVIEW out of
    /// the bind too: a .ctl that is no typedef is refused, with no class and no project entry left behind.
    /// </summary>
    [Fact]
    public async Task A_typedef_with_a_question_mark_is_bound_and_a_refused_bind_leaves_nothing()
    {
        if (!Ready()) return;
        var project = Path.Combine(_dir, "App.lvproj");
        var ctl = Path.Combine(_dir, "Display.ctl");
        Assert.True(Res.Bool(await new TypedefCreateTools().CreateTypedefAsync(
            ctl, "cluster{string.Message,bool.Card In?}", route: "file"), "ok"));
        static string Field(string path) => new System.Text.Json.Nodes.JsonObject { ["Display"] = path }.ToJsonString();
        var answer = await new ClassTools().CreateClassAsync("Good", Path.Combine(_dir, "Good"), "typedef.Display",
            Field(ctl), projectPath: project, route: "file");
        Assert.True(Res.Bool(answer, "ok"), answer);
        Assert.Equal(["Display.ctl:0"], await LinkFlagsAsync(Path.Combine(_dir, "Good", "Good.lvclass")));

        var control = Path.Combine(_dir, "Control.ctl");
        File.Copy(ctl, control);
        var kind = await new CtlKindTools().SetCtlKindAsync(control, "control");
        Assert.True(Res.Bool(kind, "ok"), kind);
        var refused = await new ClassTools().CreateClassAsync("Bad", Path.Combine(_dir, "Bad"), "typedef.Display",
            Field(control), projectPath: project, route: "file");
        Assert.Contains("fileRouteRefused", refused);
        Assert.Contains("sourceIsNotATypedef", refused);
        Assert.False(File.Exists(Path.Combine(_dir, "Bad", "Bad.lvclass")));
        Assert.DoesNotContain("Bad.lvclass", await File.ReadAllTextAsync(project));

        // an overwrite that is refused gives the class back as it was
        var good = Path.Combine(_dir, "Good", "Good.lvclass");
        var was = await File.ReadAllBytesAsync(good);
        Assert.Contains("fileRouteRefused", await new ClassTools().CreateClassAsync("Good", Path.Combine(_dir, "Good"),
            "typedef.Display", Field(control), projectPath: project, overwrite: true, route: "file"));
        Assert.Equal(was, await File.ReadAllBytesAsync(good));
    }

    /// <summary>
    /// Issue #333: an EXE of LabVIEW 2025 ended at startup on a class of the file route. Its private data control was
    /// drawn as a panel's ordinary cluster and listed types nothing used. Prop.lvclass is LabVIEW's own.
    /// </summary>
    [Fact]
    public async Task The_private_data_control_is_LabVIEWs_but_for_places()
    {
        if (!Ready()) return;
        var made = await ClassFileRoute.CreateAsync(new(Path.Combine(_dir, "Mine", "Mine.lvclass"),
            LvClass.ParseFields("string.Name,double.Gain").ToList(), null, [], null), 120, CancellationToken.None);
        Assert.True(made.Kind is null, $"{made.Kind}: {made.Detail}");
        var (labview, labviewTypes) = await ShellAsync(Class("Prop"));
        var (ours, ourTypes) = await ShellAsync(Path.Combine(_dir, "Mine", "Mine.lvclass"));
        Assert.Equal(labview, ours);
        Assert.Equal(labviewTypes, ourTypes);
        // a class without fields goes the same way
        made = await ClassFileRoute.CreateAsync(new(Path.Combine(_dir, "None", "None.lvclass"), [], null, [], null), 120, CancellationToken.None);
        Assert.True(made.Kind is null, $"{made.Kind}: {made.Detail}");
        Assert.Equal(await ShellAsync(Class("Empty")), await ShellAsync(Path.Combine(_dir, "None", "None.lvclass")));
    }

    /// <summary>The control's panel without its fields, uids and places, and how many types the panel lists.</summary>
    private async Task<(string Shell, string Types)> ShellAsync(string lvclass)
    {
        var name = Path.GetFileNameWithoutExtension(lvclass);
        var control = Path.Combine(_dir, name + "-shell.ctl");
        await File.WriteAllBytesAsync(control, Control(Raw(lvclass)));
        var extract = System.Text.Json.Nodes.JsonNode.Parse(
            await new PyLabviewTools().ExtractAsync(control, Path.Combine(_dir, name + "-shell"), annotate: false, 60, default))!;
        var main = extract["mainXml"]!.GetValue<string>();
        var types = System.Xml.Linq.XDocument.Load(main).Descendants("DTHP").Descendants("TypeDescSlice").Single().Attribute("Count")!.Value;
        var panel = System.Xml.Linq.XDocument.Load(Path.ChangeExtension(main, null) + "_FPHb.xml").Root!;
        foreach (var fields in panel.Descendants("ddo").First().Descendants("zPlaneList").Take(1)
                     .Concat(panel.Descendants("ddo").First().Elements("ddoList")).ToList()) fields.RemoveNodes();
        foreach (var e in panel.DescendantsAndSelf().ToList())
        {
            e.Attribute("uid")?.Remove();
            if (e.Name.LocalName is "bounds" or "docBounds" or "pBounds" or "dBounds" or "origin") e.RemoveNodes();
        }
        return (panel.ToString(), types);
    }

    /// <summary>Each typedef link of the private data control, as `name:TypedLinkFlags`.</summary>
    private async Task<string[]> LinkFlagsAsync(string lvclass)
    {
        var name = Path.GetFileNameWithoutExtension(lvclass);
        var control = Path.Combine(_dir, name + "-private.ctl");
        await File.WriteAllBytesAsync(control, Control(Raw(lvclass)));
        var extract = System.Text.Json.Nodes.JsonNode.Parse(
            await new PyLabviewTools().ExtractAsync(control, Path.Combine(_dir, name + "-x"), annotate: false, 60, default))!;
        var xml = System.Xml.Linq.XDocument.Parse(await File.ReadAllTextAsync(extract["mainXml"]!.GetValue<string>()));
        return [.. xml.Descendants("TDCC").Select(l =>
                $"{l.Descendants("String").First().Value}:{l.DescendantsAndSelf().Attributes("TypedLinkFlags").First().Value}")
            .Distinct().Order(StringComparer.Ordinal)];
    }
}
