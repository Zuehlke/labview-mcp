// =============================================================================
// OpenProjects.cs - the projects LabVIEW has open in the IDE, read from outside
// (window titles, LabVIEW.ini's recent-project list), and which of them already
// holds a library of the name a library tool is about to give LabVIEW.
// =============================================================================
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LabVIEWMcp.Infra;

/// <summary>
/// WHY: measured 2026-12-11 (docs/cold-build-atm-pc-oo-2.md §3.1). The second build of an
/// application ran in a LabVIEW that still had the FIRST build's project open - not active, so
/// lvai_vis_in_memory read `noActiveProject` and lvai_close_active_project answered 1055. That
/// project held its own `ATM.lvlib`. lvai_create_library made the new, empty `ATM.lvlib`, then
/// AddItem of the first class answered Error 56003 with no cause named, and the empty library
/// was left behind. Closing the other project by hand made the same call go through.
///
/// VI Server lists no open projects (the catalogue has no such property), so they are read from
/// the IDE's window titles (`X.lvproj - Project Explorer`, `X.lvproj * - …` when unsaved) and
/// resolved to paths through `RecentFiles.projectPathList` in LabVIEW's INI, which LabVIEW keeps
/// for every project it opened. A name the list does not resolve is reported, never guessed.
/// </summary>
internal static class OpenProjects
{
    private static readonly Regex ExplorerTitle =
        new(@"^(?<name>.+?\.lvproj)( \*)? - Project Explorer$", RegexOptions.Compiled);

    /// <summary>A project open in the IDE; <see cref="Path"/> null when the recent list does not resolve it.</summary>
    internal sealed record OpenProject(string Name, string? Path, bool Unsaved);

    /// <summary>Another open project that lists a library of the same file name.</summary>
    internal sealed record Conflict(OpenProject Project, string LibraryPath);

    /// <summary>The project file names of Project Explorer window titles.</summary>
    internal static List<(string Name, bool Unsaved)> FromTitles(IEnumerable<string> titles) =>
        [.. titles.Select(t => ExplorerTitle.Match(t)).Where(m => m.Success)
                  .Select(m => (m.Groups["name"].Value, m.Value.Contains(" * - ")))
                  .Distinct()];

    /// <summary>The paths of LabVIEW's `RecentFiles.projectPathList`, as written: `"a;b;c"`.</summary>
    internal static List<string> RecentProjects(IEnumerable<string> iniLines)
    {
        foreach (var line in iniLines)
        {
            var text = line.Trim();
            var equals = text.IndexOf('=');
            if (equals < 0 || !text[..equals].Trim().Equals("RecentFiles.projectPathList", StringComparison.OrdinalIgnoreCase))
                continue;
            return [.. text[(equals + 1)..].Trim().Trim('"')
                        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        }
        return [];
    }

    /// <summary>
    /// The open projects other than <paramref name="targetProject"/>, each resolved to a path when
    /// exactly one recent project of that file name exists and is not the target.
    /// </summary>
    internal static List<OpenProject> Others(IEnumerable<string> titles, IEnumerable<string> recent, string targetProject)
    {
        var target = System.IO.Path.GetFullPath(targetProject);
        var recentList = recent.ToList();
        var others = new List<OpenProject>();
        foreach (var (name, unsaved) in FromTitles(titles))
        {
            var candidates = recentList
                .Where(p => System.IO.Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase))
                .Select(p => { try { return System.IO.Path.GetFullPath(p); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; } })
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var notTarget = candidates.Where(p => !p.Equals(target, StringComparison.OrdinalIgnoreCase)).ToList();
            // the target's own window - one of the same name elsewhere cannot be told apart from it
            if (name.Equals(System.IO.Path.GetFileName(target), StringComparison.OrdinalIgnoreCase) && notTarget.Count == 0)
                continue;
            others.Add(new OpenProject(name, notTarget.Count == 1 ? notTarget[0] : null, unsaved));
        }
        return others;
    }

