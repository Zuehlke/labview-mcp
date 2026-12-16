using System.Text.Json;

namespace LabVIEWMcp.Infra;

/// <summary>
/// The few facts one tool call leaves for a LATER one, on disk, so that they reach it in another
/// process: the command line runs one process per call (<c>--call</c>, docs/cli-mode.md), and a
/// server that is replaced starts empty too.
///
/// Measured 2026-12-16: two same-size edits of one VI in ONE process had the write time moved out of
/// LabVIEW's stale window (<see cref="StaleLoads"/>), the same two in two processes did not - the
/// next run would have executed the old code, with no error anywhere.
///
/// One small JSON file per fact under <see cref="Folder"/>, changed only as read-change-write under
/// its own lock file. Nothing here may break a call: every IO failure leaves the caller with what it
/// holds in memory. Entries older than <see cref="Forget"/> are the callers' to drop.
/// </summary>
internal static class SharedState
{
    /// <summary>Beside the caches and as disposable: losing it equals a server restart.</summary>
    internal static string Folder => Path.Combine(CacheDirectory.Root, "state");

    /// <summary>As long as <see cref="JobStore"/> keeps a job.</summary>
    internal static readonly TimeSpan Forget = TimeSpan.FromDays(1);

    internal static string FileOf(string name) => Path.Combine(Folder, name + ".json");

    /// <summary>When the fact was last written; changes when another process wrote it.</summary>
    internal static DateTime Stamp(string name)
    {
        try { return File.GetLastWriteTimeUtc(FileOf(name)); }
        catch (Exception e) when (Expected(e)) { return default; }
    }

    internal static T? Read<T>(string name) where T : class
    {
        try
        {
            var path = FileOf(name);
            if (!File.Exists(path)) return null;
            using var file = new FileStream(NetworkPaths.Guard(path), FileMode.Open, FileAccess.Read,
                                            FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<T>(file);
        }
        catch (Exception e) when (Expected(e)) { return null; }
    }

    /// <summary>
    /// Read, change, write, alone across processes. <paramref name="change"/> gets what is there
    /// (or null) and answers what shall be there, null for "leave it". False when nothing was written
    /// because the file could not be had.
    /// </summary>
    internal static bool Update<T>(string name, Func<T?, T?> change) where T : class
    {
        try
        {
            Directory.CreateDirectory(Folder);
            using var held = Lock(Path.Combine(Folder, name + ".lock"), TimeSpan.FromSeconds(3));
            if (held is null) return false;
            if (change(Read<T>(name)) is not { } next) return true;
            var temp = FileOf(name) + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(next));
            File.Move(temp, FileOf(name), overwrite: true);
            return true;
        }
        catch (Exception e) when (Expected(e)) { return false; }
    }

    private static FileStream? Lock(string path, TimeSpan atMost)
    {
        var until = DateTime.UtcNow + atMost;
        while (true)
        {
            try { return new FileStream(NetworkPaths.Guard(path), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < until) { Thread.Sleep(15); }
            catch (IOException) { return null; }
        }
    }

    private static bool Expected(Exception e) =>
        e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException;
}
