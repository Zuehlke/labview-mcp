using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LabVIEWMcp.Infra;

/// <summary>
/// LabVIEW's OWN reports, <c>Documents\LabVIEW Data\LVInternalReports\LabVIEW\&lt;version&gt;\&lt;guid&gt;</c>: the newest one
/// that records an ABORT. LabVIEW that ends itself (<c>DAbort</c>) leaves no Windows dump, so
/// <see cref="WerCrashDumps"/> has nothing to say about it (issue #329).
///
/// NOT SIMPLY THE NEWEST ENTRY, which the issue proposed. Measured 2026-12-28 on a station with 2 293 of them:
/// 1 661 hold a log whose last entries are DWarns LabVIEW survived, 622 are empty, and 8 record an abort - each of
/// these with `DAbort` in the last lines of its log and a minidump beside it. The newest entry would have passed a
/// harmless warning for the crash, as the log's last DWarn once did.
/// </summary>
internal static class InternalReports
{
    /// <summary>LabVIEW writes several entries a second for repeated warnings, so a few dozen are not enough.</summary>
    internal const int Newest = 400;
    private const int TailBytes = 32 * 1024;

    internal sealed record Abort(string Directory, string LogPath, DateTime WrittenUtc, string? Version, IReadOnlyList<string> Lines);

    /// <summary>A written entry never changes: read once per process. Null: it records no abort.</summary>
    private static readonly ConcurrentDictionary<string, Abort?> Seen = new(StringComparer.OrdinalIgnoreCase);

    internal static string DefaultDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LabVIEW Data", "LVInternalReports", "LabVIEW");

    /// <summary>The newest abort as a `lastAbort` answer, or null when none of the newest entries records one. Never throws.</summary>
    internal static JsonObject? LastAbort(string? directory = null, DateTime? nowUtc = null)
    {
        try
        {
            directory ??= DefaultDirectory();
            if (!Directory.Exists(directory)) return null;
            var entries = Directory.EnumerateDirectories(directory).SelectMany(Directory.EnumerateDirectories)
                .Select(d => (Path: d, Written: File.GetLastWriteTimeUtc(d)))
                .OrderByDescending(d => d.Written).Take(Newest);
            foreach (var (path, written) in entries)
            {
                // the entry a LabVIEW is writing right now is read again next time
                var abort = DateTime.UtcNow - written < TimeSpan.FromSeconds(30) ? Read(path) : Seen.GetOrAdd(path, Read);
                if (abort is null) continue;
                return new JsonObject
                {
                    ["reportDirectory"] = abort.Directory,
                    ["logPath"] = abort.LogPath,
                    ["writtenUtc"] = abort.WrittenUtc.ToString("O"),
                    ["minutesAgo"] = Math.Round(((nowUtc ?? DateTime.UtcNow) - abort.WrittenUtc).TotalMinutes, 1),
                    ["labview"] = abort.Version,
                    ["lines"] = new JsonArray([.. abort.Lines.Select(l => (JsonNode)l)]),
                    ["note"] = "LabVIEW ended ITSELF here (DAbort), read from its own report; such an end leaves no Windows " +
                               "crash dump. Compare its time with the failure.",
                };
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    internal static Abort? Read(string entry)
    {
        try
        {
            var log = Directory.EnumerateFiles(entry, "lvlog*.txt").FirstOrDefault();
            if (log is null) return null;
            string tail;
            using (var f = new FileStream(NetworkPaths.Guard(log), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                f.Seek(-Math.Min(f.Length, TailBytes), SeekOrigin.End);
                using var r = new StreamReader(f, Encoding.Latin1);
                tail = r.ReadToEnd();
            }
            var lines = tail.Split('\n').Select(l => l.Trim()).ToList();
            var at = lines.FindLastIndex(l => Regex.IsMatch(l, @"\bDAbort\b"));
            if (at < 0) return null;
            var first = lines.FindLastIndex(at, l => l == "<DEBUG_OUTPUT>");
            var last = lines.FindIndex(at, l => l == "</DEBUG_OUTPUT>");
            var from = first < 0 ? at : first + 1;
            var block = lines.Take(last < 0 ? at + 6 : last).Skip(from).Take(14);
            // the check that led to the abort names the object: `Fatal insanities in BDHP of ...`
            var fatal = lines.Take(first < 0 ? at : first).Where(l => l.Contains("Fatal insanit", StringComparison.OrdinalIgnoreCase)).TakeLast(3);
            return new Abort(entry, log, File.GetLastWriteTimeUtc(log), Path.GetFileName(Path.GetDirectoryName(entry)),
                             [.. fatal.Concat(block).Where(l => l.Length > 0).Distinct().Select(l => l.Length > 300 ? l[..300] : l)]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
