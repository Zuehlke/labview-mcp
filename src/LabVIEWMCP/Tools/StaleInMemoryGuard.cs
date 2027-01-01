using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Refuses to regenerate a VI whose path LabVIEW holds in memory (<c>staleInMemory</c>), before
/// anything is written.
///
/// WHY. Issue #163 (2026-11-28): the pylabview composer writes the file without
/// LabVIEW, and every later step of lvai_generate_vi - executability, layout, panel clean-up, icon -
/// opens the VI BY PATH through LabVIEW. With the old VI of that path still in memory LabVIEW hands
/// out that copy, and the saving steps wrote it over the file just regenerated: twice in one build,
/// repaired by a hand-built `Revert VI` helper or a LabVIEW restart.
///
/// It applies where a CLIENT asks to generate (lvai_generate_vi, lvai_generate_vis,
/// lvai_convert_aixml_to_vi called directly). Server tools that regenerate a VI inside their own
/// close-and-reopen choreography are not checked here. Nothing can be in memory when no LabVIEW
/// runs, and a reading that fails does not block: the guard is a protection, not a precondition.
///
/// CHECKED AGAIN WHERE THE FILE IS WRITTEN (<see cref="WriteUnlessHeldAsync"/>, 2026-12-26). Composing
/// takes seconds, and a call beside it can load the VI in them: a drive started the application's main
/// VI between the check and the write, the file was replaced under the loaded subVI, and the next step
/// raised "has changed on disk since last saved or loaded by LabVIEW" - modal, every call waiting
/// (docs/labview-state.md 9).
/// </summary>
internal sealed class StaleInMemoryGuard
{
    /// <summary>For tests: what LabVIEW holds, by path, in place of the helper run.</summary>
    internal static Func<Task<Dictionary<string, (string Context, bool Modified)>?>>? Override { get; set; }

    /// <summary>What LabVIEW holds, for a tool that writes files WITHOUT LabVIEW (the layout's file
    /// route). <paramref name="Read"/> false: the reading failed or did not answer in time, and
    /// nothing is known. No LabVIEW running is a reading: nothing is held.</summary>
    internal sealed record Reading(bool Read, IReadOnlyDictionary<string, (string Context, bool Modified)> Held)
    {
        /// <summary><see cref="LabViewCom.Activity"/> before the reading: the same number later says
        /// that nothing of ours can have loaded a VI since.</summary>
        internal long Activity { get; init; } = LabViewCom.Activity;

