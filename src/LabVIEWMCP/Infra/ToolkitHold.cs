namespace LabVIEWMcp.Infra;

/// <summary>
/// Keeps the TOOLKIT code a batch's VIs call loaded in LabVIEW from one VI to the next.
///
/// WHY. A helper opens one VI, reads it and lets it go, and LabVIEW unloads the whole hierarchy with
/// it - so a batch over four Caraya test VIs loaded Caraya four times: 15.5 s, against 2.2 s with
/// one of them held open (measured 2026-12-17, docs/cold-build-atm-pc-oo-8.md).
///
/// ONLY THE INSTALLATION'S FILES ARE HELD, never the VIs of the batch: a held VI keeps LabVIEW serving
/// the copy it loaded, so holding the user's own code would make a parallel regeneration answer
/// staleInMemory. Nobody writes vi.lib. Which files: the links of the saved VI (<see cref="ViLinks"/>)
/// under vi.lib\addons, user.lib and instr.lib - a plain vi.lib VI loads in no time.
///
/// An optimisation, never a precondition: whatever cannot be read or held is left out in silence.
/// </summary>
internal sealed class ToolkitHold : IAsyncDisposable
{
    /// <summary>The hold of the batch this async flow belongs to, or null outside one.</summary>
    internal static readonly AsyncLocal<ToolkitHold?> Current = new();

    /// <summary>How many files one batch holds at most.</summary>
    private const int MaxHeld = 24;

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IAsyncDisposable> holds = [];

    /// <summary>Hold the toolkit files <paramref name="viPath"/> links to and this batch does not hold yet.</summary>
    internal async Task AddAsync(string viPath, int timeoutSeconds, CancellationToken ct)
    {
        if (LabViewRoots.InUse().FirstOrDefault() is not { } root) return;
        IReadOnlyList<string> files;
        try { files = ToolkitFiles(ViLinks.Read(File.ReadAllBytes(viPath)), root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
                                      or ArgumentException or OverflowException or IndexOutOfRangeException) { return; }
        if (files.Count == 0) return;

        await gate.WaitAsync(ct);
        try
        {
            var fresh = files.Where(f => !seen.Contains(f)).Take(MaxHeld - seen.Count).ToList();
            if (fresh.Count == 0) return;
            seen.UnionWith(fresh);
            if (await LabViewCom.HoldAsync(fresh, timeoutSeconds, ct) is { } hold) holds.Add(hold);
        }
        finally { gate.Release(); }
    }

    /// <summary>The existing VIs under the toolkit folders of <paramref name="installRoot"/> among the links.</summary>
    internal static IReadOnlyList<string> ToolkitFiles(IEnumerable<ViLinks.PathRef> links, string installRoot)
    {
        var files = new List<string>();
        foreach (var link in links)
        {
            if (link.Root is not { } name || !ViLinks.InstallationRoots.TryGetValue(name, out var folder)) continue;
            var toolkit = folder is "user.lib" or "instr.lib"
                || (folder == "vi.lib" && link.Parts.Count > 2
                    && link.Parts[1].Equals("addons", StringComparison.OrdinalIgnoreCase));
            if (!toolkit || !link.Parts[^1].EndsWith(".vi", StringComparison.OrdinalIgnoreCase)) continue;
            var path = Path.Combine([installRoot, folder, .. link.Parts.Skip(1)]);
            if (File.Exists(path) && !files.Contains(path, StringComparer.OrdinalIgnoreCase)) files.Add(path);
        }
        return files;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var hold in holds) await hold.DisposeAsync();
        holds.Clear();
    }
}
