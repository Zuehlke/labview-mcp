using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// A scenario of lvai_running_vi keeps LabVIEW to itself between its steps. In ATM run cold-12 another agent's calls
/// went between them, a press waited 13 s and 22 s, and the ATM's 10 s inactivity time failed two drives of a right VI
/// (docs/running-vi.md).
/// </summary>
[Collection(LabViewComTests.OneGate)]
public sealed class RunningViTurnTests : IDisposable
{
    /// <summary>What the scenario and the rival did in LabVIEW, in order.</summary>
    private static readonly ConcurrentQueue<string> Log = new();

    /// <summary>LabVIEW's Application object as late binding sees it: one VI that runs until it is aborted.</summary>
    public sealed class FakeLabView
    {
        private readonly FakeVi _vi = new();
        public object GetVIReference(string path) => _vi;
    }

    public sealed class FakeVi
    {
        public int ExecState { get; private set; } = 1;
        public bool FPWinOpen { get; set; }
        public void Run(bool async) { ExecState = 2; Log.Enqueue("start"); }
        public void Abort() { ExecState = 1; Log.Enqueue("stop"); }
        public object GetControlValue(string name)
        {
            Log.Enqueue("read");
            if (name == "Behind a dialog") Thread.Sleep(4500);
            return "Ready";
        }
    }

    private readonly TempTree _dir = new("lvai-turn");
    private readonly string _vi;

    public RunningViTurnTests()
    {
        Log.Clear();
        LabViewGuests.Forget();
        PyLabviewStandIn.Use();
        LabViewCom.StandIn.Value = null;                    // the ActiveX side is the fake below
        LabViewCom.FakeApplication.Value = new FakeLabView();
        _vi = _dir.Write("App.vi", "a VI");
    }

    public void Dispose()
    {
        LabViewCom.FakeApplication.Value = null;
        RunningViTools.TurnMs.Value = null;
        LabViewGuests.Forget();
        _dir.Dispose();
    }

    /// <summary>Another agent: one call of 20 ms after the other, from the moment the scenario has begun.</summary>
    private static async Task RivalAsync(Func<bool> goOn)
    {
        while (goOn() && !Log.Contains("start")) await Task.Delay(5);
        while (goOn())
            await LabViewCom.WithLabViewAsync(_ => { Log.Enqueue("rival"); Thread.Sleep(20); return 0; }, 30, default);
    }

    private async Task<(JsonNode Answer, List<string> Log)> DriveAsync(string stepsJson)
    {
        var done = false;
        var rival = Task.Run(() => RivalAsync(() => !Volatile.Read(ref done)));
        var answer = await RunningViTools.RunStepsAsync(_vi, RunningViSteps.Parse(stepsJson), true, 0, 30);
        Volatile.Write(ref done, true);
        await rival;
        return (Res.Obj(answer), [.. Log]);
    }

    private const string Scenario = """
        [{"start":{}},{"wait":150},{"read":["Status"],"expect":{"Status":"Ready"}},{"wait":150},
         {"read":["Status"],"expect":{"Status":"Ready"}},{"stop":{"waitMs":0}}]
        """;

    [Fact]
    public async Task No_other_call_gets_between_the_steps()
    {
        var (answer, log) = await DriveAsync(Scenario);
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal(["start", "read", "read", "stop"], log.SkipWhile(l => l != "start").Take(4));
        Assert.Equal(2, answer["expectations"]!["passed"]!.GetValue<int>());
        Assert.All(answer["steps"]!.AsArray().Skip(1), s => Assert.Null(s!["queuedMs"]));
    }

    [Fact]
    public async Task A_scenario_longer_than_its_turn_lets_the_waiting_calls_in_and_goes_on_alone()
    {
        RunningViTools.TurnMs.Value = 400;                  // the start takes 300 ms of it, so the first wait ends it
        var (answer, log) = await DriveAsync(Scenario);
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        var own = log.SkipWhile(l => l != "start").ToList();
        Assert.Equal("rival", own[1]);
        // from its next turn on nobody is between the steps again
        var next = own.IndexOf("read");
        Assert.Equal(["read", "read", "stop"], own.Skip(next).Take(3));
    }

    // ------------------------------------------------ brief calls into a scenario's own wait (ATM run cold-17)

