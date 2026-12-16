namespace LabVIEWMcp.Infra;

/// <summary>
/// VIs whose source-only strip was DEFERRED because several agents shared LabVIEW at the time
/// (<see cref="ParallelCalls.ProjectChangeRefusalFromInside"/>): the strip is a pylabview edit and
/// needs the project closed, and closing it under other agents raised a modal dialog that stalled
/// every agent (cold ATM build, 2026-11-18). Each entry names the project it belongs to; the next
/// close of that project - the orchestrator's, after the wave - strips them
/// (<c>lvai_close_active_project</c>, `deferredSourceOnly`). On disk too (<see cref="SharedState"/>)
/// since 2026-12-16, for a day, because that close may come from another process; until then a
/// restart lost the list and the VI kept its compiled code.
/// </summary>
internal static class DeferredSourceOnly
{
    private const string Name = "deferred-source-only";
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Entry> Pending = new(StringComparer.OrdinalIgnoreCase);

    internal sealed record Entry(string Vi, string Project, DateTime AddedUtc);

    internal static void Add(string viPath, string projectPath)
    {
        var entry = new Entry(Path.GetFullPath(viPath), Path.GetFullPath(projectPath), DateTime.UtcNow);
        lock (Gate) Pending[entry.Vi] = entry;
        SharedState.Update<List<Entry>>(Name, was => [.. Fresh(was).Where(e => !Same(e.Vi, entry.Vi)), entry]);
    }

    /// <summary>The VIs deferred for this project, removed from the list.</summary>
    internal static IReadOnlyList<string> Take(string projectPath)
    {
        var project = Path.GetFullPath(projectPath);
        List<string> mine;
        lock (Gate)
        {
            mine = Pending.Values.Where(e => Same(e.Project, project)).Select(e => e.Vi).ToList();
            foreach (var vi in mine) Pending.Remove(vi);
        }
        SharedState.Update<List<Entry>>(Name, was =>
        {
            if (was is null) return null;
            mine.AddRange(Fresh(was).Where(e => Same(e.Project, project)).Select(e => e.Vi));
            return Fresh(was).Where(e => !Same(e.Project, project)).ToList();
        });
        return mine.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Whether this VI's strip is still pending - its compiled code is expected, for now.</summary>
    internal static bool IsPending(string viPath)
    {
        var vi = Path.GetFullPath(viPath);
        lock (Gate)
            if (Pending.ContainsKey(vi)) return true;
        return Fresh(SharedState.Read<List<Entry>>(Name)).Any(e => Same(e.Vi, vi));
    }

    /// <summary>For tests: forget everything.</summary>
    internal static void Clear()
    {
        ForgetMemory();
        SharedState.Update<List<Entry>>(Name, _ => []);
    }

    /// <summary>For tests: forget what this process holds, as a new one would.</summary>
    internal static void ForgetMemory()
    {
        lock (Gate) Pending.Clear();
    }

    private static IEnumerable<Entry> Fresh(List<Entry>? entries) =>
        (entries ?? []).Where(e => DateTime.UtcNow - e.AddedUtc < SharedState.Forget);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
