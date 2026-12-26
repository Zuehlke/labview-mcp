using System.Diagnostics;

namespace LabVIEWMcp.Infra;

/// <summary>
/// What the server knows of a VI that its FILE does not say: that LabVIEW read it as BROKEN, and that
/// it is being generated right now. For lvai_check_build_contract `mode=callees`, which reads files only.
///
/// MEASURED 2026-12-25 (ATM run 43): a class method was written with an undefined Formula Node function.
/// lvai_generate_vi answered `executable: false`, but the file was no stub and had the contract's pane, so
/// in the same second every waiting agent got `ready`: 13 failed test cases and one refused run, each of
/// them examined and repeated.
///
/// A verdict belongs to the file AS IT WAS READ (its write time). A file written since is unknown again and
/// counts as before; a later reading that it runs drops the verdict. On disk (<see cref="SharedState"/>),
/// for the command line's processes. A generation of a process that is gone does not count.
/// </summary>
internal static class ViVerdicts
{
    internal sealed record Broken(string Path, DateTime Written, DateTime At);
    internal sealed record Work(string Id, string Path, int Pid, DateTime Since);
    internal sealed record Known(List<Broken> Broken, List<Work> Work);

    private const string Name = "vi-verdicts";

    /// <summary>
    /// The entries of the call that is running: a batch marks all its VIs until its end, and the read of one
    /// of them must not wait for a sibling of its own call.
    /// </summary>
    private static readonly AsyncLocal<HashSet<string>?> Mine = new();

    /// <summary>A generation takes seconds to a few minutes; an entry older than this was left behind.</summary>
    private static readonly TimeSpan LongestWork = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The VIs are being generated until the answer is disposed. A broken verdict read meanwhile is moved to
    /// the file as it is then: icon and pane steps write it once more after the reading.
    /// </summary>
    internal static IDisposable Generating(IEnumerable<string> viPaths)
    {
        var now = DateTime.UtcNow;
        var work = viPaths.Select(Normal).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(p => !IsScratch(p))
            .Select(p => new Work(Guid.NewGuid().ToString("N"), p, Environment.ProcessId, now)).ToList();
        if (work.Count == 0) return new Ended([]);
        Mine.Value = [.. Mine.Value ?? [], .. work.Select(w => w.Id)];
        Change(k => k with { Work = [.. k.Work, .. work] });
        return new Ended(work);
    }

    /// <summary>One reading: <paramref name="written"/> is the file's write time BEFORE it was read.</summary>
    internal static void Read(string viPath, bool broken, DateTime? written)
    {
        if (Normal(viPath) is not { } path || written is not { } when || IsScratch(path)) return;
        // most readings say "runs" of a VI nobody called broken: no write for those
        if (!broken && !Now().Broken.Any(b => Same(b.Path, path))) return;
        Change(k => k with
        {
            Broken = [.. k.Broken.Where(b => !Same(b.Path, path)),
                      .. broken ? new[] { new Broken(path, when, DateTime.UtcNow) } : []],
        });
    }

    /// <summary>"generating", "broken", or null: nothing is known against the file as it is now.</summary>
    internal static string? Against(string viPath)
    {
        if (Normal(viPath) is not { } path) return null;
        var known = Now();
        if (known.Work.Any(w => Same(w.Path, path) && Alive(w))) return "generating";
        return known.Broken.Any(b => Same(b.Path, path) && b.Written == WrittenOf(path)) ? "broken" : null;
    }

    /// <summary>Another call is generating this VI now.</summary>
    internal static bool GeneratedByOthers(string viPath) =>
        Normal(viPath) is { } path
        && Now().Work.Any(w => Same(w.Path, path) && Mine.Value?.Contains(w.Id) != true && Alive(w));

    internal static DateTime? WrittenOf(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static Known Now() => SharedState.Read<Known>(Name) ?? new Known([], []);

    private static void Change(Func<Known, Known> change) => SharedState.Update<Known>(Name, was =>
    {
        var now = DateTime.UtcNow;
        var next = change(was ?? new Known([], []));
        return new Known([.. next.Broken.Where(b => now - b.At < SharedState.Forget)],
                         [.. next.Work.Where(Alive)]);
    });

    private static bool Alive(Work w)
    {
        if (DateTime.UtcNow - w.Since > LongestWork) return false;
        if (w.Pid == Environment.ProcessId) return true;
        try { using var p = Process.GetProcessById(w.Pid); return !p.HasExited; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
        // it runs, and is not ours to ask: the time limit above still ends it
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    private static string? Normal(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The server's own helpers: no contract names one, and there are many.</summary>
    private static bool IsScratch(string path) => Tools.AixmlTools.IsOurScratch(Path.GetDirectoryName(path) ?? path);

    private sealed class Ended(List<Work> work) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0 || work.Count == 0) return;
            Change(k => new Known(
                [.. k.Broken.Select(b => work.Any(w => Same(w.Path, b.Path) && b.At >= w.Since)
                                         && WrittenOf(b.Path) is { } written ? b with { Written = written } : b)],
                [.. k.Work.Where(w => !work.Any(mine => mine.Id == w.Id))]));
        }
    }
}