    private const string LongWait = """[{"start":{}},{"wait":2000},{"read":["Status"]},{"stop":{"waitMs":0}}]""";

    private static void Known(string kind, params long[] ms) { foreach (var m in ms) LabViewGuests.Note(kind, m); }

    /// <summary>One scenario with one call that arrives once it runs; the call's answer and the scenario's.</summary>
    private async Task<(JsonNode Scenario, T Call)> BesideAsync<T>(string stepsJson, Func<Task<T>> call)
    {
        var rival = Task.Run(async () =>
        {
            while (!Log.Contains("start")) await Task.Delay(5);
            return await call();
        });
        var answer = await RunningViTools.RunStepsAsync(_vi, RunningViSteps.Parse(stepsJson), true, 0, 30);
        Log.Enqueue("over");
        return (Res.Obj(answer), await rival);
    }

    private static Task<int> BriefAsync(string kind, Func<int> work, Func<int, bool>? stands = null) =>
        LabViewCom.WithLabViewAsync(_ => { Log.Enqueue("brief"); return work(); }, 30, default,
                                    new Brief<int>(kind, stands ?? (_ => true)));

    [Fact]
    public async Task A_call_known_to_be_brief_goes_into_a_wait_it_fits_in()
    {
        Known("quick", 10, 20, 15);
        var (scenario, got) = await BesideAsync(LongWait, () => BriefAsync("quick", () => 7));
        Assert.Equal(7, got);
        Assert.Equal(["start", "brief", "read", "stop", "over"], Log);
        Assert.Equal(1, scenario["steps"]![1]!["letIn"]!.GetValue<int>());
        Assert.Null(scenario["steps"]![2]!["queuedMs"]);
    }

    /// <summary>Unknown, too long for this wait, or a wait too short to share: after the scenario, as before.</summary>
    [Theory]
    [InlineData(new long[] { 10, 10 }, LongWait)]
    [InlineData(new long[] { 10, 10, 1400 }, LongWait)]
    [InlineData(new long[] { 10, 10, 10 }, """[{"start":{}},{"wait":900},{"read":["Status"]},{"stop":{"waitMs":0}}]""")]
    public async Task Any_other_call_waits_for_the_scenario(long[] took, string stepsJson)
    {
        Known("other", took);
        var (scenario, _) = await BesideAsync(stepsJson, () => BriefAsync("other", () => 0));
        Assert.Equal(["start", "read", "stop"], Log.Take(3));
        Assert.Null(scenario["steps"]![1]!["letIn"]);
    }

    /// <summary>A subVI of the running VI reads as reserved: true for the wait only, so it is asked again after the scenario.</summary>
    [Fact]
    public async Task An_answer_the_running_VI_had_a_part_in_is_asked_again_afterwards()
    {
        Known("held", 10, 10, 10);
        var states = new Queue<int>([3, 1]);
        var (_, state) = await BesideAsync(LongWait, () => BriefAsync("held", states.Dequeue, s => !LabViewCom.HeldByARun(s)));
        Assert.Equal(1, state);
        Assert.Equal(["start", "brief", "read", "stop"], Log.Take(4));
        Assert.Equal(2, Log.Count(l => l == "brief"));
    }

    [Fact]
    public async Task A_brief_call_that_fails_beside_the_running_VI_is_asked_again_too()
    {
        Known("fails once", 10, 10, 10);
        var first = true;
        var (_, got) = await BesideAsync(LongWait, () => BriefAsync("fails once", () =>
        {
            if (!first) return 5;
            first = false;
            throw new LabViewCom.ComException(LabViewCom.ViNotOpened, "not now");
        }));
        Assert.Equal(5, got);
    }

    /// <summary>One that takes longer than any before it: the next step waits for it and says by how much.</summary>
    [Fact]
    public async Task A_guest_that_outstays_the_wait_shows_in_the_next_step()
    {
        Known("grew", 10, 10, 10);
        var (scenario, _) = await BesideAsync(LongWait, () => BriefAsync("grew", () => { Thread.Sleep(3000); return 0; }));
        Assert.Equal(["start", "brief", "read", "stop", "over"], Log);
        Assert.InRange(scenario["steps"]![2]!["queuedMs"]!.GetValue<long>(), 700, 6000);
        Assert.True(LabViewGuests.Estimate("grew") > 3000);
    }

