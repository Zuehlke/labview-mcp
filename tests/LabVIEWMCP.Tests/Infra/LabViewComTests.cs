using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The parts of the ActiveX route that need no LabVIEW. A VI LabVIEW refuses to open arrives as
/// text, and the code in it is what turns "could not be read" into a verdict a caller can act on -
/// the user's bug report of 2026-10-12 got Error 74 back as `execState: null` with no reason.
/// </summary>
[Collection(OneGate)]
public sealed class LabViewComTests
{
    /// <summary>The tests that hold the ONE gate to LabVIEW for a while: side by side one would run out the budget of the other.</summary>
    internal const string OneGate = "one gate to LabVIEW";

    [Theory]
    [InlineData("LabVIEW could not open 'C:\\t\\x.vi': LabVIEW: (Hex 0x4A) Memory or data structure corrupt.", 74)]
    [InlineData("LabVIEW: (Hex 0x7) File not found. The file might be in a different location", 7)]
    [InlineData("LabVIEW returned no VI for 'C:\\t\\x.vi'.", 0)]
    public void TheErrorCodeIsReadOffTheMessage(string message, int code) =>
        Assert.Equal(code, LabViewCom.ErrorCodeOf(message));

    // Measured 2026-10-14: this 64-bit server asked COM with its own bitness and STARTED an
    // installed LabVIEW 2024 64-bit beside the running LabVIEW 2026 32-bit. The bitness asked for
    // is the newest running LabVIEW's.
    [Fact]
    public void ComIsAskedForTheBitnessOfTheNewestRunningLabView()
    {
        Assert.Equal(32, LabViewCom.ServerBitness([(2026, 32)]));
        Assert.Equal(64, LabViewCom.ServerBitness([(2024, 64)]));
        Assert.Equal(32, LabViewCom.ServerBitness([(2024, 64), (2026, 32)]));
        Assert.Equal(64, LabViewCom.ServerBitness([(2026, 64), (2020, 32)]));
        Assert.Null(LabViewCom.ServerBitness([]));
    }

    [Fact]
    public void TheActivationContextPinsTheServerBitnessOnlyWhenOneIsKnown()
    {
        Assert.Equal(0x40004u, LabViewCom.ActivationContext(32));   // LOCAL_SERVER | ACTIVATE_32_BIT_SERVER
        Assert.Equal(0x80004u, LabViewCom.ActivationContext(64));   // LOCAL_SERVER | ACTIVATE_64_BIT_SERVER
        Assert.Equal(0x4u, LabViewCom.ActivationContext(null));
    }

    /// <summary>
    /// Issue #275: a call that reached LabVIEW and timed out released the ActiveX gate, the
    /// cross-process turn and its place among the calls in flight AT ONCE, while its worker was
    /// still blocked inside COM - a second worker entered beside it, and a project close passed the
    /// overlap guard. Now all of them are held until the worker ends; a call refused meanwhile never
    /// started (comCallNotStarted, safe to repeat), and once the worker ends the next call runs.
    /// A barrier stands in for the blocked COM call.
    /// </summary>
    [Fact]
    public async Task A_dispatched_call_that_times_out_keeps_its_locks_until_its_worker_ends()
    {
        using var barrier = new ManualResetEventSlim(false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRan = false;
        LabViewCom.FakeApplication.Value = new object();
        try
        {
            var first = LabViewCom.WithLabViewAsync(_ => { entered.TrySetResult(); barrier.Wait(); return 1; }, 1, default);
            await entered.Task;
            var late = await Assert.ThrowsAsync<LabViewCom.ComException>(() => first);
            Assert.Equal("comCallTimedOut", late.Kind);
            Assert.Contains("DISPATCHED", late.Message);

            // the worker still counts as a call in flight: no project change under it
            Assert.Contains(LabViewCom.StillRunningCall,
                await CloseRefusalAsync() ?? "");

            // and no second worker enters beside it
            var refused = await Assert.ThrowsAsync<LabViewCom.ComException>(
                () => LabViewCom.WithLabViewAsync(_ => { secondRan = true; return 2; }, 1, default));
            Assert.Equal(LabViewCom.NotStarted, refused.Kind);
            Assert.False(secondRan);

            barrier.Set();
            Assert.Equal(3, await LabViewCom.WithLabViewAsync(_ => 3, 10, default));
            Assert.DoesNotContain(LabViewCom.StillRunningCall,
                await CloseRefusalAsync() ?? "");
        }
        finally
        {
            barrier.Set();
            LabViewCom.FakeApplication.Value = null;
        }
    }

    /// <summary>
    /// "Is the VI loaded? no - then write it" is one step only while no other call can load it: an operation
    /// started inside <see cref="LabViewCom.AloneAsync{T}"/> waits for its end, and the body's own run in it.
    /// </summary>
    [Fact]
    public async Task Nothing_else_reaches_LabVIEW_while_a_body_runs_alone()
    {
        LabViewCom.FakeApplication.Value = new object();
        try
        {
            var order = new List<string>();
            var inBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var alone = LabViewCom.AloneAsync(async () =>
            {
                await LabViewCom.WithLabViewAsync(_ => { order.Add("own"); return 0; }, 10, default);
                inBody.SetResult();
                await goOn.Task;
                order.Add("written");
                return 0;
            }, 10, default);
            await inBody.Task;
            var other = LabViewCom.WithLabViewAsync(_ => { order.Add("other"); return 0; }, 10, default);
            await Task.Delay(200);
            Assert.Equal(["own"], order);
            goOn.SetResult();
            await alone;
            await other;
            Assert.Equal(["own", "written", "other"], order);
        }
        finally { LabViewCom.FakeApplication.Value = null; }
    }

    /// <summary>What a project close would wait for now, or null.</summary>
    private static async Task<string?> CloseRefusalAsync()
    {
        var (place, refusal) = await ParallelCalls.Shared.EnterAsync("lvai_close_active_project", true, TimeSpan.Zero, default);
        place?.Dispose();
        return refusal;
    }

    /// <summary>A LabVIEW that ends while a call waits for its turn is not started again by that call (issue #329).</summary>
    [Fact]
    public async Task A_call_that_waited_asks_again_whether_LabVIEW_runs()
    {
        var gone = false;
        var ran = false;
        using var barrier = new ManualResetEventSlim(false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        LabViewCom.FakeApplication.Value = new object();
        LabViewCom.FakeGone.Value = () => gone ? "LabVIEW is not running." : null;
        try
        {
            var first = LabViewCom.WithLabViewAsync(_ => { entered.TrySetResult(); barrier.Wait(); return 1; }, 30, default);
            await entered.Task;
            var waiting = LabViewCom.WithLabViewAsync(_ => { ran = true; return 2; }, 30, default);
            gone = true;
            barrier.Set();
            await first;
            Assert.Equal("labviewNotRunning", (await Assert.ThrowsAsync<LabViewCom.ComException>(() => waiting)).Kind);
            Assert.False(ran);
            gone = false;       // and the refused call gave its turn back
            Assert.Equal(3, await LabViewCom.WithLabViewAsync(_ => 3, 10, default));
        }
        finally
        {
            barrier.Set();
            LabViewCom.FakeApplication.Value = null;
            LabViewCom.FakeGone.Value = null;
        }
    }
}
