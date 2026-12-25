namespace LabVIEWMcp.Infra;

/// <summary>The classes and interfaces above a class, read from the class files - no LabVIEW.</summary>
internal static class ClassLineage
{
    /// <summary>
    /// Every ancestor's .lvclass, nearest first, an interface's own parents included. One that cannot be
    /// read ends its line; a class that names itself above itself is taken once.
    /// </summary>
    internal static IReadOnlyList<string> Above(string classPath)
    {
        var start = Path.GetFullPath(classPath);
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { start };
        var open = new Queue<string>([start]);
        while (open.TryDequeue(out var current))
        {
            IReadOnlyList<LvClass.ParentLink> links;
            try { links = LvClass.Read(current).ParentLinks; }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException
                                          or InvalidDataException or ArgumentException) { continue; }
            foreach (var parent in links.Select(l => l.ResolvedPath).OfType<string>().Select(Path.GetFullPath))
                if (seen.Add(parent)) { found.Add(parent); open.Enqueue(parent); }
        }
        return found;
    }

    /// <summary>
    /// The scope the nearest ancestor that lists <paramref name="member"/> gives it, or null when none does:
    /// what an override must carry too, or LabVIEW loads it broken.
    /// </summary>
    internal static int? InheritedScope(string classPath, string member)
    {
        foreach (var parent in Above(classPath))
            try
            {
                if (OwnerXmlEdit.Scopes(LvTextFile.ReadText(parent)).TryGetValue(member, out var scope)) return scope;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { }
        return null;
    }
}
