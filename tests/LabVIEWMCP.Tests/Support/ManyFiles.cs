namespace LabVIEWMcp.Tests.Support;

/// <summary>
/// The text of many small files, read side by side and handed out in the order asked for. Opening one of
/// the 4 900 files under scripts\ sometimes takes 10 ms and sometimes none, again and again within an
/// hour: read one by one, one test - a different one in every run - took 48 to 58 s (2026-12-23). Half of
/// the files read cold took 29.2 s one by one, the other half 1.4 s on 16 threads.
/// </summary>
internal static class ManyFiles
{
    public static IEnumerable<(string Path, string Text)> Read(IEnumerable<string> files) =>
        files.Chunk(512).SelectMany(some => some.AsParallel().AsOrdered().WithDegreeOfParallelism(16)
            .WithExecutionMode(System.Linq.ParallelExecutionMode.ForceParallelism)
            .Select(f => (f, File.ReadAllText(f))).ToList());
}
