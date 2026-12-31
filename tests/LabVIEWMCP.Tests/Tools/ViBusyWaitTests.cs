using System.Diagnostics;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// A run WAITS for a VI another run holds. In ATM run cold-9 the drive of the main VI held its subVIs for 34 s,
/// and five calls of the agent testing them were refused set by set (docs/vi-server-reference.md, "A VI in use").
/// </summary>
public sealed class ViBusyWaitTests : IDisposable
{
    private readonly TempTree _dir = new("lvai-busy");
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();
    private int _tries;

    public void Dispose() => _dir.Dispose();

    private string BusyFor(int tries)
    {
        _lv.Panel = [];
        _lv.OnRun = (_, _, _) => ++_tries <= tries
            ? throw new LabViewCom.ComException(LabViewCom.ViBusy, "'Example.vi' is in execution state 3.")
            : new LabViewCom.RunResult(1, true, true, false, 5, [], []);
        return _dir.Write("Example.vi", "a VI");
    }

    [Fact]
    public async Task A_vi_that_comes_free_is_run()
    {
        var answer = Res.Obj(await new RunTools().RunViAndReadValuesToolAsync(BusyFor(2)));
        Assert.True(answer["ok"]?.GetValue<bool>() is not false, answer.ToJsonString());
        Assert.Null(answer["errorKind"]);
        Assert.Equal(3, _tries);
    }

    [Fact]
    public async Task A_vi_that_stays_busy_is_refused_once_for_all_sets()
    {
        RunTools.BusyWaitMs.Value = 100;
        var clock = Stopwatch.StartNew();
        var answer = Res.Obj(await new RunTools().RunViAndReadValuesToolAsync(BusyFor(int.MaxValue),
            inputSetsJson: "[{},{},{},{}]"));
        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal(0, answer["nextSet"]!.GetValue<int>());
        Assert.Equal(1, answer["runsDone"]!.GetValue<int>());
        var refused = answer["runs"]![0]!["answer"]!;
        Assert.Equal("viBusy", refused["errorKind"]!.GetValue<string>());
        Assert.Contains("this call waited", refused["error"]!.GetValue<string>());
        Assert.Contains("held by another run", answer["next"]!.GetValue<string>());
        Assert.True(clock.ElapsedMilliseconds < 5000);
    }

    /// <summary>The wait is no run time: counted as such it ended two batches of ATM run cold-10 after one set.</summary>
    [Fact]
    public async Task What_a_batch_waited_is_told_apart_from_its_runs()
    {
        var answer = Res.Obj(await new RunTools().RunViAndReadValuesToolAsync(BusyFor(3), inputSetsJson: "[{},{},{}]"));
        Assert.Equal(3, answer["runsDone"]!.GetValue<int>());
        Assert.InRange(answer["waitedMs"]!.GetValue<long>(), 850, answer["elapsedMs"]!.GetValue<long>());
        Assert.Null(LabViewCom.Timed.Value);
    }

    [Fact]
    public async Task Another_error_is_not_waited_for()
    {
        var tries = 0;
        await Assert.ThrowsAsync<LabViewCom.ComException>(() => RunTools.WhenFreeAsync<int>(
            () => { tries++; throw new LabViewCom.ComException("comCallFailed", "LabVIEW: something else"); }, 60, default));
        Assert.Equal(1, tries);
    }

    /// <summary>The wait and the run that follows it stay below the 50 s after which a call answers stillRunning.</summary>
    [Fact]
    public void The_wait_leaves_room_for_the_run() => Assert.True(RunTools.BusyWaitSeconds <= 40);

    [Fact]
    public void A_timed_operation_says_what_it_queued_and_when_it_was_done()
    {
        var timing = new LabViewCom.Timing();
        var before = Stopwatch.GetTimestamp();
        var since = Stopwatch.StartNew();
        Thread.Sleep(30);
        Assert.Equal(7, timing.Around(_ => { Thread.Sleep(30); return 7; }, since)(new object()));
        Assert.InRange(timing.QueuedMs, 20, 5000);
        Assert.True(Stopwatch.GetElapsedTime(before, timing.DoneAt).TotalMilliseconds >= timing.QueuedMs);
    }

    [Fact]
    public void A_late_read_is_said_behind_its_failed_expectation()
    {
        Assert.Equal("", RunningViTools.Late(new JsonObject { ["atMs"] = 900 }));
        var late = RunningViTools.Late(new JsonObject { ["atMs"] = 9100, ["queuedMs"] = 6400 });
        Assert.Contains("6400 ms", late);
        Assert.Contains("9100 ms", late);
    }
}
