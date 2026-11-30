namespace LabVIEWMcp.Infra;

/// <summary>
/// Folders the pylabview composer searches for <c>Call</c> targets, named by the CALLER of a
/// generating tool: <c>projectPath</c> (every folder holding a file the project lists) and
/// <c>searchDirs</c> (folders given outright). They join <see cref="AixmlComposer.ExtraSearch"/>
/// for the rest of the call.
///
/// WHY. The composer resolves a bare-name or qualified Call by FILE, near the caller: its folder
/// three levels down, its parent two, its grandparent one, and the nearest project folder up to
/// three levels above. Issue #163 (2026-11-28): callers in
/// <c>src\drv\Public\Trigger\Analog Edge\</c> did not reach <c>src\drv\Private\_Write Double.vi</c>,
/// and LUnit test methods in <c>tests\drv\</c> did not reach <c>src\drv\drv.lvlib</c> - loaded in
/// LabVIEW and listed in the open project, but not near on disk. The agent worked around it with
/// directory junctions and by running the composer by hand, past the tool's pane, layout and tidy.
/// </summary>
internal static class ComposerSearch
{
    internal const string ProjectPathDescription = """
        The .lvproj the VI belongs to (file name included). Every folder holding a file the project
        lists - members of its libraries and classes included, Dependencies left out - is searched
        for Call targets, so a callee or a `Lib.lvlib:VI.vi` the project holds resolves wherever it
        sits. Nothing is opened. Omit when the callees sit near the VI.
        """;

    internal const string SearchDirsDescription = """
        More folders to search for Call targets, separated by `;` - each one with three levels below
        it. For callees that are neither near the VI nor listed in a project.
        """;

    /// <summary>How deep the composer walks below a search folder (resolve.py, _near_index).</summary>
    internal const int WalkDepth = 3;

    /// <summary>
    /// The folders for <paramref name="projectPath"/> and <paramref name="searchDirs"/>, or the
    /// reason they cannot be used. Empty when neither is given.
    /// </summary>
    internal static (string[] Folders, string? Problem) Resolve(string? projectPath, string? searchDirs)
    {
        var folders = new List<string>();
        if (searchDirs is { Length: > 0 })
        {
            foreach (var raw in searchDirs.Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var dir = raw.Trim('"');
                if (!Path.IsPathFullyQualified(dir))
                    return ([], $"searchDirs entry '{raw}' is not an absolute path.");
                if (!Directory.Exists(dir))
                    return ([], $"searchDirs entry '{raw}' is not an existing folder.");
                folders.Add(Path.GetFullPath(dir));
            }
        }
        if (projectPath is { Length: > 0 })
        {
            if (!File.Exists(projectPath) || !projectPath.EndsWith(".lvproj", StringComparison.OrdinalIgnoreCase))
                return ([], $"projectPath '{projectPath}' is not an existing .lvproj file.");
            try { folders.AddRange(ProjectFolders(projectPath)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                return ([], $"projectPath '{projectPath}' could not be read: {e.Message}");
            }
        }
        return ([.. Collapse(folders)], null);
    }

    /// <summary>
    /// The project's own folder and the folder of every file it lists as its own
    /// (<see cref="CallerScan.ProjectFiles"/>), installation folders left out - those the composer
    /// finds through the installation anyway.
    /// </summary>
    internal static IEnumerable<string> ProjectFolders(string projectPath)
    {
        projectPath = Path.GetFullPath(projectPath);
        yield return Path.GetDirectoryName(projectPath)!;
        foreach (var file in CallerScan.ProjectFiles(projectPath))
        {
            if (CallerScan.IsProtected(file)) continue;
            if (Path.GetDirectoryName(file) is { Length: > 0 } dir && Directory.Exists(dir)) yield return dir;
        }
    }

    /// <summary>
    /// Distinct folders, each dropped when a folder already kept lies at most
    /// <see cref="WalkDepth"/> levels above it - the composer's walk of that one reaches it. Keeps
    /// the number of walks small in a project of hundreds of folders.
    /// </summary>
    internal static IEnumerable<string> Collapse(IEnumerable<string> folders)
    {
        var kept = new List<string>();
        foreach (var dir in folders.Select(f => Path.GetFullPath(f).TrimEnd(Path.DirectorySeparatorChar))
                                   .Distinct(StringComparer.OrdinalIgnoreCase)
                                   .OrderBy(f => f.Count(c => c == Path.DirectorySeparatorChar))
                                   .ThenBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (kept.Any(k => Covers(k, dir))) continue;
            kept.Add(dir);
        }
        return kept;
    }

    private static bool Covers(string ancestor, string dir)
    {
        if (!dir.StartsWith(ancestor + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !dir.Equals(ancestor, StringComparison.OrdinalIgnoreCase))
            return false;
        var levels = dir.Count(c => c == Path.DirectorySeparatorChar) - ancestor.Count(c => c == Path.DirectorySeparatorChar);
        return levels <= WalkDepth;
    }

    /// <summary>
    /// Adds <paramref name="folders"/> to <see cref="AixmlComposer.ExtraSearch"/> until disposed;
    /// a no-op for none. What a tool set there before stays, ahead of these.
    /// </summary>
    internal static IDisposable Use(IReadOnlyList<string> folders, string? projectPath = null)
    {
        var before = AixmlComposer.ExtraSearch.Value;
        var projectBefore = AixmlComposer.TargetProject.Value;
        // the project also names the save version a VI it does not list yet is written for
        if (projectPath is { Length: > 0 }) AixmlComposer.TargetProject.Value = Path.GetFullPath(projectPath);
        if (folders.Count > 0)
            AixmlComposer.ExtraSearch.Value = [.. (before ?? []).Concat(folders).Distinct(StringComparer.OrdinalIgnoreCase)];
        return new Restore(before, projectBefore);
    }

    private sealed class Restore(string[]? before, string? projectBefore) : IDisposable
    {
        public void Dispose()
        {
            AixmlComposer.ExtraSearch.Value = before;
            AixmlComposer.TargetProject.Value = projectBefore;
        }
    }
}
