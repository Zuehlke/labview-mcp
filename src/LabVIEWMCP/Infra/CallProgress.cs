using System.Text.Json.Nodes;

namespace LabVIEWMcp.Infra;

/// <summary>
/// How far a running tool call has got - written by the tool as it goes, read by
/// <see cref="LateCalls"/> when the call answers <c>stillRunning</c> and by <c>lvai_job_status</c>.
///
/// WHY. Issue #163 (2026-11-28): one <c>lvai_add_to_library</c> answered <c>stillRunning</c> six
/// times and one <c>lvai_run_lunit_tests</c> eight times, each with nothing but the seconds it had
/// run. Nobody could tell a slow call from a stuck one, and the add_to_library was in fact opening
/// 2 000 vendor VIs to save them for six minutes - one progress line would have shown it.
///
/// A tool reports through the static methods; outside a call (a test, a nested helper with no
/// late-call wrapper) they do nothing. <see cref="Item"/> is the outer loop - what, how many of how
/// many, which one now - and clears <see cref="Stage"/>; <see cref="Stage"/> is the step inside it,
/// so a batch tool calling another tool keeps its own count.
/// </summary>
internal sealed class CallProgress
{
    internal static readonly AsyncLocal<CallProgress?> Current = new();

    private readonly object gate = new();
    private string? step, stage, current;
    private int? done, total;
    private DateTimeOffset updated = DateTimeOffset.Now;

    /// <summary>Called after every change, outside the lock; LateCalls writes the job file with it.</summary>
    internal Action? Changed { get; set; }

    /// <summary>The outer loop: <paramref name="done"/> of <paramref name="total"/> finished, <paramref name="current"/> in work.</summary>
    internal static void Item(string step, int done, int total, string? current = null) =>
        Current.Value?.Set(p => { p.step = step; p.done = done; p.total = total; p.current = current; p.stage = null; });

    /// <summary>A step with no count: the whole call's when no <see cref="Item"/> was reported, else the item's.</summary>
    internal static void Stage(string stage) =>
        Current.Value?.Set(p =>
        {
            if (p.total is null && p.step is null) p.step = stage;
            else p.stage = stage;
        });

    private void Set(Action<CallProgress> change)
    {
        lock (gate)
        {
            change(this);
            updated = DateTimeOffset.Now;
        }
        try { Changed?.Invoke(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The progress as the job file keeps it - <see cref="ToJson"/> with the time of the last change
    /// instead of its age, which <see cref="FromDisk"/> turns back into an age.
    /// </summary>
    internal string? ToDisk()
    {
        DateTimeOffset at;
        lock (gate) at = updated;
        if (ToJson() is not { } o) return null;
        o.Remove("updatedSecondsAgo");
        o["updatedUtc"] = at.UtcDateTime.ToString("o");
        return o.ToJsonString();
    }

    /// <summary>A job file's progress with its age as of now; null for none or an unreadable one.</summary>
    internal static JsonObject? FromDisk(string? text)
    {
        if (text is null) return null;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject o) return null;
            if (o["updatedUtc"]?.GetValue<string>() is { } u && DateTimeOffset.TryParse(u, out var at))
            {
                o.Remove("updatedUtc");
                o["updatedSecondsAgo"] = Math.Round((DateTimeOffset.Now - at).TotalSeconds, 1);
            }
            return o;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>The progress as an answer shows it, or null when the tool reported none.</summary>
    internal JsonObject? ToJson()
    {
        lock (gate)
        {
            if (step is null && stage is null) return null;
            var o = new JsonObject();
            if (step is not null) o["step"] = step;
            if (total is { } t) { o["done"] = done ?? 0; o["total"] = t; }
            if (current is not null) o["current"] = current;
            if (stage is not null) o["stage"] = stage;
            o["updatedSecondsAgo"] = Math.Round((DateTimeOffset.Now - updated).TotalSeconds, 1);
            return o;
        }
    }
}