    /// <summary>The other open projects that list a library named as <paramref name="libraryPath"/> but stored elsewhere.</summary>
    internal static List<Conflict> SameNamedLibrary(IEnumerable<OpenProject> others, string libraryPath)
    {
        var library = System.IO.Path.GetFullPath(libraryPath);
        var name = System.IO.Path.GetFileName(library);
        var conflicts = new List<Conflict>();
        foreach (var project in others)
        {
            if (project.Path is not { } path || !File.Exists(path)) continue;
            try
            {
                foreach (var url in XDocument.Load(path).Descendants("Item")
                             .Where(i => (string?)i.Attribute("Type") == "Library")
                             .Select(i => (string?)i.Attribute("URL")).OfType<string>())
                {
                    if (LvClass.ResolveUrl(path, url) is not { } held) continue;
                    if (System.IO.Path.GetFileName(held).Equals(name, StringComparison.OrdinalIgnoreCase)
                        && !held.Equals(library, StringComparison.OrdinalIgnoreCase))
                        conflicts.Add(new Conflict(project, held));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException) { }
        }
        return conflicts;
    }

    /// <summary>The live reading: windows of the running LabVIEW, recent list of the INI in use.</summary>
    internal static List<OpenProject> OthersNow(string targetProject)
    {
        try
        {
            var titles = LabViewState.Take(Win32LabViewMachine.Instance).Windows.Select(w => w.Window.Title).ToList();
            var ini = StationPaneDefault.IniHere();
            var recent = ini is not null && File.Exists(ini) ? RecentProjects(File.ReadLines(ini)) : [];
            return Others(titles, recent, targetProject);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Whether the IDE shows a Project Explorer of <paramref name="targetProject"/>'s file name -
    /// read from the window titles, no LabVIEW call. A same-named project elsewhere counts too:
    /// the titles cannot tell the two apart, and a file route must not edit a project LabVIEW may hold.
    /// </summary>
    internal static bool WindowOpen(string targetProject)
    {
        try
        {
            var name = System.IO.Path.GetFileName(targetProject);
            return FromTitles(LabViewState.Take(Win32LabViewMachine.Instance).Windows.Select(w => w.Window.Title))
                .Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// The refusal for a library call whose library name another open project holds, or null.
    /// Read from outside: no LabVIEW call, nothing changed.
    /// </summary>
    internal static string? Refusal(string targetProject, string libraryPath)
    {
        var conflicts = SameNamedLibrary(OthersNow(targetProject), libraryPath);
        if (conflicts.Count == 0) return null;
        var first = conflicts[0];
        return Json.Error("sameNamedLibraryOpen",
            $"LabVIEW has the project '{first.Project.Name}' open{(first.Project.Unsaved ? " with unsaved changes" : "")}, " +
            $"and it lists a library of the same name, '{first.LibraryPath}'. A class added to " +
            $"'{System.IO.Path.GetFileName(libraryPath)}' then fails with Error 56003 (measured 2026-12-11). " +
            "Nothing was created or changed. That project is not the active one, so " +
            "lvai_close_active_project does not reach it: close it in LabVIEW, or restart LabVIEW, and call again.",
            new JsonObject
            {
                ["libraryPath"] = System.IO.Path.GetFullPath(libraryPath),
                ["openProjects"] = new JsonArray([.. conflicts.Select(c => (JsonNode)new JsonObject
                {
                    ["project"] = c.Project.Name,
                    ["projectPath"] = c.Project.Path,
                    ["unsaved"] = c.Project.Unsaved,
                    ["sameNamedLibrary"] = c.LibraryPath,
                })]),
            });
    }

    /// <summary>What a 56003 answer adds: every other project open in the IDE, resolved or not.</summary>
    internal static JsonArray Describe(IEnumerable<OpenProject> others) =>
        [.. others.Select(o => (JsonNode)new JsonObject
        {
            ["project"] = o.Name, ["projectPath"] = o.Path, ["unsaved"] = o.Unsaved,
        })];
}
