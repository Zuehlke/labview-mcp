using System.Text;

namespace LabVIEWMcp.Tools;

/// <summary>
/// A test case's FIXTURE PATH - a file in the test VI's own folder or below it - built RELATIVE TO
/// THE TEST VI: `Current VI's Path` -> `Strip Path` -> `Build Path` with the relative part as a
/// string, as the Caraya runner builds its test paths. A path field of a cluster value is built the
/// same way and written in with `Bundle By Name`.
///
/// WHY: the second ATM cold build with stubs (docs/cold-build-atm-pc-cold-2.md §3.5) handed every
/// fixture as an absolute path, and the generator wrote it as a constant: a copied build folder
/// broke three test VIs, one of them through the accounts-file path INSIDE the state cluster its
/// cases feed and expect. An agent writes the absolute path it knows; the generator decides.
/// A path outside the test VI's folder stays an absolute constant: it is not the suite's own file.
/// </summary>
internal sealed class FixturePaths(string testViPath)
{
    private readonly string _dir = Path.GetFullPath(Path.GetDirectoryName(Path.GetFullPath(testViPath)) ?? ".");
    private string? _stripped;

    /// <summary>How many paths were built relative; the answer reports it.</summary>
    internal int Built { get; private set; }

    /// <summary>The value's path relative to the test VI's folder, or null when it is not a fully
    /// qualified path inside that folder.</summary>
    internal string? RelativeOf(string value)
    {
        var v = value.Replace(@"\5C", @"\", StringComparison.Ordinal).Trim();
        if (v.Length == 0 || !Path.IsPathFullyQualified(v)) return null;
        string relative;
        try { relative = Path.GetRelativePath(_dir, Path.GetFullPath(v)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        return relative == "." || relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? null
            : relative;
    }

    /// <summary>
    /// The wire that carries <paramref name="value"/> of <paramref name="type"/>: a plain constant,
    /// a Build Path for a fixture path, or a Bundle By Name writing the fixture paths of a cluster's
    /// top-level `path` fields into the cluster constant. <paramref name="ctl"/>, when given, binds
    /// the constant to its typedef as TestTools.InputConstant does.
    /// </summary>
    internal string Wire(StringBuilder sb, ref int uid, string type, string value, string label, string? ctl = null)
    {
        var t = type.Trim();
        if (t == "path" && RelativeOf(value) is { } relative)
            return BuildPath(sb, ref uid, relative, label);

        if (TestTools.ClusterMembers(t) is { } members && SplitLiteral(value) is { } parts && parts.Count == members.Count)
        {
            var fields = new List<(string Name, string Relative)>();
            for (var i = 0; i < members.Count; i++)
                if (members[i].Type.Trim() == "path" && members[i].Name.Length > 0 && !members[i].Name.Contains(',')
                    && RelativeOf(parts[i]) is { } rel)
                {
                    fields.Add((members[i].Name, rel));
                    parts[i] = "";
                }
            if (fields.Count > 0)
            {
                var constant = uid++;
                sb.AppendLine(Bound(TestTools.Constant(constant, type, "[" + string.Join(",", parts) + "]", label), ctl));
                var inputs = new List<string>();
                foreach (var (fieldName, fieldRelative) in fields)
                    inputs.Add($"{fieldName}:{BuildPath(sb, ref uid, fieldRelative, fieldName)}");
                var bundle = uid++;
                sb.AppendLine($"  <Node _name=\"Bundle By Name\" fields=\"{TestTools.Escape(string.Join(",", fields.Select(f => f.Name)))}\" " +
                              $"inputs=\"{TestTools.Escape(string.Join(",", inputs))},input cluster:{constant}.value\" " +
                              $"outputs=\"output cluster:{bundle}.output cluster\" uid=\"{bundle}\" uid_parent=\"root\"/>");
                return $"{bundle}.output cluster";
            }
        }

        var plain = uid++;
        sb.AppendLine(Bound(TestTools.Constant(plain, type, TestTools.ValueFor(type, value), label), ctl));
        return $"{plain}.value";
    }

    private string BuildPath(StringBuilder sb, ref int uid, string relative, string label)
    {
        if (_stripped is null)
        {
            var here = uid++;
            var strip = uid++;
            sb.AppendLine($"  <Node _name=\"Current VI's Path\" outputs=\"path:{here}.path\" uid=\"{here}\" uid_parent=\"root\"/>");
            sb.AppendLine($"  <Node _name=\"Strip Path\" inputs=\"path:{here}.path\" " +
                          $"outputs=\"stripped path:{strip}.stripped path,name:\" uid=\"{strip}\" uid_parent=\"root\"/>");
            _stripped = $"{strip}.stripped path";
        }
        var name = uid++;
        var build = uid++;
        sb.AppendLine(TestTools.Constant(name, "string", relative, $"{label} beside this VI"));
        sb.AppendLine($"  <Node _name=\"Build Path\" inputs=\"base path:{_stripped},name or relative path:{name}.value\" " +
                      $"outputs=\"appended path:{build}.appended path\" uid=\"{build}\" uid_parent=\"root\"/>");
        Built++;
        return $"{build}.appended path";
    }

    private static string Bound(string line, string? ctl) =>
        ctl is { Length: > 0 } && File.Exists(ctl)
            ? line.Replace(" type=\"", $" ctl=\"{TestTools.EscapeValue(Path.GetFullPath(ctl))}\" type=\"")
            : line;

    /// <summary>A cluster literal's top-level elements, or null when it is not `[...]`.</summary>
    internal static List<string>? SplitLiteral(string value)
    {
        var v = value.Trim();
        if (v.Length < 2 || v[0] != '[' || v[^1] != ']') return null;
        var parts = new List<string>();
        var depth = 0;
        var start = 1;
        for (var i = 1; i < v.Length - 1; i++)
        {
            if (v[i] == '[') depth++;
            else if (v[i] == ']') depth--;
            else if (v[i] == ',' && depth == 0)
            {
                parts.Add(v[start..i]);
                start = i + 1;
            }
        }
        parts.Add(v[start..^1]);
        return parts;
    }
}
