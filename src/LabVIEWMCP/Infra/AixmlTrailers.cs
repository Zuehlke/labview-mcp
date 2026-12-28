using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LabVIEWMcp.Infra;

/// <summary>
/// The <c>&lt;?lvmcp ...?&gt;</c> lines after <c>&lt;/VI&gt;</c> name elements by uid. A server step that renumbers an
/// element takes its lines along: left behind, the class of an object, a control's place or a register's type named
/// nothing any more - NI's Generate Table Data.vi, whose class terminal has uid 11, was refused as `a class object
/// needs its class named` (measured 2026-12-28).
/// </summary>
internal static partial class AixmlTrailers
{
    /// <summary>Renames the uids of <paramref name="map"/> in every line. <paramref name="nets"/>: net names
    /// (<c>net="reg.value"</c>) follow too, for a caller that renames them in the document.</summary>
    internal static void Rename(XDocument document, IReadOnlyDictionary<string, string> map, bool nets = false)
    {
        if (map.Count == 0) return;
        string New(string uid) => map.TryGetValue(uid, out var to) ? to : uid;
        foreach (var line in document.Nodes().OfType<XProcessingInstruction>().Where(p => p.Target == "lvmcp"))
        {
            var kind = line.Data.Split(' ', 2)[0];
            if (kind == "polymorph") continue;      // its uids are the instances' own, not this document's
            line.Data = Attribute().Replace(line.Data, m =>
            {
                var (name, value) = (m.Groups[1].Value, m.Groups[2].Value);
                value = name switch
                {
                    "uid" => New(value),
                    "uids" => string.Join(',', value.Split(',').Select(New)),
                    "at" or "page" when kind == "place" => string.Join(' ', value.Split(' ').Select(entry =>
                        // uid:top,left or, for what lies in a cluster or array, uid.0.e:...
                        entry.IndexOfAny(['.', ':']) is > 0 and var end ? New(entry[..end]) + entry[end..] : entry)),
                    "net" when nets && value.IndexOf('.') is > 0 and var dot => New(value[..dot]) + value[dot..],
                    _ => value,
                };
                return $"{name}=\"{value}\"";
            });
        }
    }

    [GeneratedRegex("(?<![\\w-])([\\w-]+)=\"([^\"]*)\"")]
    private static partial Regex Attribute();
}
