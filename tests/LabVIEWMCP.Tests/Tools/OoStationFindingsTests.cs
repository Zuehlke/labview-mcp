using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>The six defects of the object-oriented build of 2026-12-25 (docs/cold-build-oo-station.md §3).</summary>
[Collection("StaleInMemoryGuard")]
public sealed class OoStationFindingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("oo-station-").FullName;

    public OoStationFindingsTests()
    {
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));
        // GitHub has no LabVIEW to say which version a new class is for; these tests need none
        if (AixmlBackend.LabViewInUse() is null) ClassFileRoute.StampForTest.Value = LabViewVersionStamp.Stamp(2026);
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    private static string Fixture(params string[] parts) =>
        Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", .. parts]);

    private async Task<string> ClassAsync(string name, string? parent = null, string? project = null)
    {
        var folder = Path.Combine(_dir, name);
        var answer = await new ClassTools().CreateClassAsync(name, folder, parentClassPath: parent, projectPath: project, route: "file");
        Assert.True(Res.Bool(answer, "ok"), answer);
        return Path.Combine(folder, name + ".lvclass");
    }

    // ---- 1: a project that does not exist yet

    /// <summary>The race made certain: the call has seen no project when another one writes it.</summary>
    [Fact]
    public async Task A_project_made_meanwhile_is_not_written_over()
    {
        var project = Path.Combine(_dir, "App.lvproj");
        Task<bool> late;
        using (OwnerTurn.Hold(project))
        {
            using (ExecutionContext.SuppressFlow())
                late = Task.Factory.StartNew(() => ClassTools.CreateProjectIfMissing(project, () => LvClass.Project([], "26008000")),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);     // a thread of its own
            await Task.Delay(150);
            Assert.False(late.IsCompleted);
            LvTextFile.WriteNew(project, LvClass.Project([], "26008000"));
            LvClass.AddToProject(project, "First", "First/First.lvclass");
        }
        Assert.False(await late.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Contains("First.lvclass", await File.ReadAllTextAsync(project));
    }

    [Fact]
    public async Task Classes_created_at_once_into_a_new_project_are_all_listed()
    {
        if (!Ready()) return;
        var project = Path.Combine(_dir, "App.lvproj");
        await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => ClassAsync($"K{i}", project: project))));
        var text = await File.ReadAllTextAsync(project);
        for (var i = 0; i < 6; i++) Assert.Contains($"Name=\"K{i}.lvclass\"", text);
    }

    // ---- 2: the same class twice

    [Theory]
    [InlineData("lvai_create_class", "className")]
    [InlineData("lvai_create_interface", "interfaceName")]
    public void A_creating_call_has_the_class_it_creates(string tool, string argument)
    {
        Dictionary<string, JsonElement> Arguments(string name) => new()
        {
            ["directory"] = JsonSerializer.SerializeToElement(_dir), [argument] = JsonSerializer.SerializeToElement(name),
        };
        var edited = OwnerTurn.OwnerOf("lvai_create_accessors", new Dictionary<string, JsonElement>
        {
            ["lvclassPath"] = JsonSerializer.SerializeToElement(Path.Combine(_dir, "Pump.lvclass")),
        });
        Assert.NotNull(edited);
        Assert.Equal(edited, OwnerTurn.OwnerOf(tool, Arguments("Pump")));
        Assert.NotEqual(edited, OwnerTurn.OwnerOf(tool, Arguments("Valve")));
        Assert.Null(OwnerTurn.OwnerOf(tool, new Dictionary<string, JsonElement> { [argument] = JsonSerializer.SerializeToElement("Pump") }));
        var method = typeof(ClassTools).GetMethods().Single(m => m.GetCustomAttributes(false)
            .OfType<ModelContextProtocol.Server.McpServerToolAttribute>().Any(a => a.Name == tool));
        Assert.Contains(method.GetParameters(), p => p.Name == argument);
        Assert.Contains(method.GetParameters(), p => p.Name == "directory");
    }

    // ---- 3: a composed override carries the scope of what it overrides

    [Theory]
    [InlineData(3, "protected")]
    [InlineData(4, "community")]
    [InlineData(1, null)]
    public async Task A_composed_override_is_listed_with_its_parents_scope(int scope, string? word)
    {
        if (!Ready()) return;
        var grand = await ClassAsync("Base");
        var (text, style) = LvTextFile.Read(grand);
        text = text.Replace("</LVClass>", "\t<Item Name=\"Add One.vi\" Type=\"VI\" URL=\"../Add One.vi\"/>" + style.Newline + "</LVClass>");
        LvTextFile.Write(grand, OwnerXmlEdit.SetScope(text, ["Add One.vi"], scope, classMembers: true), style);
        var child = await ClassAsync("Root Actor", await ClassAsync("Middle", grand));    // two levels up
        var vi = Path.Combine(Path.GetDirectoryName(child)!, "Add One.vi");
        File.Copy(Fixture("object-fields", "Add One.vi"), vi);

        var listed = ClassMemberListing.Ensure(vi)!;

        Assert.Equal("listed", listed.Action);
        Assert.Equal(word, listed.Scope);
        Assert.Equal(scope, OwnerXmlEdit.Scopes(LvTextFile.ReadText(child))["Add One.vi"]);
    }

    // ---- 4: private in a library, called from outside

    private string LibraryCopy()
    {
        foreach (var file in Directory.EnumerateFiles(Fixture("add-to-library", "before"), "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(_dir, Path.GetRelativePath(Fixture("add-to-library", "before"), file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        return Path.Combine(_dir, "Lib", "Lib.lvlib");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]     // the project beside the library is found without being named
    public async Task A_private_item_called_from_outside_is_refused_and_nothing_written(bool named)
    {
        var library = LibraryCopy();
        var before = await File.ReadAllBytesAsync(library);
        var answer = await new LibraryTools().AddToLibraryAsync(library,
            new JsonArray(new JsonObject { ["path"] = Path.Combine(_dir, "Helper.vi") }).ToJsonString(),
            projectPath: named ? Path.Combine(_dir, "P.lvproj") : null, scope: "private");
        Assert.Contains("hasCallers", answer);
        Assert.Equal(Path.Combine(_dir, "Use.vi"), Assert.Single(Res.Obj(answer)["detail"]!["callers"]!["Helper.vi"]!.AsArray())!.GetValue<string>());
        Assert.Equal(before, await File.ReadAllBytesAsync(library));
    }

    [Fact]
    public void A_caller_joining_in_the_same_call_loses_nothing()
    {
        var library = LibraryCopy();
        var project = Path.Combine(_dir, "P.lvproj");
        Assert.Empty(LibraryTools.CallersLosingAccess(project, library, [Path.Combine(_dir, "Helper.vi"), Path.Combine(_dir, "Use.vi")]));
        // Inner.vi is a member already and calls Helper.vi: only Use.vi is outside
        Assert.Single(LibraryTools.CallersLosingAccess(project, library, [Path.Combine(_dir, "Helper.vi")]));
    }

    // ---- 5: written, and not executable

    [Theory]
    [InlineData("""{"ok":false,"failedAtStep":"convert","viExistsNow":true,"steps":[{"step":"convert","errorCode":0,"answer":{"executable":false}}]}""", true)]
    [InlineData("""{"ok":false,"failedAtStep":"convert","viExistsNow":true,"steps":[{"step":"convert","errorCode":0,"answer":{"errorKind":"composerRefused"}}]}""", false)]
    [InlineData("""{"ok":false,"failedAtStep":"convert","viExistsNow":true,"steps":[{"step":"convert","errorCode":1,"answer":{}}]}""", false)]
    [InlineData("""{"ok":false,"failedAtStep":"validate","viExistsNow":true,"steps":[]}""", false)]   // an earlier run's file
    [InlineData("""{"ok":true,"viExistsNow":true}""", true)]
    public void Written_says_whether_this_run_wrote_the_file(string answer, bool written) =>
        Assert.Equal(written, BulkTools.WroteTheFile((JsonObject)JsonNode.Parse(answer)!));

    [Fact]
    public void A_call_that_ended_before_the_layout_names_the_step_not_a_missing_one()
    {
        var answer = BulkTools.WithLayoutVerdict(
            """{"ok":false,"failedAtStep":"convert","viExistsNow":true,"steps":[{"step":"convert","errorCode":0}]}""", layoutAsked: true, openVI: false);
        var why = Res.Obj(answer)["notLaidOut"]!;
        Assert.Equal("endedEarlier", why["reason"]!.GetValue<string>());
        Assert.Contains("'convert'", why["note"]!.GetValue<string>());
        Assert.DoesNotContain("savingStepsSkipped", answer);
    }

    // ---- 6: ready waits for what dynamic dispatch reaches

    private async Task<Dictionary<string, string?>> NotReadyAsync(string calls, string ownVi = "")
    {
        const string err = "cluster{bool.status,int32.code,string.source}";
        string Vi(string path, string builder, string? owner, string called = "") =>
            $$"""
            { "path": "{{path}}", "builder": "{{builder}}", {{(owner is null ? "" : $"\"owner\": \"{owner}\",")}} "calls": [{{called}}],
              "inputs":  [ { "name": "error in", "type": "{{err}}", "conIdx": 8, "connection": "required" } ],
              "outputs": [ { "name": "error out", "type": "{{err}}", "conIdx": 0, "connection": "recommended" } ] }
            """;
        var contract = Path.Combine(_dir, "build-contract.json");
        await File.WriteAllTextAsync(contract, $$"""
            { "root": "{{_dir.Replace("\\", "\\\\")}}", "panePattern": 4815, "vis": [
              {{Vi(@"Base\\Do.vi", "base", "Base.lvclass")}}, {{Vi(@"Child\\Do.vi", "child", "Child.lvclass")}},
              {{Vi(@"Other\\Do.vi", "other", "Other.lvclass")}}, {{Vi(@"Late\\Do.vi", "late", "Late.lvclass")}},
              {{ownVi}} {{Vi("Main.vi", "main", null, calls)}} ] }
            """);
        var answer = await new BuildContractTools().CheckBuildContractAsync(contract, "callees", timeoutSeconds: 0, forBuilder: "main");
        Assert.False(Res.Bool(answer, "ready"), answer);
        return Res.Arr(answer, "notReady").ToDictionary(e => e!["vi"]!.GetValue<string>(), e => e!["reachedAs"]?.GetValue<string>());
    }

    [Fact]
    public async Task Callees_waits_for_an_override_of_what_is_called()
    {
        if (!Ready()) return;
        await ClassAsync("Child", await ClassAsync("Base"));
        await ClassAsync("Other");

        var open = await NotReadyAsync("\"Base.lvclass:Do.vi\"");

        // Late.lvclass does not exist: nothing shows that its Do.vi is no override. Other's is none.
        Assert.Equal([@"Base\Do.vi", @"Child\Do.vi", @"Late\Do.vi"], open.Keys.Order());
        Assert.Null(open[@"Base\Do.vi"]);
        Assert.StartsWith("an override of Base.lvclass:Do.vi", open[@"Child\Do.vi"]);
        Assert.Contains("does not exist yet", open[@"Late\Do.vi"]);
    }

    [Fact]
    public async Task Callees_waits_for_the_method_an_override_passes_on_to()
    {
        if (!Ready()) return;
        await ClassAsync("Child", await ClassAsync("Base"));
        await ClassAsync("Other");
        await ClassAsync("Late");

        var open = await NotReadyAsync("\"Child.lvclass:Do.vi\"");

        Assert.Equal([@"Base\Do.vi", @"Child\Do.vi"], open.Keys.Order());
        Assert.StartsWith("the method Child.lvclass:Do.vi overrides", open[@"Base\Do.vi"]);
    }

    // ==== the smaller ones, fixed the same day

    /// <summary>A protected method was called PRIVATE. The note names what the owner's file says.</summary>
    [Theory]
    [InlineData(2, "private", "itself a member")]
    [InlineData(3, "protected", "child class")]
    [InlineData(4, "community", "itself a member")]
    [InlineData(1, null, "no PUBLIC member")]
    public async Task An_out_of_scope_member_is_named_by_its_real_scope(int scope, string? word, string says)
    {
        if (!Ready()) return;
        var owner = await ClassAsync("Root Actor");
        var vi = Path.Combine(Path.GetDirectoryName(owner)!, "Add One.vi");
        File.Copy(Fixture("object-fields", "Add One.vi"), vi);
        Assert.Equal("listed", ClassMemberListing.Ensure(vi)!.Action);
        var (text, style) = LvTextFile.Read(owner);
        LvTextFile.Write(owner, OwnerXmlEdit.SetScope(text, ["Add One.vi"], scope, classMembers: true), style);

        var found = RunTools.RestrictedScope(vi);

        Assert.Equal(word, found?.Word);
        var note = RunTools.OutOfScopeNote(found);
        Assert.Contains(says, note);
        if (word is not null) Assert.Contains($"Root Actor.lvclass lists it (or its class) as {word.ToUpperInvariant()}", note);
        // and lvai_describe_class says the same word, community too
        Assert.Contains(LvClass.Read(owner).Members, m => m.Name == "Add One.vi" && m.Scope.StartsWith(word ?? "public", StringComparison.Ordinal));
    }

    /// <summary>What a script prints reaches the caller as written: `Heizl\u00fcfter` arrived with another letter.</summary>
    [Fact]
    public async Task A_scripts_output_keeps_its_umlauts()
    {
        if (PyLabview.Locate() is not { } bundle) return;
        var script = Path.Combine(_dir, "say.py");
        await File.WriteAllTextAsync(script, "import sys\nprint(sys.argv[1], ascii(sys.argv[1]))\nprint(sys.argv[1], file=sys.stderr)\n");

        var run = await PyLabview.RunAsync(bundle, script, ["Heizl\u00fcfter \u2192 \u03a9"], 60, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Equal("Heizl\u00fcfter \u2192 \u03a9 'Heizl\\xfcfter \\u2192 \\u03a9'", run.StdOut.Trim());
        Assert.Contains("Heizl\u00fcfter \u2192 \u03a9", run.StdErr);
    }

    /// <summary>The connector pane's report names a terminal as LabVIEW shows it, and an edit finds it by that name.</summary>
    [Fact]
    public async Task The_connector_pane_names_a_terminal_with_an_umlaut()
    {
        if (!Ready() || AixmlComposer.Locate(out _) is not { } setup) return;
        var (xml, vi, main) = (Path.Combine(_dir, "in.xml"), Path.Combine(_dir, "U.vi"), Path.Combine(_dir, "x", "U.xml"));
        await File.WriteAllTextAsync(xml, """
            <VI _name="U.vi" description="Umlaut.">
            <Control _name="Heizl\u00fcfter in" type="double" value="0" conIdx="11" connection="required" description="" outputs="value:4200.value" uid="4200"/>
            <Indicator _name="Gr\u00f6\u00dfe" type="double" value="0" conIdx="3" connection="recommended" description="" inputs="value:4200.value" uid="4210"/>
            </VI>
            """.Replace("\\u00fc", "\u00fc").Replace("\\u00f6", "\u00f6").Replace("\\u00df", "\u00df"));
        Directory.CreateDirectory(Path.GetDirectoryName(main)!);
        async Task<PyLabview.Run> Run(string script, params string[] args)
        {
            var run = await PyLabview.RunAsync(setup.Bundle, script, args, 300, default);
            Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
            return run;
        }
        await Run(Path.Combine(setup.ComposerDirectory, "aixml2vi.py"), xml, vi);
        await Run(setup.Bundle.ReadRsrcPy, "-x", "-i", vi, "-m", main);
        var conpane = Path.Combine(StatusTools.ScriptsDirectory()!, "pylv-conpane.py");

        var report = await Run(conpane, main);
        Assert.Contains("Heizl\u00fcfter in", report.StdOut);
        Assert.Contains("Gr\u00f6\u00dfe", report.StdOut);
        Assert.Contains("Heizl\u00fcfter in", (await Run(conpane, main, "--connection=optional=Heizl\u00fcfter in")).StdOut);
    }

    /// <summary>A child object on its parent's STATIC terminal: LabVIEW saves its dot (17 of them in the station),
    /// and nothing is to repair. The composer writes none, so the test sets the bit LabVIEW sets.</summary>
    [Fact]
    public async Task A_child_object_into_a_parents_input_is_no_finding()
    {
        if (!Ready() || AixmlComposer.Locate(out _) is not { } setup) return;
        var parent = await ClassAsync("Base");
        var child = await ClassAsync("Child", parent);
        async Task Compose(string vi, string aixml)
        {
            var xml = Path.Combine(_dir, "in.xml");
            await File.WriteAllTextAsync(xml, aixml);
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"), [xml, vi], 300, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
        }
        var method = Path.Combine(Path.GetDirectoryName(parent)!, "Take.vi");
        await Compose(method, """
            <VI _name="Base.lvclass\3ATake.vi" description="Takes a Base.">
            <Control _name="Base in" type="ref{UDClassInst}" class="Base.lvclass" value="" conIdx="11" connection="required" description="" outputs="value:4200.value" uid="4200"/>
            <Indicator _name="Base out" type="ref{UDClassInst}" class="Base.lvclass" value="" conIdx="3" connection="recommended" description="" inputs="value:4200.value" uid="4210"/>
            </VI>
            """);
        Assert.Equal("listed", ClassMemberListing.Ensure(method)!.Action);
        var caller = Path.Combine(_dir, "Caller.vi");
        string From(string cls) => $"""<Constant _name="Seed" type="ref{"{"}UDClassInst{"}"}" value="" class="{cls.Replace(@"\", @"\5C").Replace(":", @"\3A")}" """;
        await Compose(caller, $"""
            <VI _name="Caller.vi" description="A child, then the class itself.">
            {From(child)} outputs="value:4200.value" uid="4200"/>
            {From(parent)} outputs="value:4205.value" uid="4205"/>
            <Call target="Base.lvclass\3ATake.vi" inputs="Base in:4200.value" outputs="Base out:" uid="4220"/>
            <Call target="Base.lvclass\3ATake.vi" inputs="Base in:4205.value" outputs="Base out:" uid="4230"/>
            </VI>
            """);
        var x = Directory.CreateDirectory(Path.Combine(_dir, "x")).FullName;
        async Task Rsrc(params string[] args)
        {
            var run = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, args, 120, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
        }
        await Rsrc("-x", "-i", caller, "-m", Path.Combine(x, "c.xml"));
        var file = Path.Combine(x, "c_BDHb.xml");
        var heap = System.Xml.Linq.XElement.Load(file);
        var call = heap.Descendants().First(e => (string?)e.Attribute("class") == "iUse" && e.Element("termList") is not null);
        var flags = call.Element("termList")!.Elements().ElementAt(11).Element("objFlags")!;
        flags.Value = (int.Parse(flags.Value, System.Globalization.CultureInfo.InvariantCulture) | 0x40000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        heap.Save(file);
        await Rsrc("-c", "-m", Path.Combine(x, "c.xml"), "-i", caller);
        var json = Path.Combine(_dir, "dots.json");
        var read = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
            [caller, Path.Combine(_dir, "out.xml"), "--coercion-dots", json], 120, default);
        Assert.True(read.ExitCode == 0, read.StdErr);

        var answer = TypedefTools.DescribeFileDots((JsonObject)JsonNode.Parse(await File.ReadAllTextAsync(json))!, caller, null);

        Assert.True(Res.Bool(answer, "clean"), answer);
        Assert.Equal(0, (int)Res.Obj(answer)["coerced"]!);
        Assert.Equal(1, (int)Res.Obj(answer)["coercedIntoParentClass"]!);
        Assert.DoesNotContain("\"repair\"", answer);
        Assert.Contains("parent class's input", (string)Res.Obj(answer)["note"]!);
    }

    /// <summary>An override of a method that is still a stub is no stub: it was taken for one by the text it copied.</summary>
    [Theory]
    [InlineData("Contract stub of Base.lvclass:Do.vi, built by base.", "Override of Lib.lvlib:Base.lvclass:Do.vi.")]
    [InlineData("Does the work.", "Does the work.")]
    public void An_override_does_not_copy_a_stubs_description(string parent, string expected) =>
        Assert.Equal(expected, OverrideFileRoute.DescriptionOf(parent, ["Lib.lvlib", "Base.lvclass"], "Do.vi").Replace(@"\3A", ":"));

    /// <summary>An accessor is listed as `existing` with no terminals: its skeleton comes from its file, or says why not.
    /// And a test agent reads what the VIs it tests call, purpose only.</summary>
    [Fact]
    public async Task A_contract_answers_an_accessors_terminals_and_what_the_tested_vis_use()
    {
        if (!Ready()) return;
        File.Copy(Fixture("object-fields", "Add One.vi"), Path.Combine(_dir, "Add One.vi"));
        var contract = Path.Combine(_dir, "build-contract.json");
        await File.WriteAllTextAsync(contract, $$"""
            { "root": "{{_dir.Replace("\\", "\\\\")}}", "panePattern": 4815,
              "testAgents": [ { "builder": "tests", "tests": ["Main.vi"] } ],
              "vis": [
              { "path": "Add One.vi", "kind": "existing", "builder": "orchestrator", "purpose": "Accessor." },
              { "path": "Gone.vi", "kind": "existing", "builder": "orchestrator", "purpose": "Not made yet." },
              { "path": "Main.vi", "builder": "main", "purpose": "Uses both.", "calls": ["Add One.vi", "Gone.vi"],
                "inputs":  [ { "name": "error in", "type": "cluster{bool.status,int32.code,string.source}", "conIdx": 8, "connection": "required" } ],
                "outputs": [ { "name": "error out", "type": "cluster{bool.status,int32.code,string.source}", "conIdx": 0, "connection": "recommended" } ] } ] }
            """);

        var main = Res.Obj(await new BuildContractTools().CheckBuildContractAsync(contract, "plan", forBuilder: "main"));
        var skeletons = main["slice"]!["callSkeletons"]!.AsObject();
        Assert.Contains("inputs=", skeletons["Add One.vi"]!["call"]!.GetValue<string>());
        Assert.NotEmpty(skeletons["Add One.vi"]!["outputTerminals"]!.AsArray());
        Assert.Contains("could not be read", skeletons["Gone.vi"]!.GetValue<string>());
        Assert.Null(main["slice"]!["testedUse"]);

        var tests = Res.Obj(await new BuildContractTools().CheckBuildContractAsync(contract, "plan", forBuilder: "tests"));
        Assert.Equal(["Add One.vi", "Gone.vi"], tests["slice"]!["testedUse"]!.AsArray().Select(u => u!["vi"]!.GetValue<string>()).Order());
        Assert.Contains("testedUse", tests["note"]?.ToJsonString() ?? tests.ToJsonString());
    }
}
