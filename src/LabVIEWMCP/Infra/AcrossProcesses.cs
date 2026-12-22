namespace LabVIEWMcp.Infra;

/// <summary>
/// The server's two in-process guards, reaching the OTHER processes of the command line
/// (<c>--call</c>, docs/cli-mode.md), where each call is a process of its own:
/// <see cref="LabViewTurnAsync"/> is LabViewCom's "one ActiveX operation at a time", and
/// <see cref="Enter"/>/<see cref="InFlight"/> are what <see cref="ParallelCalls"/> knows of the calls
/// beside this one. Off on the server, which sees all of its calls itself.
///
/// The turn covers ONE LabVIEW operation, not the whole call. Measured 2026-12-16 with four
/// lvai_generate_vi at once: turns for whole calls took 10.2 s, the server 2.9 s, because most of a
/// generation is composing, which needs no LabVIEW.
///
/// Both are open file handles, so Windows lets go of them when a process dies, however it dies.
/// </summary>
internal static class AcrossProcesses
{
    private const string OverlapName = "parallel-calls";

    internal sealed record Overlap(DateTime AtUtc, string[] Tools);

    /// <summary>Set by <c>--call</c>.</summary>
    internal static bool Enabled { get; set; }

    private static string Calls => Path.Combine(SharedState.Folder, "calls");

    private sealed class Nothing : IDisposable
    {
        internal static readonly Nothing Instance = new();
        public void Dispose() { }
    }

    /// <summary>LabVIEW for one operation; null when it was not free within <paramref name="atMost"/>.</summary>
    internal static Task<IDisposable?> LabViewTurnAsync(TimeSpan atMost, CancellationToken ct) =>
        Enabled ? TurnAsync("labview", atMost, ct) : Task.FromResult<IDisposable?>(Nothing.Instance);

    /// <summary>The helper VIs' folder while one is composed: the first calls on a station all need it.</summary>
    internal static Task<IDisposable?> HelperTurnAsync(TimeSpan atMost, CancellationToken ct) =>
        Enabled ? TurnAsync("helpers", atMost, ct) : Task.FromResult<IDisposable?>(Nothing.Instance);

    internal static async Task<IDisposable?> TurnAsync(string name, TimeSpan atMost, CancellationToken ct)
    {
        Directory.CreateDirectory(SharedState.Folder);
        var path = Path.Combine(SharedState.Folder, name + ".turn");
        var until = DateTime.UtcNow + atMost;
        while (true)
        {
            try { return new FileStream(NetworkPaths.Guard(path), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (DateTime.UtcNow >= until) return null;
            }
            await Task.Delay(20, ct);
        }
    }

    /// <summary>This process runs <paramref name="tool"/> until the answer is disposed.</summary>
    internal static IDisposable Enter(string tool)
    {
        if (!Enabled) return Nothing.Instance;
        try
        {
            Directory.CreateDirectory(Calls);
            return new FileStream(Path.Combine(Calls, $"{tool}.{Environment.ProcessId}.{Guid.NewGuid():N}"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Nothing.Instance; }
    }

    /// <summary>The tools other processes run right now.</summary>
    internal static IReadOnlyList<string> InFlight()
    {
        var tools = new List<string>();
        if (!Enabled || !Directory.Exists(Calls)) return tools;
        try
        {
            foreach (var path in Directory.EnumerateFiles(Calls))
            {
                var parts = Path.GetFileName(path).Split('.');
                if (parts.Length < 3 || parts[1] == Environment.ProcessId.ToString()) continue;
                // openable: nobody holds it - left by a machine that went down, and taken away here
                try { using var left = new FileStream(NetworkPaths.Guard(path), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
                catch (FileNotFoundException) { }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { tools.Add(parts[0]); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return tools;
    }

    /// <summary>The right to change a project, for this process alone; null while another has it.</summary>
    internal static IDisposable? TryProjectTurn()
    {
        try
        {
            Directory.CreateDirectory(SharedState.Folder);
            return new FileStream(NetworkPaths.Guard(ProjectTurn), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Whether another process changes a project now. Opened for reading beside other readers, so two
    /// calls that look at once do not take each other for the project change.
    /// </summary>
    internal static bool ProjectChanging()
    {
        if (!Enabled || !File.Exists(ProjectTurn)) return false;
        try { using var look = new FileStream(NetworkPaths.Guard(ProjectTurn), FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return false; }
        catch (FileNotFoundException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    private static string ProjectTurn => Path.Combine(SharedState.Folder, "project-change.turn");

    internal static void Record(DateTime atUtc, string[] tools) =>
        SharedState.Update<Overlap>(OverlapName, _ => new Overlap(atUtc, tools));

    /// <summary>The last overlap any call of the command line saw.</summary>
    internal static Overlap? LastOverlap() => Enabled ? SharedState.Read<Overlap>(OverlapName) : null;
}
