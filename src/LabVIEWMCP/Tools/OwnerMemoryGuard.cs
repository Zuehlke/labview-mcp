using System.Xml.Linq;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Does LabVIEW hold a <c>.lvclass</c> or <c>.lvlib</c> in memory? Asked before an owner file is
/// written WITHOUT LabVIEW: a held owner is saved again by LabVIEW later (a project close saves
/// it) and that save would write the old state back.
///
/// Two readings, both report-only when they cannot run: the paths LabVIEW holds (the owner, or a
/// member VI - loading a class loads every member), and the ACTIVE project's own items (a project
/// loads the libraries it lists without loading their VIs).
/// </summary>
internal sealed class OwnerMemoryGuard(LvaiConnection connection)
{
    /// <summary>For tests: the active project's path in place of the helper run (null: none).</summary>
    internal static Func<Task<string?>>? ActiveProjectOverride { get; set; }

    internal sealed record Verdict(bool Held, string? Reason, string Check);

    internal async Task<Verdict> CheckAsync(OwnerFile owner, int timeoutSeconds, CancellationToken ct)
    {
        var running = StaleInMemoryGuard.Override is not null || LabViewCom.NotReady() is null;
        if (!running) return new Verdict(false, null, "noLabVIEW");

        var reading = await new StaleInMemoryGuard(connection).ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
        var paths = new[] { owner.Path }.Concat(owner.Items.Select(i => i.ResolvedPath).OfType<string>());
        var held = paths.FirstOrDefault(reading.Held.ContainsKey);
        if (held is not null)
            return new Verdict(true, $"LabVIEW holds '{held}' in memory ({reading.Held[held].Context} instance).",
                               "read");

        string? project;
        if (ActiveProjectOverride is not null) project = await ActiveProjectOverride();
        else if (StaleInMemoryGuard.Override is not null) project = null;
        else
        {
            var (active, _, path) = await new ActionTools(connection).ProjectIsActiveAsync(Math.Min(timeoutSeconds, 60), ct);
            project = active is true ? path : null;
        }
        if (project is { Length: > 0 } && Lists(project, owner.Path))
            return new Verdict(true, $"The active project '{project}' lists it, so LabVIEW has it loaded.",
                               reading.Read ? "read" : "projectOnly");
        return new Verdict(false, null, reading.Read ? "read" : "notRead");
    }

    /// <summary>Whether the .lvproj names <paramref name="ownerPath"/> among its items.</summary>
    internal static bool Lists(string projectPath, string ownerPath)
    {
        try
        {
            // a URL is relative to the .lvproj ITSELF treated as a directory (../X.lvlib is a sibling)
            var directory = Path.GetFullPath(projectPath);
            foreach (var item in XDocument.Load(projectPath).Descendants("Item"))
                if ((string?)item.Attribute("URL") is { Length: > 0 } url && !url.Contains('<'))
                {
                    var full = Path.GetFullPath(Path.Combine(directory, url.Replace('/', '\\')));
                    if (string.Equals(full, Path.GetFullPath(ownerPath), StringComparison.OrdinalIgnoreCase))
                        return true;
                }
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or ArgumentException) { }
        return false;
    }
}
