using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Does LabVIEW hold a <c>.lvclass</c> or <c>.lvlib</c> in memory? Asked before an owner file is
/// written WITHOUT LabVIEW: a held owner is saved again by LabVIEW later (a project close saves
/// it) and that save would write the old state back.
///
/// Two readings, both report-only when they cannot run: the paths LabVIEW holds (the owner, or a
/// member VI - loading a class loads every member), and the ACTIVE project's own items (a project
/// loads the libraries it lists without loading their VIs).
/// </summary>
internal sealed class OwnerMemoryGuard
{
    /// <summary>For tests: the active project's path in place of the helper run (null: none).</summary>
    internal static Func<Task<string?>>? ActiveProjectOverride { get; set; }

    internal sealed record Verdict(bool Held, string? Reason, string Check);

    /// <summary>For tests: whether agents are at work, in place of <see cref="ParallelCalls"/>.</summary>
    internal static Func<bool>? AgentsAtWorkOverride { get; set; }

    internal static bool AgentsAtWork => AgentsAtWorkOverride?.Invoke()
        // a test that stands in for LabVIEW stands alone: the calls of other tests are no agents
        ?? (StaleInMemoryGuard.Override is null && ParallelCalls.Shared.ReasonToDefer() is not null);

    /// <summary>How long a passing hold is waited out, and how often it is looked at.</summary>
    internal static (TimeSpan Most, TimeSpan Between) PassingHold { get; set; } =
        (TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1));

    /// <summary>
    /// The verdict, after waiting out a hold that is about to pass: ANOTHER AGENT'S call has a member
    /// loaded - it reads its execution state, runs its tests - and no active project lists the owner, so it
    /// goes with that call. Measured 2026-12-25 (ATM run 43): lvai_set_class_description took such a hold for a
    /// reason to go through LabVIEW, which needs a project no agent may open (`noActiveProject`); 7 s after that
    /// answer the class was free and the file route wrote it. With no agents at work nothing is waited for.
    /// </summary>
    internal async Task<Verdict> CheckAsync(OwnerFile owner, int timeoutSeconds, CancellationToken ct)
    {
        var verdict = await ReadAsync(owner, timeoutSeconds, ct);
        if (!verdict.Held || !AgentsAtWork) return verdict;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (verdict.Held && clock.Elapsed < PassingHold.Most)
        {
            if (await ActiveProjectAsync(timeoutSeconds, ct) is { Length: > 0 } project && Lists(project, owner.Path))
                return verdict;
            await Task.Delay(PassingHold.Between, ct);
            verdict = await ReadAsync(owner, timeoutSeconds, ct);
        }
        return verdict;
    }

    /// <summary>
    /// LabVIEW's route, chosen by DEFAULT because the owner was held, found no active project: nothing was
    /// changed and the caller asked for neither. The owner is looked at once more - free, it is written into the
    /// file; still held, the answer says what holds it instead of asking for a project. Any other answer
    /// is handed back as it is.
    /// </summary>
    internal async Task<string> WithoutProjectAsync(string answer, OwnerFile owner, string? route, string? projectPath,
        Func<string, string> writeFile, int timeoutSeconds, CancellationToken ct)
    {
        if (route is { Length: > 0 } || projectPath is { Length: > 0 }
            || System.Text.Json.Nodes.JsonNode.Parse(answer)?["errorKind"]?.ToString() != "noActiveProject")
            return answer;
        var now = await CheckAsync(owner, timeoutSeconds, ct);
        return now.Held
            ? Json.Error("ownerInMemory",
                now.Reason + " No project is active, so LabVIEW's route cannot reach it, and a change to the file " +
                "would be lost with LabVIEW's next save. Nothing was written. Call again when what holds it is done " +
                "(another agent's run, an open window); whoever may open the project can pass projectPath.",
                new { ownerPath = owner.Path })
            : writeFile(now.Check);
    }

    private static async Task<string?> ActiveProjectAsync(int timeoutSeconds, CancellationToken ct)
    {
        if (ActiveProjectOverride is not null) return await ActiveProjectOverride();
        if (StaleInMemoryGuard.Override is not null) return null;
        var (active, _, path) = await new ActionTools().ProjectIsActiveAsync(Math.Min(timeoutSeconds, 60), ct);
        return active is true ? path : null;
    }

    private static async Task<Verdict> ReadAsync(OwnerFile owner, int timeoutSeconds, CancellationToken ct)
    {
        var running = StaleInMemoryGuard.Override is not null || LabViewCom.NotReady() is null;
        if (!running) return new Verdict(false, null, "noLabVIEW");

        var reading = await new StaleInMemoryGuard().ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
        var paths = new[] { owner.Path }.Concat(owner.Items.Select(i => i.ResolvedPath).OfType<string>());
        var held = paths.FirstOrDefault(reading.Held.ContainsKey);
        if (held is not null)
            return new Verdict(true, $"LabVIEW holds '{held}' in memory ({reading.Held[held].Context} instance).",
                               "read");

        var project = await ActiveProjectAsync(timeoutSeconds, ct);
        if (project is { Length: > 0 } && Lists(project, owner.Path))
            return new Verdict(true, $"The active project '{project}' lists it, so LabVIEW has it loaded.",
                               reading.Read ? "read" : "projectOnly");
        return new Verdict(false, null, reading.Read ? "read" : "notRead");
    }

    /// <summary>
    /// Whether the .lvproj holds <paramref name="ownerPath"/>: an item naming it, or an
    /// AUTO-POPULATING folder (a <c>Folder</c> with a <c>URL</c>, <c>NI.DISK</c> true) at or above
    /// it - such a folder is one <c>Item</c> with no children in the file, and LabVIEW loads every
    /// library under it, subfolders included. Until 2026-12-11 only a named item counted: with
    /// the library in such a folder the file route was taken and LabVIEW's next save of the
    /// library wrote the old member list back (issue #199).
    /// </summary>
    internal static bool Lists(string projectPath, string ownerPath) =>
        ProjectMembership.Lists(projectPath, ownerPath);
}
