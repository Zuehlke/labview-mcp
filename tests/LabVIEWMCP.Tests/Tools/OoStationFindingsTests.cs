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

    public OoStationFindingsTests() => StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
        new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));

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
                late = Task.Run(() => ClassTools.CreateProjectIfMissing(project, () => LvClass.Project([], "26008000")));
            await Task.Delay(150);
            Assert.False(late.IsCompleted);
            LvTextFile.WriteNew(project, LvClass.Project([], "26008000"));
            LvClass.AddToProject(project, "First", "First/First.lvclass");
        }
        Assert.False(await late.WaitAsync(TimeSpan.FromSeconds(10)));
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
}
