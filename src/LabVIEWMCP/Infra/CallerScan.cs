using System.Xml.Linq;

namespace LabVIEWMcp.Infra;

/// <summary>
/// The VIs that CALL a set of files, found from the files - for a tool that renames those files
/// (library or class membership) and has to load their callers first, because LabVIEW relinks
/// only what it holds in memory.
///
/// A caller is a VI whose link records POINT AT a target's path (<see cref="ViFile.LinkedPaths"/>),
/// not one that merely names a file of the same name. Until 2026-11-28 lvai_add_to_library matched
/// by file name over the whole folder tree of the project: in issue #163 a vendor driver's copy
/// under the project folder (its own <c>Initialize.vi</c> beside the new API's
/// <c>Initialize.vi</c>) was taken for 2 000 callers, opened through the project, and about to be
/// SAVED in LabVIEW 2026 when LabVIEW was killed after 6 minutes.
///
/// Only a caller the PROJECT lists (outside Dependencies and Build Specifications, members of its
/// own libraries and classes included) is ever opened and saved. One under the project folder that
/// the project does not list is reported, never touched; one in an installation folder
/// (<see cref="IsProtected"/>) is never touched either.
/// </summary>
internal static class CallerScan
{
    internal sealed record Result(
        List<string> InProject,       // open, relink, save
        List<string> NotInProject,    // calls a target, the project does not list it: reported only
        List<string> Protected);      // calls a target, lies in an installation folder: never touched

    private static readonly string[] ProtectedFolders = ["vi.lib", "instr.lib", "user.lib", "LVAddons"];

    /// <summary>
    /// A path in a folder of the LabVIEW installation or an add-on location: <c>vi.lib</c>,
    /// <c>instr.lib</c>, <c>user.lib</c>, <c>LVAddons</c> as a whole path segment. Such code
    /// belongs to NI or a vendor and is never saved by a membership tool.
    /// </summary>
    internal static bool IsProtected(string path) =>
        Path.GetFullPath(path).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
            .Any(s => ProtectedFolders.Contains(s, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Every file the project lists as its OWN: each Item URL outside Dependencies and Build
    /// Specifications, resolved against the .lvproj, and the VI members of each listed .lvlib and
    /// .lvclass (nested ones too). An absolute or symbolic URL is not resolved.
    /// </summary>
    internal static HashSet<string> ProjectFiles(string projectPath)
    {
        projectPath = Path.GetFullPath(projectPath);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var doc = XmlFile.Load(projectPath);
        var owners = new Queue<string>();
        foreach (var item in doc.Descendants("Item"))
        {
            // <Item Name="Dependencies" Type="Dependencies">, <Item Name="Build Specifications"
            // Type="Build">: a vendor driver the project merely CALLS sits under the first
            if (item.AncestorsAndSelf("Item").Any(i => (string?)i.Attribute("Type") is "Dependencies" or "Build"))
                continue;
            if ((string?)item.Attribute("URL") is not { } url) continue;
            if (LvFileAudit.ResolveUrl(projectPath, url) is not { } path) continue;
            if (files.Add(path) && IsOwner(path)) owners.Enqueue(path);
        }

        while (owners.Count > 0)
        {
            var owner = owners.Dequeue();
            XDocument lib;
            try { lib = XmlFile.Load(owner); }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var item in lib.Descendants("Item"))
            {
                if ((string?)item.Attribute("URL") is not { } url) continue;
                if (LvFileAudit.ResolveUrl(owner, url) is not { } path) continue;
                if (files.Add(path) && IsOwner(path)) owners.Enqueue(path);
            }
        }
        return files;
    }

    /// <summary>
    /// Whether <paramref name="file"/> links to one of <paramref name="targets"/> BY PATH. The cheap
    /// file-name test runs first. A file that cannot be read links to nothing.
    /// </summary>
    internal static bool LinksTo(string file, IReadOnlyCollection<string> targets)
    {
        var targetSet = targets.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            return targetSet.Select(Path.GetFileName).OfType<string>()
                       .Distinct(StringComparer.OrdinalIgnoreCase).Any(n => ViFile.Links(file, n))
                   && ViFile.LinkedPaths(file).Overlaps(targetSet);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException
                                      or OverflowException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsOwner(string path) =>
        path.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The VIs that link to one of <paramref name="targets"/> by PATH, among the files under the
    /// project's folder and the files the project lists elsewhere. <paramref name="skip"/> (the
    /// targets themselves, members that relink with their class) and a VI whose owner is one of
    /// <paramref name="skipOwners"/> are left out. A cheap file-name test runs first, the PTH0
    /// paths are read only for a VI that names a target.
    /// </summary>
    internal static Result Find(string projectPath, IReadOnlyCollection<string> targets,
                                IReadOnlyCollection<string> skip, IReadOnlyCollection<string> skipOwners,
                                IReadOnlyCollection<string> extensions)
    {
        projectPath = Path.GetFullPath(projectPath);
        var targetSet = targets.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var skipSet = skip.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = targetSet.Select(Path.GetFileName).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = new Result([], [], []);

        HashSet<string> listed;
        try { listed = ProjectFiles(projectPath); }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        bool Wanted(string f) => extensions.Any(x => f.EndsWith(x, StringComparison.OrdinalIgnoreCase));
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(projectPath)!, "*",
                                                       SearchOption.AllDirectories)
                         .Where(Wanted).Take(FileStamps.MaxFiles))
                candidates.Add(Path.GetFullPath(f));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var f in listed.Where(Wanted).Where(File.Exists)) candidates.Add(f);

        foreach (var file in candidates.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (skipSet.Contains(file) || targetSet.Contains(file)) continue;
            try
            {
                if (!names.Any(n => ViFile.Links(file, n))) continue;
                if (!ViFile.LinkedPaths(file).Overlaps(targetSet)) continue;
                if (skipOwners.Count > 0 && ViFile.Owners(file).Any(o => skipOwners.Contains(o, StringComparer.OrdinalIgnoreCase)))
                    continue;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException
                                          or OverflowException or UnauthorizedAccessException)
            {
                continue;
            }
            if (IsProtected(file)) result.Protected.Add(file);
            else if (listed.Contains(file)) result.InProject.Add(file);
            else result.NotInProject.Add(file);
        }
        return result;
    }
}
