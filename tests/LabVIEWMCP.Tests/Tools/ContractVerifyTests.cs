using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_check_build_contract mode=verify through the tool, for the selector and the batch:
/// issue #218 (a qualified name two files share is refused before any export, in either order)
/// and issue #220 (a repeated label costs only its own VI, not the whole batch).
/// </summary>
public sealed class ContractVerifyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("contractverify").FullName;
    private const string Err = BuildContract.ErrorClusterType;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Root => _dir.Replace("\\", "\\\\");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_shared_qualified_name_is_refused_and_a_path_selects_its_own_file(bool swapped)
    {
        var a = """{ "path": "A/Read.vi", "owner": "Device.lvlib", "kind": "existing" }""";
        var b = """{ "path": "B/Read.vi", "owner": "device.lvlib", "kind": "existing" }""";
        var contract = Path.Combine(_dir, "build-contract.json");
        await File.WriteAllTextAsync(contract,
            $$"""{ "root": "{{Root}}", "vis": [ {{(swapped ? b : a)}}, {{(swapped ? a : b)}} ] }""");
        var tools = new BuildContractTools();

        var plan = await tools.CheckBuildContractAsync(contract);
        Assert.False(Res.Bool(plan, "ok"), plan);
        Assert.Contains("duplicateQualifiedName", plan);

        var byName = await tools.CheckBuildContractAsync(contract, "verify", "Device.lvlib:Read.vi");
        Assert.Contains("badArguments", byName);
        Assert.Contains("by its path", byName);

        var byPath = await tools.CheckBuildContractAsync(contract, "verify", "A/Read.vi");
        var only = Assert.Single(Res.Arr(byPath, "results"));
        Assert.Equal("A/Read.vi", only!["vi"]!.GetValue<string>());
        Assert.Equal("notBuilt", only["status"]!.GetValue<string>());
    }

    /// <summary>The issue's replay: stubs from a valid contract, then a second input `x` on Scale.vi.</summary>
    [Fact]
    public async Task A_repeated_label_costs_only_its_own_vi()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        string Leaf(string path, string extraInput = "") => $$"""
            { "path": "{{path}}", "builder": "{{Path.GetFileNameWithoutExtension(path)}}",
              "inputs":  [ { "name": "x", "type": "double", "conIdx": 0, "connection": "recommended" },{{extraInput}}
                           { "name": "error in", "type": "{{Err}}", "conIdx": 11, "connection": "required" } ],
              "outputs": [ { "name": "y", "type": "double", "conIdx": 4, "connection": "recommended" },
                           { "name": "error out", "type": "{{Err}}", "conIdx": 15, "connection": "recommended" } ] }
            """;
        string Contract(string scale) => $$"""
            { "root": "{{Root}}", "panePattern": 4833, "vis": [ {{scale}}, {{Leaf("Sibling\\\\Sibling.vi")}},
              { "path": "Caller\\Caller.vi", "builder": "caller", "calls": ["Scale.vi", "Sibling.vi"],
                "inputs":  [ { "name": "error in", "type": "{{Err}}", "conIdx": 11, "connection": "required" } ],
                "outputs": [ { "name": "error out", "type": "{{Err}}", "conIdx": 15, "connection": "recommended" } ] } ] }
            """;
        var contract = Path.Combine(_dir, "build-contract.json");
        await File.WriteAllTextAsync(contract, Contract(Leaf("Scale\\\\Scale.vi")));
        var tools = new BuildContractTools();

        var stubs = await tools.GenerateContractStubsAsync(contract);
        Assert.True(Res.Bool(stubs, "ok"), stubs);
        var valid = await tools.CheckBuildContractAsync(contract, "verify");
        Assert.Equal(2, Res.Int(valid, "matched"));

        await File.WriteAllTextAsync(contract, Contract(Leaf("Scale\\\\Scale.vi",
            """ { "name": "x", "type": "double", "conIdx": 1, "connection": "recommended" },""")));
        Assert.Contains("duplicateTerminalName", await tools.CheckBuildContractAsync(contract));

        var verify = await tools.CheckBuildContractAsync(contract, "verify");
        Assert.False(Res.Bool(verify, "ok"), verify);
        Assert.DoesNotContain("badArguments", verify);
        Assert.Equal(1, Res.Int(verify, "matched"));
        Assert.Equal(1, Res.Int(verify, "differs"));
        Assert.Contains("'x' is 2 terminals in the contract", verify);
        Assert.Equal(1, Res.Int(verify, "notBuilt"));
    }

    private static string Pane(string y = "") => $$"""
        "inputs":  [ { "name": "error in", "type": "{{Err}}", "conIdx": 11, "connection": "required" } ],
        "outputs": [ {{y}} { "name": "error out", "type": "{{Err}}", "conIdx": 15, "connection": "recommended" } ]
        """;

    /// <summary>main calls Mid, Mid calls Leaf; Other is called by nobody of main's.</summary>
    private async Task<string> ChainContractAsync(string leafExtra = "")
    {
        var contract = Path.Combine(_dir, "build-contract.json");
        await File.WriteAllTextAsync(contract, $$"""
            { "root": "{{Root}}", "panePattern": 4833, "vis": [
              { "path": "Leaf\\Leaf.vi", "builder": "leaf", {{Pane(leafExtra)}} },
              { "path": "Mid\\Mid.vi", "builder": "mid", "calls": ["Leaf.vi"], {{Pane()}} },
              { "path": "Other\\Other.vi", "builder": "other", {{Pane()}} },
              { "path": "Main\\Helper.vi", "builder": "main", {{Pane()}} },
              { "path": "Main\\Main.vi", "builder": "main", "calls": ["Mid.vi", "Helper.vi"], {{Pane()}} } ] }
            """);
        return contract;
    }

    /// <summary>What a builder's lvai_generate_vi leaves: the same pane without the stub's mark.</summary>
    private static void MakeReal(string viPath)
    {
        var bytes = File.ReadAllBytes(viPath);
        var at = bytes.AsSpan().IndexOf("Contract stub of "u8);
        Assert.True(at >= 0, viPath);
        "Built version of "u8.CopyTo(bytes.AsSpan(at));
        File.WriteAllBytes(viPath, bytes);
    }

    [Fact]
    public async Task Callees_are_ready_once_what_they_call_is_real_too()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var contract = await ChainContractAsync();
        var tools = new BuildContractTools();
        Task<string> Ask() => tools.CheckBuildContractAsync(contract, "callees", timeoutSeconds: 0, forBuilder: "main");

        var nothing = await Ask();
        Assert.False(Res.Bool(nothing, "ready"), nothing);
        Assert.All(Res.Arr(nothing, "notReady"), e => Assert.Equal("notBuilt", e!["status"]!.GetValue<string>()));

        Assert.True(Res.Bool(await tools.GenerateContractStubsAsync(contract), "ok"));
        MakeReal(Path.Combine(_dir, "Mid", "Mid.vi"));
        var leafMissing = await Ask();
        Assert.False(Res.Bool(leafMissing, "ready"), leafMissing);
        var only = Assert.Single(Res.Arr(leafMissing, "notReady"));
        Assert.Equal("stub", only!["status"]!.GetValue<string>());
        Assert.Equal("leaf", only["builder"]!.GetValue<string>());

        // Other.vi is not built and main's own Helper.vi is still a stub: neither holds main up
        MakeReal(Path.Combine(_dir, "Leaf", "Leaf.vi"));
        var ready = await Ask();
        Assert.True(Res.Bool(ready, "ready"), ready);
        Assert.Equal(2, Res.Int(ready, "real"));
    }

    [Fact]
    public async Task Callees_waits_for_a_stub_to_be_replaced()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var contract = await ChainContractAsync();
        var tools = new BuildContractTools();
        Assert.True(Res.Bool(await tools.GenerateContractStubsAsync(contract), "ok"));
        MakeReal(Path.Combine(_dir, "Mid", "Mid.vi"));

        var waiting = tools.CheckBuildContractAsync(contract, "callees", timeoutSeconds: 30, forBuilder: "main");
        await Task.Delay(1500);
        Assert.False(waiting.IsCompleted);
        MakeReal(Path.Combine(_dir, "Leaf", "Leaf.vi"));
        var ready = await waiting;
        Assert.True(Res.Bool(ready, "ready"), ready);
        Assert.InRange(Res.Int(ready, "waitedMs"), 1400, 29000);
    }

    [Fact]
    public async Task A_real_callee_with_another_pane_is_not_ready()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var contract = await ChainContractAsync();
        var tools = new BuildContractTools();
        Assert.True(Res.Bool(await tools.GenerateContractStubsAsync(contract), "ok"));
        MakeReal(Path.Combine(_dir, "Mid", "Mid.vi"));
        MakeReal(Path.Combine(_dir, "Leaf", "Leaf.vi"));

        await ChainContractAsync("""{ "name": "y", "type": "double", "conIdx": 4, "connection": "recommended" },""");
        var answer = await tools.CheckBuildContractAsync(contract, "callees", timeoutSeconds: 0, forBuilder: "main");
        Assert.False(Res.Bool(answer, "ready"), answer);
        Assert.Equal("differs", Assert.Single(Res.Arr(answer, "notReady"))!["status"]!.GetValue<string>());
    }

    private async Task<(BuildContractTools Tools, Func<Task<string>> Ask, string Leaf)> RealChainAsync()
    {
        var contract = await ChainContractAsync();
        var tools = new BuildContractTools();
        Assert.True(Res.Bool(await tools.GenerateContractStubsAsync(contract), "ok"));
        MakeReal(Path.Combine(_dir, "Mid", "Mid.vi"));
        var leaf = Path.Combine(_dir, "Leaf", "Leaf.vi");
        MakeReal(leaf);
        return (tools, () => tools.CheckBuildContractAsync(contract, "callees", timeoutSeconds: 0, forBuilder: "main"), leaf);
    }

    private static string Status(string answer) =>
        Assert.Single(Res.Arr(answer, "notReady"))!["status"]!.GetValue<string>();

    /// <summary>ATM run 43: no stub, the right pane, and an undefined function in a Formula Node.</summary>
    [Fact]
    public async Task A_callee_LabVIEW_cannot_run_is_not_ready_until_it_is_written_again()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (_, ask, leaf) = await RealChainAsync();
        Assert.True(Res.Bool(await ask(), "ready"));

        ViVerdicts.Read(leaf, broken: true, ViVerdicts.WrittenOf(leaf));
        var broken = await ask();
        Assert.False(Res.Bool(broken, "ready"), broken);
        Assert.Equal("broken", Status(broken));

        File.SetLastWriteTimeUtc(leaf, DateTime.UtcNow.AddSeconds(5));
        Assert.True(Res.Bool(await ask(), "ready"));
    }

    /// <summary>Broken only through another VI: that one repaired, a reading that this one runs is enough.</summary>
    [Fact]
    public async Task A_reading_that_it_runs_releases_a_broken_callee()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (_, ask, leaf) = await RealChainAsync();
        ViVerdicts.Read(leaf, broken: true, ViVerdicts.WrittenOf(leaf));
        Assert.False(Res.Bool(await ask(), "ready"));
        ViVerdicts.Read(leaf, broken: false, ViVerdicts.WrittenOf(leaf));
        Assert.True(Res.Bool(await ask(), "ready"));
    }

    /// <summary>The file is there before the verdict on it: until the generation ends nobody goes on.</summary>
    [Fact]
    public async Task A_callee_being_generated_is_not_ready_and_a_verdict_read_meanwhile_stays_with_the_file()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (_, ask, leaf) = await RealChainAsync();
        using (ViVerdicts.Generating([leaf]))
        {
            Assert.Equal("generating", Status(await ask()));
            ViVerdicts.Read(leaf, broken: true, ViVerdicts.WrittenOf(leaf));
            File.SetLastWriteTimeUtc(leaf, DateTime.UtcNow.AddSeconds(5));   // the icon step writes it once more
        }
        Assert.Equal("broken", Status(await ask()));

        using (ViVerdicts.Generating([leaf])) File.SetLastWriteTimeUtc(leaf, DateTime.UtcNow.AddSeconds(9));
        Assert.True(Res.Bool(await ask(), "ready"));      // the repair, read as running or not read at all
    }

    [Fact]
    public void A_generation_of_a_process_that_is_gone_holds_nobody_up()
    {
        var vi = Path.Combine(_dir, "Left.vi");
        File.WriteAllText(vi, "x");
        SharedState.Update<ViVerdicts.Known>("vi-verdicts", was => new((was?.Broken) ?? [],
            [.. was?.Work ?? [], new ViVerdicts.Work("gone", vi, int.MaxValue - 3, DateTime.UtcNow)]));
        Assert.Null(ViVerdicts.Against(vi));
    }

    /// <summary>The batch and the single call, two at once for one VI: the first to end does not release it.</summary>
    [Fact]
    public void The_last_generation_to_end_releases_the_VI()
    {
        var vi = Path.Combine(_dir, "Twice.vi");
        File.WriteAllText(vi, "x");
        var batch = ViVerdicts.Generating([vi]);
        using (ViVerdicts.Generating([vi])) { }
        Assert.Equal("generating", ViVerdicts.Against(vi));
        batch.Dispose();
        batch.Dispose();
        Assert.Null(ViVerdicts.Against(vi));
    }

    [Theory]
    [InlineData(null, "badArguments")]
    [InlineData("nobody", "noSuchBuilder")]
    public async Task Callees_needs_a_builder_of_the_contract(string? builder, string kind)
    {
        var contract = await ChainContractAsync();
        Assert.Contains(kind, await new BuildContractTools().CheckBuildContractAsync(contract, "callees", forBuilder: builder));
    }

    // ---- a test agent: it builds no VI of the contract (ATM run 41, both were `noSuchBuilder`)

    private async Task<string> TestAgentContractAsync(string testAgents)
    {
        var contract = await ChainContractAsync();
        var text = await File.ReadAllTextAsync(contract);
        await File.WriteAllTextAsync(contract, text.Replace("\"vis\": [", $"\"testAgents\": {testAgents}, \"vis\": ["));
        return contract;
    }

    [Fact]
    public async Task A_test_agent_gets_the_panes_and_calls_of_what_it_tests()
    {
        var contract = await TestAgentContractAsync("""[ { "builder": "tests-mid", "tests": ["Mid.vi", "Other.vi"] } ]""");
        var answer = await new BuildContractTools().CheckBuildContractAsync(contract, forBuilder: "tests-mid");
        Assert.True(Res.Bool(answer, "ok"), answer);
        var slice = System.Text.Json.Nodes.JsonNode.Parse(answer)!["slice"]!;
        Assert.Equal(2, slice["tests"]!.AsArray().Count);
        Assert.NotNull(slice["callSkeletons"]!["Mid.vi"]);
        Assert.NotNull(slice["callSkeletons"]!["Other.vi"]);
        Assert.Null(slice["callSkeletons"]!["Leaf.vi"]);   // its subject's callee is not its business
    }

    /// <summary>ATM run 45: three test agents wrote `Test Deposit.vi` and `Test Error In.vi` side by side.</summary>
    [Fact]
    public async Task Two_suites_may_not_write_a_test_VI_of_one_name()
    {
        var tools = new BuildContractTools();
        var twice = await tools.CheckBuildContractAsync(await TestAgentContractAsync(
            """[ { "builder": "a", "tests": "Mid.vi", "writes": ["Test X.vi"] }, { "builder": "b", "tests": "Other.vi", "writes": "test x" } ]"""));
        Assert.False(Res.Bool(twice, "ok"), twice);
        Assert.Contains("testViNameTwice", twice);

        var contract = await TestAgentContractAsync(
            """[ { "builder": "a", "tests": "Mid.vi", "writes": ["Test A X.vi"] }, { "builder": "b", "tests": "Other.vi" } ]""");
        var unnamed = await tools.CheckBuildContractAsync(contract);
        Assert.True(Res.Bool(unnamed, "ok"), unnamed);
        Assert.Contains("testVisNotNamed", unnamed);
        var a = System.Text.Json.Nodes.JsonNode.Parse(await tools.CheckBuildContractAsync(contract, forBuilder: "a"))!["slice"]!;
        Assert.Equal("Test A X.vi", a["writes"]![0]!.GetValue<string>());
        var b = System.Text.Json.Nodes.JsonNode.Parse(await tools.CheckBuildContractAsync(contract, forBuilder: "b"))!["slice"]!;
        Assert.Contains("suite's name", b["testViNames"]!.GetValue<string>());
    }

    /// <summary>ATM run 46: test agents told to verify their own VIs were refused `not a VI of this contract`.</summary>
    [Theory]
    [InlineData("Test Mid.vi")]
    [InlineData("test mid")]
    [InlineData("Tests/Mid/Test Mid.vi")]
    public async Task Verify_takes_the_test_VIs_a_test_agent_writes(string name)
    {
        var contract = await TestAgentContractAsync(
            """[ { "builder": "tests-mid", "tests": "Mid.vi", "writes": ["Test Mid.vi"] } ]""");
        var tools = new BuildContractTools();
        var before = await tools.CheckBuildContractAsync(contract, "verify", name);
        Assert.False(Res.Bool(before, "ok"), before);
        Assert.Equal("notBuilt", Assert.Single(Res.Arr(before, "results"))!["status"]!.GetValue<string>());

        Directory.CreateDirectory(Path.Combine(_dir, "Tests", "Mid"));
        await File.WriteAllTextAsync(Path.Combine(_dir, "Tests", "Mid", "Test Mid.vi"), "x");
        var after = await tools.CheckBuildContractAsync(contract, "verify", name);
        Assert.True(Res.Bool(after, "ok"), after);
        var entry = Assert.Single(Res.Arr(after, "results"))!;
        Assert.Equal(("exists", "tests-mid"), (entry["status"]!.GetValue<string>(), entry["testAgent"]!.GetValue<string>()));
        Assert.Contains("not a VI of this contract", await tools.CheckBuildContractAsync(contract, "verify", "Test Else.vi"));
    }

    /// <summary>ATM run 46: the slice's plain path, copied into `ctl=`, was refused by the AIXML check.</summary>
    [Fact]
    public async Task The_slice_writes_a_ctl_path_as_AIXML_takes_it()
    {
        var contract = Path.Combine(_dir, "build-contract.json");
        await File.WriteAllTextAsync(contract, $$"""
            { "root": "{{Root}}", "panePattern": 4833, "vis": [
              { "path": "A.vi", "builder": "a",
                "inputs":  [ { "name": "Mode", "type": "uint16{Off,On}", "ctl": "Controls\\Mode.ctl", "conIdx": 0, "connection": "required" },
                             { "name": "error in", "type": "{{Err}}", "conIdx": 11, "connection": "required" } ],
                "outputs": [ { "name": "error out", "type": "{{Err}}", "conIdx": 15, "connection": "recommended" } ] } ] }
            """);
        var answer = await new BuildContractTools().CheckBuildContractAsync(contract, forBuilder: "a");
        var ctl = System.Text.Json.Nodes.JsonNode.Parse(answer)!["slice"]!.ToJsonString();
        Assert.Contains(Path.Combine(_dir, "Controls", "Mode.ctl").Replace(@"\", @"\\5C"), ctl);
    }

    /// <summary>Other.vi has no caller: before, no stub was written for its test to be generated against.</summary>
    [Fact]
    public async Task A_test_agents_subject_is_stubbed_and_waited_for()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var contract = await TestAgentContractAsync("""[ { "builder": "tests-other", "tests": "Other.vi" } ]""");
        var tools = new BuildContractTools();
        Assert.True(Res.Bool(await tools.GenerateContractStubsAsync(contract), "ok"));
        var other = Path.Combine(_dir, "Other", "Other.vi");
        Assert.True(File.Exists(other));

        var waiting = await tools.CheckBuildContractAsync(contract, "callees", timeoutSeconds: 0, forBuilder: "tests-other");
        Assert.Equal("stub", Assert.Single(Res.Arr(waiting, "notReady"))!["status"]!.GetValue<string>());
        MakeReal(other);
        var ready = await tools.CheckBuildContractAsync(contract, "callees", timeoutSeconds: 0, forBuilder: "tests-other");
        Assert.True(Res.Bool(ready, "ready"), ready);
    }

    [Theory]
    [InlineData("""[ { "builder": "t", "tests": ["Nowhere.vi"] } ]""", "testedVi")]
    [InlineData("""[ { "builder": "t" } ]""", "badContract")]
    [InlineData("""[ { "tests": ["Mid.vi"] } ]""", "badContract")]
    [InlineData("""[ { "builder": "t", "tests": ["Mid.vi"], "folder": "x" } ]""", "badContract")]
    public async Task A_test_agent_entry_that_says_too_little_is_refused(string entry, string kind)
    {
        var contract = await TestAgentContractAsync(entry);
        var answer = await new BuildContractTools().CheckBuildContractAsync(contract);
        Assert.False(Res.Bool(answer, "ok"), answer);
        Assert.Contains(kind, answer);
    }

    [Fact]
    public async Task An_unknown_builder_is_shown_how_a_test_agent_is_named()
    {
        var contract = await TestAgentContractAsync("""[ { "builder": "tests-mid", "tests": ["Mid.vi"] } ]""");
        var answer = await new BuildContractTools().CheckBuildContractAsync(contract, forBuilder: "tests-leaf");
        Assert.Contains("noSuchBuilder", answer);
        Assert.Contains("testAgents", answer);
        Assert.Contains("tests-mid", answer);
    }

    /// <summary>A wait that counted as a call into LabVIEW would hold up the very graft it is for.</summary>
    [Fact]
    public void Waiting_for_callees_never_holds_the_project_lock() =>
        Assert.Contains("lvai_check_build_contract", ParallelCalls.NotCounted);

    /// <summary>
    /// Issue #221 through a real export: a stub whose `Pump in` carries Pump.lvclass matches a
    /// contract promising Pump.lvclass and differs from one promising Motor.lvclass - both are
    /// `ref{UDClassInst}`, only the reader's class trailer tells them apart.
    /// </summary>
    [Fact]
    public async Task A_class_terminal_carrying_another_class_differs()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var source = RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "add-to-class", "before", "Pump", "Pump.lvclass");
        Directory.CreateDirectory(Path.Combine(_dir, "Pump"));
        File.Copy(source, Path.Combine(_dir, "Pump", "Pump.lvclass"));

        string Contract(string cls) => $$"""
            { "root": "{{Root}}", "panePattern": 4833, "vis": [
              { "path": "Read Rate.vi", "builder": "rate",
                "inputs":  [ { "name": "Pump in", "type": "ref{UDClassInst}", "class": "{{cls}}", "conIdx": 0, "connection": "required" },
                             { "name": "error in", "type": "{{Err}}", "conIdx": 11, "connection": "required" } ],
                "outputs": [ { "name": "error out", "type": "{{Err}}", "conIdx": 15, "connection": "recommended" } ] },
              { "path": "Main\\Main.vi", "builder": "main", "calls": ["Read Rate.vi"],
                "inputs":  [ { "name": "error in", "type": "{{Err}}", "conIdx": 11, "connection": "required" } ],
                "outputs": [ { "name": "error out", "type": "{{Err}}", "conIdx": 15, "connection": "recommended" } ] } ] }
            """;
        var contract = Path.Combine(_dir, "build-contract.json");
        await File.WriteAllTextAsync(contract, Contract("Pump\\\\Pump.lvclass"));
        var tools = new BuildContractTools();

        var stubs = await tools.GenerateContractStubsAsync(contract);
        Assert.True(Res.Bool(stubs, "ok"), stubs);
        var same = await tools.CheckBuildContractAsync(contract, "verify", "Read Rate.vi");
        Assert.True(Res.Bool(same, "ok"), same);

        await File.WriteAllTextAsync(contract, Contract("Motor\\\\Motor.lvclass"));
        var other = await tools.CheckBuildContractAsync(contract, "verify", "Read Rate.vi");
        Assert.False(Res.Bool(other, "ok"), other);
        Assert.Contains("'Pump in' carries Pump.lvclass, promised Motor.lvclass", other);
    }
}