        // new each time: the number above belongs to the moment
        internal static Reading Nothing =>
            new(true, new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));
        internal static Reading Unknown => Nothing with { Read = false };
    }

    /// <summary>
    /// A VI this flow writes NEW and lets LabVIEW open only after its last step: LabVIEW cannot hold it, so
    /// asking is only waiting. The closing step's test runner took 19 s instead of 4 because each of its file
    /// steps waited for the library being written in LabVIEW beside it (2026-12-31).
    /// </summary>
    internal static readonly AsyncLocal<string?> NeverOpened = new();

    private static bool IsNeverOpened(string? path) => path is not null && NeverOpened.Value is { } fresh
        && Path.GetFullPath(path).Equals(Path.GetFullPath(fresh), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// One reading of LabVIEW's memory, bounded by <paramref name="withinSeconds"/>: a caller that
    /// must not be held up (a generate step) gets <see cref="Reading.Unknown"/> instead of waiting.
    /// </summary>
    /// <param name="about">The one file the caller will look up, when it looks up no other: such a reading may be
    /// taken during a scenario's wait.</param>
    internal async Task<Reading> ReadingAsync(int withinSeconds, CancellationToken ct, string? about = null)
    {
        if (IsNeverOpened(about) || Override is null && LabViewCom.NotReady() is not null) return Reading.Nothing;
        var activity = LabViewCom.Activity;
        try
        {
            var reading = Override?.Invoke()
                          ?? new LabViewStateTools().PathsInMemoryAsync(withinSeconds, ct, about is null ? null : [about]);
            var done = await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(withinSeconds), ct));
            if (done != reading) return Reading.Unknown;
            return await reading is { } held ? new Reading(true, held) { Activity = activity } : Reading.Unknown;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Reading.Unknown;
        }
    }

    /// <summary>The refusal for <paramref name="viPaths"/>, or null when none of them is held.</summary>
    internal async Task<string?> RefusalAsync(IEnumerable<string> viPaths, int timeoutSeconds, CancellationToken ct) =>
        (await CheckAsync(viPaths, timeoutSeconds, ct)).Refusal;

    /// <summary>The same, with what the write is to be checked against (<see cref="Composing"/>).</summary>
    internal async Task<(string? Refusal, Watch Watch)> CheckAsync(IEnumerable<string> viPaths, int timeoutSeconds, CancellationToken ct)
    {
        var watched = viPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Path.GetFullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // before the reading, so that whatever runs beside it counts as after it
        var activity = LabViewCom.Activity;
        var refusal = await RefusalCoreAsync(watched, timeoutSeconds, ct);
        return (refusal, new Watch(Reading.Nothing with { Activity = activity }, watched));
    }

    /// <summary>Files of one flow that are not to be written under a copy LabVIEW holds, and the reading
    /// that found none of them held.</summary>
    internal sealed record Watch(Reading Since, IReadOnlySet<string> Paths)
    {
        internal static Watch Of(Reading since, string path) =>
            new(since, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(path) });
    }

    /// <summary>Asked by the COMPOSER where it puts the finished VI in place: set by the client's generate
    /// tools for the VIs they name, never for the server's own helpers.</summary>
    internal static readonly AsyncLocal<Watch?> Composing = new();

    /// <summary>Asked by pylv_rebuild's body for the VI a FILE ROUTE is rewriting: set by the layout.</summary>
    internal static readonly AsyncLocal<Watch?> Rebuilding = new();

    /// <summary>How long a compose waits for LabVIEW to let go of the VI: a call beside it that reads a
    /// caller's state holds it for a moment, a running application until it is stopped.</summary>
    internal static TimeSpan ReleaseWait { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// <paramref name="write"/> puts the new file in place, unless LabVIEW holds <paramref name="path"/> by
    /// now: then nothing is written and the answer says where it is held. Asking and writing are one step
    /// (<see cref="LabViewCom.AloneAsync{T}"/>). LabVIEW is only read again when it did something since
    /// <paramref name="since"/>; a reading that fails does not block, as everywhere in this class.
    /// </summary>
    internal static async Task<(string Context, bool Modified)?> WriteUnlessHeldAsync(
        string path, Reading since, Action write, int timeoutSeconds, CancellationToken ct,
        TimeSpan waitForRelease = default)
    {
        var full = Path.GetFullPath(path);
        if (IsNeverOpened(full)) { write(); return null; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        async Task<(string, bool)?> OnceAsync()
        {
            if (File.Exists(full) && since.Activity != LabViewCom.Activity)
            {
                var now = await new StaleInMemoryGuard().ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
                if (now.Held.TryGetValue(full, out var where)) return where;
            }
            write();
            return null;
        }
        while (true)
        {
            (string, bool)? held;
            if (Override is not null || LabViewCom.NotReady() is not null) held = await OnceAsync();
            else
                try { held = await LabViewCom.AloneAsync(OnceAsync, timeoutSeconds, ct, new Brief<(string, bool)?>("file write", h => h is null)); }
                catch (LabViewCom.ComException e) when (e.Kind == LabViewCom.NotStarted) { write(); return null; }
            if (held is null || clock.Elapsed >= waitForRelease) return held;
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        }
    }

    /// <summary>How a file route's refusal names it.</summary>
    internal static string LoadedMeanwhile((string Context, bool Modified) where) =>
        $"LabVIEW loaded the VI while it was being edited ({where.Context} instance" +
        (where.Modified ? ", with UNSAVED changes" : "") + "); nothing was written";

    private async Task<string?> RefusalCoreAsync(IEnumerable<string> viPaths, int timeoutSeconds, CancellationToken ct)
    {
        var existing = viPaths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (existing.Count == 0) return null;   // a new file has no old copy
        if (Override is null && LabViewCom.NotReady() is not null) return null;

        var held = await (Override?.Invoke()
                          ?? new LabViewStateTools().PathsInMemoryAsync(Math.Min(timeoutSeconds, 60), ct, existing));
        if (held is null) return null;
        var stale = existing.Where(held.ContainsKey).ToList();
        return stale.Count == 0 ? null : RefusalJson(stale, held);
    }

    /// <summary><c>staleInMemory</c> for the paths LabVIEW holds.</summary>
    internal static string RefusalJson(IReadOnlyList<string> stale, IReadOnlyDictionary<string, (string Context, bool Modified)> held)
    {
        var modified = stale.Where(p => held[p].Modified).ToList();
        return Json.Error("staleInMemory",
            "LabVIEW holds " + (stale.Count == 1 ? $"'{stale[0]}'" : $"{stale.Count} of these VIs") +
            " in memory. Nothing was written. Regenerated under a loaded copy, the file is replaced on " +
            "disk while LabVIEW keeps serving the OLD VI, and the generate steps that open it by path " +
            "(executability, layout, icon) read that copy and save it over the new file (issue #163). " +
            "Release it first: lvai_close_active_project when it was opened through a project (a VI " +
            "a project's open caller holds stays loaded until the project closes), lvai_close_vi for " +
            "a VI opened on its own, or restart LabVIEW; then call again." +
            (modified.Count > 0
                ? " The copy in memory has UNSAVED changes, which a close will ask about - decide " +
                  "whether they matter before discarding them."
                : ""),
            new
            {
                staleInMemory = stale.Select(p => new { path = p, context = held[p].Context, unsavedChanges = held[p].Modified }),
                nothingWritten = true,
            });
    }
}
