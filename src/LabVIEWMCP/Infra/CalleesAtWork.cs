using System.Text.Json.Nodes;

namespace LabVIEWMcp.Infra;

/// <summary>
/// The VIs a VI reaches that ANOTHER call is writing right now. LabVIEW reads a caller as broken while one of
/// them is half built, and nothing in its Error List says that the state will pass.
///
/// MEASURED in ATM run 47 (2026-12-26): four agents generated a caller while another agent was generating its
/// callee, got `ROOT CAUSE: Dependency is broken` for a diagram with no fault, and spent 25 to 90 s each
/// looking for one. The read now waits for such a callee and reads again (AixmlTools.ReadExecutabilityAsync).
/// </summary>
internal static class CalleesAtWork
{
    /// <summary>How long a read waits for callees; a generation takes a few seconds, a batch longer.</summary>
    internal static TimeSpan LongestWait { get; set; } = TimeSpan.FromSeconds(25);

    /// <summary>The longest gap between two reads while a callee is still marked: a batch keeps the mark to its end.</summary>
    private static readonly TimeSpan ReadAgainAfter = TimeSpan.FromSeconds(5);

    /// <summary>A contract's application has tens of VIs; more than this is a framework, not a build.</summary>
    private const int MostVis = 300;

    /// <summary>The project's own VIs <paramref name="viPath"/> links to, directly or through others, by its files.</summary>
    internal static IReadOnlyList<string> Reached(string viPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(viPath) };
        var found = new List<string>();
        var open = new Queue<string>([Path.GetFullPath(viPath)]);
        while (open.Count > 0 && found.Count < MostVis)
        {
            IReadOnlySet<string> links;
            try { links = ViFile.LinkedPaths(open.Dequeue()); }
            // a file in the middle of its rewrite: what it links is asked at the next look
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
                                          or ArgumentException or OverflowException) { continue; }
            foreach (var link in links)
                if (link.EndsWith(".vi", StringComparison.OrdinalIgnoreCase) && File.Exists(link) && seen.Add(link))
                {
                    found.Add(link);
                    open.Enqueue(link);
                }
        }
        return found;
    }

    /// <summary>
    /// Those another call generates now, or that were written since <paramref name="readAt"/> (UTC). A write time
    /// AHEAD of the clock says nothing: <see cref="StaleLoads"/> moves the time of a file rewritten quickly on, so
    /// that LabVIEW loads it. Read as "written just now" it cost every read of a sound callee's caller up to 18 s.
    /// </summary>
    internal static IReadOnlyList<string> Unsettled(string viPath, DateTime readAt) =>
        [.. Reached(viPath).Where(p => ViVerdicts.GeneratedByOthers(p)
                                       || ViVerdicts.WrittenOf(p) is { } at && at > readAt && at <= DateTime.UtcNow)];

    /// <summary>
    /// <paramref name="read"/> once, and while it says broken and a callee is at work, again when that callee is
    /// done. The last reading, the callees still at work after it, and how long it waited.
    /// </summary>
    internal static async Task<(T Reading, IReadOnlyList<string> AtWork, long WaitedMs)> ReadSettledAsync<T>(
        string viPath, Func<Task<T>> read, Func<T, bool> broken, CancellationToken ct)
    {
        var readAt = DateTime.UtcNow;
        var reading = await read();
        if (!broken(reading)) return (reading, [], 0);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        // null until the second read: then the callees' write times just before the last read, whatever the clock says
        Dictionary<string, DateTime?>? stood = null;
        while (Reached(viPath).Where(p => ViVerdicts.GeneratedByOthers(p)
                                          || (stood is null ? ViVerdicts.WrittenOf(p) > readAt
                                                            : stood.GetValueOrDefault(p) != ViVerdicts.WrittenOf(p))).ToList()
               is { Count: > 0 } atWork)
        {
            if (clock.Elapsed >= LongestWait) return (reading, atWork, clock.ElapsedMilliseconds);
            if (atWork.Any(ViVerdicts.GeneratedByOthers)) await Task.Delay(500, ct);
            if (atWork.Any(ViVerdicts.GeneratedByOthers) && DateTime.UtcNow - readAt < ReadAgainAfter) continue;
            readAt = DateTime.UtcNow;
            stood = Reached(viPath).ToDictionary(p => p, ViVerdicts.WrittenOf, StringComparer.OrdinalIgnoreCase);
            reading = await read();
            if (!broken(reading)) return (reading, [], clock.ElapsedMilliseconds);
        }
        return (reading, [], clock.ElapsedMilliseconds);
    }

    /// <summary>
    /// The broken files an Error List blames, when it blames NOTHING ELSE: each `ROOT CAUSE: Dependency is
    /// broken` names one behind `Broken dependency:`, and `SubVI is not executable` repeats it. Null when a
    /// line is about the VI itself, or there are none.
    /// </summary>
    internal static IReadOnlyList<string>? OnlyDependencies(JsonNode? errors)
    {
        if (errors is not JsonArray { Count: > 0 } lines) return null;
        var names = new List<string>();
        foreach (var line in lines)
        {
            var error = line?["error"]?.GetValue<string>() ?? "";
            if (error.Contains("Dependency is broken", StringComparison.Ordinal))
            {
                var detail = line?["detail"]?.GetValue<string>() ?? "";
                const string Mark = "Broken dependency:";
                var at = detail.IndexOf(Mark, StringComparison.Ordinal);
                if (at >= 0) names.AddRange(detail[(at + Mark.Length)..].Split('\n', StringSplitOptions.TrimEntries
                                                                                    | StringSplitOptions.RemoveEmptyEntries));
            }
            else if (!error.Contains("SubVI is not executable", StringComparison.Ordinal)) return null;
        }
        return [.. names.Distinct(StringComparer.OrdinalIgnoreCase)];
    }
}
