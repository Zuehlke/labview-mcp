using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_run_vi_and_read_values over ActiveX: the panel's names and types come from the FILE (the
/// reader), the run goes to LabVIEW (<see cref="LabViewCom"/>). Both are the test's own here
/// (<see cref="PyLabviewStandIn"/>); what needs pinning is that a value reaches the control it
/// names, that only the indicators are read back, and that a path that is not there never runs.
/// The tests of NI's helper - its wire format, its generation and its close-panel follow-up - went
/// with NI's gRPC service (2026-12-21).
/// </summary>
public sealed class RunToolsTests : IDisposable
{
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();
    private readonly TempTree _dir = new("lvai-run-tests");

    public RunToolsTests()
    {
        _lv.Panel =
        [
            new AixmlComposer.PanelItem("file name", "string", false),
            new AixmlComposer.PanelItem("mode", "string", false),
            new AixmlComposer.PanelItem("loaded?", "bool", true),
        ];
    }

    public void Dispose() => _dir.Dispose();

    private string At(string name) => _dir.PathOf(name);

    private string WriteVi(string name = "Target.vi") => _dir.Write(name, "not really a VI, but a real file");

    [Fact]
    public async Task Each_value_reaches_the_control_it_names_and_only_indicators_are_read()
    {
        var vi = WriteVi();

        await new RunTools().RunViAndReadValuesAsync(vi, """{"file name":"C:\\in.csv","mode":"fast"}""");

        var run = Assert.Single(_lv.RunCalls);
        Assert.Equal(Path.GetFullPath(vi), run.Vi);
        Assert.Equal(["file name", "mode"], run.Inputs.Select(i => i.Name));
        Assert.Equal(["C:\\in.csv", "fast"], run.Inputs.Select(i => i.Text));
        Assert.Equal(["loaded?"], run.Names);
    }

    /// <summary>
    /// A member of an .llb CONTAINER file has no file of its own, and the tool answered
    /// FileNotFoundException for it - found in the live check of 2026-10-15 on a JKI EasyXML VI,
    /// after lvai_vi_terminals and lvai_convert_vi_to_aixml had learned the same path. LabVIEW opens
    /// it by the path through the .llb, so the path goes to LabVIEW unchanged.
    /// </summary>
    [Fact]
    public async Task A_member_of_an_llb_file_is_run_by_its_path_through_the_llb()
    {
        _dir.Write("Tools.llb", "a container file, not a folder");
        var member = Path.Combine(At("Tools.llb"), "Member.vi");

        await new RunTools().RunViAndReadValuesAsync(member);

        Assert.Equal(member, Assert.Single(_lv.RunCalls).Vi);
    }

    /// <summary>The control arm: a path through a FOLDER that is not there is still refused.</summary>
    [Fact]
    public async Task A_path_through_a_missing_llb_is_still_refused()
    {
        var answer = await new RunTools().RunViAndReadValuesAsync(Path.Combine(At("Missing.llb"), "Member.vi"));

        Assert.Equal("viNotFound", Res.Str(answer, "errorKind"));
        Assert.Equal(0, _lv.Runs);
    }

    [Fact]
    public async Task Parses_the_values_so_a_non_string_output_is_actually_readable()
    {
        _lv.OnRun = (_, _, names) => new LabViewCom.RunResult(1, true, true, false, 1, [],
            names.Select(n => new LabViewCom.Reading(n, "TRUE", null, true)).ToList());

        var result = await new RunTools().RunViAndReadValuesAsync(WriteVi());

        var loaded = Res.Obj(result)["values"]!["loaded?"]!;
        Assert.Equal("Boolean", loaded["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task Reports_a_missing_target_rather_than_running_a_path_that_is_not_there()
    {
        var result = await new RunTools().RunViAndReadValuesAsync(At("absent.vi"));

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal(0, _lv.Runs);
    }

    /// <summary>The shipped AIXML must stay in the repository - the tool defaults to it.</summary>
    [Fact]
    public void Ships_its_helper_source()
    {
        var path = Res.FindRepoFile($"scripts/{RunTools.HelperAixmlFileName}");
        Assert.NotNull(path);
        var xml = File.ReadAllText(path!);
        Assert.Contains("Ctrl Val.Get All", xml);
        Assert.Contains("Ctrl Val.Set", xml);
        Assert.Contains("Flatten To XML", xml);
    }

    /// <summary>The week test of 2026-11-30: a library-private VI answered comCallFailed and nothing else.</summary>
    [Theory]
    [InlineData("LabVIEW: (Hex 0x56E) You attempted to open a VI Server reference to an out-of-scope VI.", true)]
    [InlineData("LabVIEW: (Hex 0x7) File not found.", false)]
    public void A_private_library_member_is_named_as_such(string message, bool outOfScope) =>
        Assert.Equal(outOfScope, RunTools.OutOfScope(message));

    /// <summary>
    /// lvai_run_vi_as_top_level runs over ActiveX like lvai_run_vi_and_read_values since NI's
    /// RunVIAsTopLevel went (2026-12-21): the inputs reach their controls, and the values come back
    /// TYPED, without their flattened XML - the smoke run of 2026-12-21 found them as XML strings.
    /// </summary>
    [Fact]
    public async Task Run_as_top_level_runs_over_activex_and_answers_typed_values()
    {
        var vi = WriteVi();
        _lv.OnRun = (_, _, _) => new LabViewCom.RunResult(1, true, true, false, 1, [],
            [new LabViewCom.Reading("loaded?", "True", null, true)]);

        var answer = Res.Obj(await new ActionTools().RunViAsTopLevelAsync(vi, """{"mode":"fast"}"""));

        var run = Assert.Single(_lv.RunCalls);
        Assert.Equal(["mode"], run.Inputs.Select(i => i.Name));
        Assert.Contains("ActiveX", answer["ranAs"]!.GetValue<string>());
        var loaded = answer["values"]!["loaded?"]!;
        Assert.True(loaded["value"]!.GetValue<bool>());
        Assert.Null(loaded["xml"]);
    }

    /// <summary>
    /// The control names runForMs and signalsJson write to in the timed helper: a renamed control
    /// shows only as `inputNotSet` in a live run, so the shipped source is pinned here.
    /// </summary>
    [Fact]
    public void The_timed_helper_carries_every_control_the_signal_route_sets()
    {
        var path = Res.FindRepoFile($"scripts/{RunTools.TimedHelperAixmlFileName}");
        Assert.NotNull(path);
        var xml = File.ReadAllText(path!);
        foreach (var name in new[] { RunTools.RunForMsControlName, RunTools.SignalNamesControlName,
                                     "Signal Values", "signal gap ms" })
            Assert.Contains($"_name=\"{name}\"", xml);
    }
}
