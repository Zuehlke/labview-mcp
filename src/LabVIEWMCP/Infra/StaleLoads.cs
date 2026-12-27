namespace LabVIEWMcp.Infra;

/// <summary>
/// LabVIEW TAKES A REWRITTEN VI FOR THE ONE IT LOADED BEFORE when the file has the SAME SIZE and a
/// write time within about 15 s of that one - although the VI is no longer in memory. Measured
/// 2026-12-15 on LabVIEW 2026 with two versions of one VI, both 12410 bytes: 0, 1, 3, 6, 10, 14 s
/// and -3 s apart it went on serving the first, at 17, 20, 30, 60 s and -20 s it loaded the second.
/// Three lvai_set_constant calls (2, 3, 5) answered ok and every run between them returned 1; a
/// generated VI was measured and drawn as it was before its layout. docs/labview-state.md 6.
///
/// So every state of a file LabVIEW may have loaded through us is noted, and a file that now has
/// the size of a noted state and a time too near to it gets its WRITE TIME moved on. The content is
/// never touched. A file whose size changed is loaded again anyway and keeps its time.
///
/// The recent states are on disk too (<see cref="SharedState"/>) since 2026-12-16: LabVIEW remembers
/// what ANOTHER process loaded just as well, and the command line edits and runs in two processes.
/// </summary>
internal static class StaleLoads
{
    /// <summary>Stale at 14 s, loaded again at 17 s; with room for a slower comparison.</summary>
    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(20);

    private const int StatesKept = 32;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, List<(long Size, DateTime Written)>> Noted =
        new(StringComparer.OrdinalIgnoreCase);

    private const string SharedName = "stale-loads";

    /// <summary>A state written longer ago cannot be near a write that happens now.</summary>
    private static readonly TimeSpan Shared = TimeSpan.FromMinutes(10);
    private static DateTime _read;

    internal sealed record Loaded(string Path, long Size, DateTime Written);

    /// <summary>LabVIEW may hold, or is about to load, this file as it is now. Settled first, so the
    /// state noted is the one LabVIEW gets.</summary>
    public static void Note(string? path)
    {
        if (Normal(path) is not { } full) return;
        lock (Gate)
        {
            Adopt();
            Settle(full);
            if (State(full) is not { } now) return;
            if (!Noted.TryGetValue(full, out var states)) Noted[full] = states = [];
            if (states.Contains(now)) return;
            states.Add(now);
            if (states.Count > StatesKept) states.RemoveAt(0);
            Share(new Loaded(full, now.Size, now.Written));
        }
    }

    /// <summary>Every noted file: a VI loads its subVIs too, and the edited one may be one of those.</summary>
    public static void SettleAll()
    {
        lock (Gate)
        {
            Adopt();
            foreach (var path in Noted.Keys) Settle(path);
        }
    }

    /// <summary>The states other processes noted since this one last looked; a file stat when none did.</summary>
    private static void Adopt()
    {
        var stamp = SharedState.Stamp(SharedName);
        if (stamp == _read) return;
        _read = stamp;
        foreach (var s in SharedState.Read<List<Loaded>>(SharedName) ?? [])
        {
            if (!Noted.TryGetValue(s.Path, out var states)) Noted[s.Path] = states = [];
            if (!states.Contains((s.Size, s.Written))) states.Add((s.Size, s.Written));
        }
    }

    private static void Share(Loaded state)
    {
        var since = DateTime.UtcNow - Shared;
        if (state.Written < since) return;
        SharedState.Update<List<Loaded>>(SharedName, was =>
            [.. (was ?? []).Where(s => s.Written >= since && s != state), state]);
    }

    /// <summary>For tests: forget what this process holds, as a new one would.</summary>
    internal static void ForgetMemory()
    {
        lock (Gate) { Noted.Clear(); _read = default; }
    }

    /// <summary>
    /// A VI whose OWN bytes stay while something it links to changed so that LabVIEW must check it anew:
    /// its write time is moved on, or LabVIEW serves the copy it checked before (measured 2026-12-24: the
    /// caller of a method made public stayed eBad until its time moved; the class's own time did
    /// nothing). False when the file could not be touched.
    /// </summary>
    public static bool Refresh(string path)
    {
        try
        {
            var was = File.GetLastWriteTimeUtc(path);
            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(path, (now - was).Duration() > Window ? now : was + Window + TimeSpan.FromSeconds(1));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        lock (Gate) { Settle(path); }
        return true;
    }

    private static void Settle(string full)
    {
        if (!Noted.TryGetValue(full, out var states) || State(full) is not { } now || states.Contains(now)) return;
        var written = now.Written;
        // moved past EVERY noted state it is too near to; each move can bring it near the next one
        for (var i = 0; i <= states.Count; i++)
        {
            var near = states.Where(s => s.Size == now.Size && (s.Written - written).Duration() <= Window).ToList();
            if (near.Count == 0) break;
            written = near.Max(s => s.Written) + Window + TimeSpan.FromSeconds(1);
        }
        if (written == now.Written) return;
        try { File.SetLastWriteTimeUtc(full, written); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static (long Size, DateTime Written)? State(string full)
    {
        // The list outlives the call that noted a file. One on a share only THAT call named was settled
        // in it, and is neither opened nor reported by the next one (2026-12-16: the run of a local VI
        // answered `networkPathsNotOpened` with a VI of two calls before).
        if (!NetworkPaths.MayOpen(full)) return null;
        try
        {
            var file = File.Info(full);
            return file.Exists ? (file.Length, file.LastWriteTimeUtc) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? Normal(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1000 || path.IndexOf('\n') >= 0) return null;
        if (!path.EndsWith(".vi", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".ctl", StringComparison.OrdinalIgnoreCase)
            && !path.EndsWith(".vim", StringComparison.OrdinalIgnoreCase)) return null;
        try { return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null; }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }
}