    /// <summary>A write that asks LabVIEW first (StaleInMemoryGuard.WriteUnlessHeldAsync) is one step, its own reading inside it.</summary>
    [Fact]
    public async Task A_write_of_a_file_nobody_holds_goes_in_with_its_reading()
    {
        Known("file write", 10, 10, 10);
        var (_, got) = await BesideAsync(LongWait, () => LabViewCom.AloneAsync(async () =>
        {
            var held = await LabViewCom.WithLabViewAsync(_ => { Log.Enqueue("look"); return 0; }, 30, default);
            Log.Enqueue("write");
            return held;
        }, 30, default, new Brief<int>("file write", h => h == 0)));
        Assert.Equal(0, got);
        Assert.Equal(["start", "look", "write", "read", "stop", "over"], Log);
        Assert.Equal(7, await LabViewCom.WithLabViewAsync(_ => 7, 5, default));
    }

    [Theory]
    [InlineData(1000, 500)]
    [InlineData(6000, 1500)]
    public void The_end_of_a_wait_is_nobody_elses(int waitMs, int tail) => Assert.Equal(tail, LabViewGuests.Tail(waitMs));

    /// <summary>The turn is given back by a scenario that fails, too.</summary>
    [Fact]
    public async Task LabVIEW_is_free_again_after_a_failed_scenario()
    {
        var answer = Res.Obj(await RunningViTools.RunStepsAsync(_vi, RunningViSteps.Parse(
            """[{"start":{}},{"set":{"No such control":"1"}},{"stop":{"waitMs":0}}]"""), true, 0, 30));
        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal(["start", "stop"], Log);
        Assert.Equal(7, await LabViewCom.WithLabViewAsync(_ => 7, 5, default));
    }

    /// <summary>A step whose call hangs behind a dialog for a while: the last stop waits for it, so the VI does not go on running.</summary>
    [Fact]
    public async Task The_last_stop_waits_for_a_step_that_timed_out()
    {
        var answer = Res.Obj(await RunningViTools.RunStepsAsync(_vi, RunningViSteps.Parse(
            """[{"start":{}},{"read":["Behind a dialog"]},{"stop":{"waitMs":0}}]"""), true, 0, 3));
        Assert.Equal("comCallTimedOut", answer["steps"]![1]!["errorKind"]!.GetValue<string>());
        Assert.Equal(["start", "read", "stop"], Log);
        Assert.True(answer["steps"]![2]!["cleanup"]!.GetValue<bool>());
        Assert.Equal(1, answer["execState"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_scenario_that_gets_no_turn_did_nothing_and_says_so()
    {
        using var barrier = new ManualResetEventSlim(false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var other = LabViewCom.WithLabViewAsync(_ => { entered.TrySetResult(); barrier.Wait(); return 1; }, 30, default);
        await entered.Task;
        var answer = Res.Obj(await RunningViTools.RunStepsAsync(_vi, RunningViSteps.Parse(Scenario), true, 0, 1));
        barrier.Set();
        await other;
        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Contains("was not free", answer["firstFailure"]!.GetValue<string>());
        Assert.Equal(LabViewCom.NotStarted, answer["steps"]![0]!["errorKind"]!.GetValue<string>());
        Assert.InRange(answer["steps"]![0]!["queuedMs"]?.GetValue<long>() ?? 1000, 900, 20_000);
        Assert.Empty(Log);
    }

    [Theory]
    [InlineData("""[{"press":"OK"}]""", 0, true)]
    [InlineData("""[{"press":"OK"}]""", 30_000, false)]
    [InlineData("""[{"wait":17500}]""", 5_000, true)]
    [InlineData("""[{"wait":17500}]""", 13_000, false)]
    [InlineData("""[{"wait":60000}]""", 0, false)]
    public void A_wait_is_held_only_when_it_ends_within_the_turn(string stepsJson, long heldMs, bool fits) =>
        Assert.Equal(fits, RunningViTools.FitsTurn(heldMs, RunningViSteps.Parse(stepsJson)[0], RunningViTools.MaxTurnMs));

    /// <summary>The others queue for the length of a turn: their own budget is 45 s at the least.</summary>
    [Fact]
    public void A_turn_is_shorter_than_what_any_call_waits() => Assert.True(RunningViTools.MaxTurnMs <= 35_000);
}
