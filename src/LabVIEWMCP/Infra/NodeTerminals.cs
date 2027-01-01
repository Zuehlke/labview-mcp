namespace LabVIEWMcp.Infra;

/// <summary>
/// Terminal names of a primitive the AIXML reference has no table row for, from two tables that are
/// embedded beside it: NI's examples (`aixml-node-gaps.tsv`, inputs and outputs in order) and
/// LabVIEW's own resource names (`terminal-names-labview.tsv`, no direction).
///
/// Three cold builds of 2026-12-31 asked the reference for `Format Date/Time String` and
/// `Number To Boolean Array`, were told that nothing mentions them, and looked for a VI that uses
/// them instead - while both names stood in tables the server ships.
/// </summary>
internal static class NodeTerminals
{
    private static readonly Lazy<Dictionary<string, string>> FromExamples = new(ReadExamples);
    private static readonly Lazy<Dictionary<string, string>> FromLabView = new(ReadLabView);

    /// <summary>One line naming the node's terminals, or null for a name neither table has.</summary>
    internal static string? Of(string node)
    {
        var name = node.Trim().Trim('`');
        return FromExamples.Value.GetValueOrDefault(name) ?? FromLabView.Value.GetValueOrDefault(name);
    }

    private static Dictionary<string, string> ReadExamples()
    {
        var rows = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in Lines("aixml-node-gaps.tsv").Skip(1))
        {
            var cells = line.Split('\t');
            if (cells.Length < 5 || (cells[3].Length == 0 && cells[4].Length == 0)) continue;
            rows.TryAdd(cells[0], $"`{cells[0]}` - inputs in order: {Names(cells[3].Split(" | "))}; " +
                                  $"outputs: {Names(cells[4].Split(" | "))}");
        }
        return rows;
    }

    private static Dictionary<string, string> ReadLabView()
    {
        var names = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in Lines("terminal-names-labview.tsv"))
        {
            if (line.StartsWith('#')) continue;
            var cells = line.Split('\t');
            if (cells.Length < 4 || cells[0] == "primResID") continue;
            // written as AIXML spells them, as in the other table
            var name = cells[3].Replace(":", @"\3A").Replace(",", @"\2C");
            if (!names.TryGetValue(cells[1], out var list)) names[cells[1]] = list = [];
            if (name.Length > 0 && !list.Contains(name)) list.Add(name);
        }
        return names.Where(n => n.Value.Count > 0).ToDictionary(
            n => n.Key,
            n => $"`{n.Key}` - terminals (LabVIEW's names; the table does not say which are inputs): " +
                 Names(n.Value),
            StringComparer.OrdinalIgnoreCase);
    }

    private static string Names(IEnumerable<string> names)
    {
        var listed = string.Join(", ", names.Where(n => n.Length > 0).Select(n => $"`{n}`"));
        return listed.Length == 0 ? "none" : listed;
    }

    private static string[] Lines(string resource)
    {
        using var stream = typeof(NodeTerminals).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"'{resource}' is not embedded in the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r')).ToArray();
    }
}
