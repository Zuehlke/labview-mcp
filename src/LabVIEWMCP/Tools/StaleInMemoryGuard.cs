using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Refuses to regenerate a VI whose path LabVIEW holds in memory (<c>staleInMemory</c>), before
/// anything is written.
///
/// WHY. Issue #163 (2026-11-28): on the pylabview backend the composer writes the file without
/// LabVIEW, and every later step of lvai_generate_vi - executability, layout, panel clean-up, icon -
/// opens the VI BY PATH through LabVIEW. With the old VI of that path still in memory LabVIEW hands
/// out that copy, and the saving steps wrote it over the file just regenerated: twice in one build,
/// repaired by a hand-built `Revert VI` helper or a LabVIEW restart. NI's converter refuses the same
/// case itself (Error 1357), so only the composer route needs this.
///
/// It applies where a CLIENT asks to generate (lvai_generate_vi, lvai_generate_vis,
/// lvai_convert_aixml_to_vi called directly). Server tools that regenerate a VI inside their own
/// close-and-reopen choreography are not checked here. Nothing can be in memory when no LabVIEW
/// runs, and a reading that fails does not block: the guard is a protection, not a precondition.
/// </summary>
internal sealed class StaleInMemoryGuard(LvaiConnection connection)
{
    /// <summary>For tests: what LabVIEW holds, by path, in place of the helper run.</summary>
    internal static Func<Task<Dictionary<string, (string Context, bool Modified)>?>>? Override { get; set; }

    /// <summary>What LabVIEW holds, for a tool that writes files WITHOUT LabVIEW (the layout's file
    /// route). <paramref name="Read"/> false: the reading failed or did not answer in time, and
    /// nothing is known. No LabVIEW running is a reading: nothing is held.</summary>
    internal sealed record Reading(bool Read, IReadOnlyDictionary<string, (string Context, bool Modified)> Held)
    {
        internal static readonly Reading Nothing =
            new(true, new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));
        internal static readonly Reading Unknown = Nothing with { Read = false };
    }

    /// <summary>
    /// One reading of LabVIEW's memory, bounded by <paramref name="withinSeconds"/>: a caller that
    /// must not be held up (a generate step) gets <see cref="Reading.Unknown"/> instead of waiting.
    /// </summary>
    internal async Task<Reading> ReadingAsync(int withinSeconds, CancellationToken ct)
    {
        if (Override is null && LabViewCom.NotReady() is not null) return Reading.Nothing;
        try
        {
            var reading = Override?.Invoke()
                          ?? new LabViewStateTools(connection).PathsInMemoryAsync(withinSeconds, ct);
            var done = await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(withinSeconds), ct));
            if (done != reading) return Reading.Unknown;
            return await reading is { } held ? new Reading(true, held) : Reading.Unknown;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Reading.Unknown;
        }
    }

    /// <summary>The refusal for <paramref name="viPaths"/>, or null when none of them is held.</summary>
    internal async Task<string?> RefusalAsync(IEnumerable<string> viPaths, int timeoutSeconds, CancellationToken ct)
    {
        var existing = viPaths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (existing.Count == 0) return null;   // a new file has no old copy
        if (Override is null && LabViewCom.NotReady() is not null) return null;

        var held = await (Override?.Invoke()
                          ?? new LabViewStateTools(connection).PathsInMemoryAsync(Math.Min(timeoutSeconds, 60), ct));
        if (held is null) return null;
        var stale = existing.Where(held.ContainsKey).ToList();
        if (stale.Count == 0) return null;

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
