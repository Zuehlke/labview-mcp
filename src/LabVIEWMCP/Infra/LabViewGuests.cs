using System.Diagnostics;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A call that may go in DURING A SCENARIO'S OWN WAIT. <paramref name="Kind"/> names what it does, so that how long
/// it takes is known from the ones before. <paramref name="Stands"/> says whether the answer is one the running VI
/// had no part in; one that is not is thrown away, and the call waits for the scenario's end like any other.
/// </summary>
internal sealed record Brief<T>(string Kind, Func<T, bool> Stands);

/// <summary>
/// Who goes in while a scenario of lvai_running_vi only waits (<see cref="LabViewCom.Turn.LendAsync"/>).
///
/// WHY. A scenario keeps LabVIEW to itself for up to 30 s, and most of that is its own `wait`: in ATM run cold-17 two
/// drives held it 52 s, 17 s of one of them waits, and calls of other agents that take a fraction of a second waited 41 to 61 s.
///
/// WHAT GOES IN is decided from what is known, not guessed: only a call that says it is brief (a state read, a
/// print, a look at the memory, a file written unless it is held - never a run of the user's VI), only of a kind measured
/// at least <see cref="MinSamples"/> times, and only when the LONGEST of those, half as much again, fits into the
/// wait before its <see cref="Tail"/>. Nothing here knows an application or a fixed time of one.
/// docs/running-vi.md.
/// </summary>
internal static class LabViewGuests
{
    /// <summary>A wait shorter than this is not worth a look at the queue.</summary>
    internal const int MinWaitMs = 1000;
    internal const int MinSamples = 3;
    private const int Remembered = 16;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Queue<long>> Took = new(StringComparer.Ordinal);
    private static readonly List<Guest> Waiting = [];
    private static TaskCompletionSource _arrival = NewSignal();

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The end of a wait nobody is let into: what the VI does just before the next step must find LabVIEW free.</summary>
    internal static int Tail(int waitMs) => Math.Max(500, waitMs / 4);

    /// <summary>One operation of <paramref name="kind"/> took this long INSIDE LabVIEW, its queueing not counted.</summary>
    internal static void Note(string kind, long ms)
    {
        lock (Gate)
        {
            if (!Took.TryGetValue(kind, out var seen)) Took[kind] = seen = new Queue<long>();
            seen.Enqueue(ms);
            while (seen.Count > Remembered) seen.Dequeue();
        }
    }

    /// <summary>What an operation of this kind is reckoned with, or null when too few were measured.</summary>
    internal static long? Estimate(string kind)
    {
        lock (Gate)
            return Took.TryGetValue(kind, out var seen) && seen.Count >= MinSamples ? seen.Max() * 3 / 2 + 50 : null;
    }

    /// <summary>A call in the queue that may go in early.</summary>
    internal sealed class Guest(string kind)
    {
        internal string Kind => kind;
        private readonly TaskCompletionSource _letIn = NewSignal();
        private readonly TaskCompletionSource _left = NewSignal();
        internal Task LetIn => _letIn.Task;
        internal Task Left => _left.Task;
        internal bool Open() => _letIn.TrySetResult();
        /// <summary>Out of the queue; false when it was let in already and has to <see cref="Leave"/>.</summary>
        internal bool Withdraw()
        {
            lock (Gate) return Waiting.Remove(this);
        }
        internal void Leave() => _left.TrySetResult();
    }

    internal static Guest Arrive(string kind)
    {
        var guest = new Guest(kind);
        lock (Gate)
        {
            Waiting.Add(guest);
            var signal = _arrival;
            _arrival = NewSignal();
            signal.TrySetResult();
        }
        return guest;
    }

    /// <summary>The first in the queue that fits into <paramref name="ms"/>, taken out of it and let in; else what to wait for.</summary>
    private static (Guest? Guest, Task Arrival) Next(long ms)
    {
        lock (Gate)
        {
            var guest = Waiting.FirstOrDefault(g => Estimate(g.Kind) is { } takes && takes <= ms);
            if (guest is null) return (null, _arrival.Task);
            Waiting.Remove(guest);
            guest.Open();
            return (guest, _arrival.Task);
        }
    }

    /// <summary>
    /// <paramref name="waitMs"/> of waiting, with guests let in one after the other. Answers how many went in and,
    /// when the last is not out by the end, that one - the caller must not touch LabVIEW before it has left.
    /// </summary>
    internal static async Task<(int LetIn, Task? StillIn)> WaitAsync(int waitMs, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        long Left() => Math.Max(0, waitMs - clock.ElapsedMilliseconds);
        var letIn = 0;
        while (waitMs >= MinWaitMs && Left() > Tail(waitMs))
        {
            var (guest, arrival) = Next(Left() - Tail(waitMs));
            if (guest is null)
            {
                // what fits can only get less, so only a new arrival is worth another look
                await Task.WhenAny(arrival, Task.Delay((int)Math.Max(1, Left() - Tail(waitMs)), ct));
                ct.ThrowIfCancellationRequested();
                continue;
            }
            letIn++;
            await Task.WhenAny(guest.Left, Task.Delay((int)Left(), ct));
            ct.ThrowIfCancellationRequested();
            if (!guest.Left.IsCompleted) return (letIn, guest.Left);
        }
        // the rest by the clock: a Task.Delay may end a few ms early
        while (Left() is > 0 and var rest) await Task.Delay((int)rest, ct);
        return (letIn, null);
    }

    /// <summary>TEST HOOK: nothing measured, nobody waiting.</summary>
    internal static void Forget()
    {
        lock (Gate) { Took.Clear(); Waiting.Clear(); }
    }
}
