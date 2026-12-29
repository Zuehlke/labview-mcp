using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LabVIEWMcp.Infra;

/// <summary>
/// Lets an author leave out of AIXML what the document already says elsewhere, and writes it
/// back in before anything reads the file:
///
///   1. <c>uid_parent</c> - from the NESTING. The nesting already decides where an element goes
///      (<see cref="AixmlCheck"/>, <c>uidParentContradictsNesting</c>), so the attribute only
///      repeated it. An element directly under <c>&lt;VI&gt;</c> gets <c>root</c>.
///   2. <c>outputs</c> whose every entry would read <c>Term:uid.Term</c> - from the REFERENCES. A
///      net <c>find.Found</c> read anywhere in the document, with no element declaring it, is
///      output <c>Found</c> of the element <c>uid="find"</c>, provided that element wrote no
///      <c>outputs</c> at all. An element that writes <c>outputs</c> keeps exactly what it wrote.
///      A Control or Constant nobody reads gets <c>outputs="value:"</c>, which the schema requires.
///
/// WHY. Measured 2026-12-20 over the 42 AIXML files agents wrote by hand in ATM run 12 and
/// Sprinkler run 2 (284 k characters): <c>uid_parent</c> was 11.4 % and self-named
/// <c>outputs</c> 10.7 % of them, and about two thirds of an agent's output tokens are AIXML.
/// Output tokens are the slow ones. <c>docs/ideen-atm12-sprinkler2.md</c> §3.1.
///
/// SAFETY, because this sits between an author and code generation:
///   - A document that leaves nothing out comes back BYTE FOR BYTE (the same string). Every
///     existing file, every export and every tool-authored helper is untouched.
///   - Attributes are INSERTED into the original text, right after the element's name; nothing
///     else moves, so line numbers in later messages still point at the author's file.
///   - Nothing is ever replaced: a written <c>uid_parent</c> or <c>outputs</c> wins.
///   - A net some element already declares is never derived a second time.
///   - A repeating terminal name (<c>element</c> of Unbundle or Index Array) is NOT derived: which
///      of the repeats was meant is not in the document. It is reported (<see cref="Result.NotDerived"/>),
///      and <see cref="AixmlCheck"/> turns that into an error.
/// </summary>
internal static class AixmlShorthand
{
    internal sealed record Result(
        string Xml,
        int ParentsAdded,
        int OutputsAdded,
        IReadOnlyList<string> NotDerived)
    {
        internal bool Changed => ParentsAdded + OutputsAdded > 0;
    }

    /// <summary>Elements whose outputs can be derived. Everything else - structures, frames,
    /// indicators, labels - either has no outputs or has them in attributes of its own.</summary>
    private static readonly HashSet<string> Derivable =
        new(StringComparer.Ordinal) { "Node", "Call", "Control", "Constant", "FixedConst", "Tunnel", "Left", "Right" };

    /// <summary>Elements whose only output terminal is <c>value</c>.</summary>
    private static readonly HashSet<string> SingleValue =
        new(StringComparer.Ordinal) { "Control", "Constant", "FixedConst", "Tunnel", "Left", "Right" };

    /// <summary>Attributes holding ONE net (or an inline expression on one), beside <c>inputs</c>.</summary>
    private static readonly string[] SingleNetAttributes = ["selectin", "cond", "count", "maxin", "timeoutin", "workersin"];

    /// <summary>
    /// May <paramref name="term"/> of this node repeat, so that a reference cannot say which repeat
    /// it means? Measured against the composer on 52 real files (2026-12-20): `Dequeue Element` has
    /// one `element` (refusing it broke `deq.xml`), and an Index Array with ONE `index` has one
    /// `element` too (refusing it broke five files, among them the `find-by-key` skeleton). What is
    /// left: an Unbundle, and an Index Array with more than one index.
    /// </summary>
    private static bool MayRepeat(XElement node, string term)
    {
        if (term != "element") return false;
        return (string?)node.Attribute("_name") switch
        {
            "Unbundle" => true,
            "Index Array" => AixmlShorthand.TermsIn((string?)node.Attribute("inputs"))
                                 .Count(t => t == "index") > 1,
            _ => false,
        };
    }

    /// <summary>The trailer after <c>&lt;/VI&gt;</c> that names nets: <c>dynreg</c> READS one,
    /// <c>dynout</c> DRIVES one (the reader writes both; aixml2vi.py reads them).</summary>
    private static readonly System.Text.RegularExpressions.Regex Trailer =
        new(@"^(dynreg|dynout)\s+uid=""[^""]*""\s+net=""([^""]*)""", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>...and <c>dynframe</c>, a frame's own pair of dynamic event terminals: <c>in</c> DRIVES a
    /// net inside the frame, <c>out</c> READS one.</summary>
    private static readonly System.Text.RegularExpressions.Regex FrameTrailer =
        new(@"^dynframe\s+uid=""[^""]*""\s+in=""([^""]*)""\s+out=""([^""]*)""", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static Result Expand(string xml)
    {
        var unchanged = new Result(xml, 0, 0, []);
        if (string.IsNullOrEmpty(xml)) return unchanged;

        XDocument document;
        try { document = XDocument.Parse(xml, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace); }
        catch (XmlException) { return unchanged; }   // the check reports a broken file in its own words

        if (document.Root is not { } root || root.Name.LocalName != "VI") return unchanged;

        var additions = new Dictionary<XElement, List<(string Name, string Value)>>();
        void Add(XElement e, string name, string value)
        {
            if (!additions.TryGetValue(e, out var list)) additions[e] = list = [];
            list.Add((name, value));
        }

        // 1. uid_parent from the nesting
        var parents = 0;
        foreach (var element in root.Descendants())
        {
            if (element.Attribute("uid") is null || element.Attribute("uid_parent") is not null) continue;
            var parent = element.Parent!;
            var parentUid = parent == root ? "root" : (string?)parent.Attribute("uid");
            if (string.IsNullOrEmpty(parentUid)) continue;   // nothing to name; the check says so
            Add(element, "uid_parent", parentUid);
            parents++;
        }

        // 2. outputs from the references
        var byUid = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var duplicate = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in root.Descendants())
            if ((string?)element.Attribute("uid") is { Length: > 0 } uid && !byUid.TryAdd(uid, element))
                duplicate.Add(uid);

        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in root.Descendants())
            foreach (var net in NetsIn((string?)element.Attribute("outputs")))
                declared.Add(net);
        var trailerReads = new List<string>();
        foreach (var instruction in document.Nodes().OfType<XProcessingInstruction>())
            if (instruction.Target == "lvmcp" && Trailer.Match(instruction.Data) is { Success: true } m)
                (m.Groups[1].Value == "dynout" ? (ICollection<string>)declared : trailerReads).Add(m.Groups[2].Value);
            else if (instruction.Target == "lvmcp" && FrameTrailer.Match(instruction.Data) is { Success: true } f)
            {
                declared.Add(f.Groups[1].Value);
                trailerReads.Add(f.Groups[2].Value);
            }

        var derived = new Dictionary<XElement, List<(string Term, string Net)>>();
        var notDerived = new List<string>();
        var refused = new HashSet<XElement>();
        foreach (var (net, _) in root.DescendantsAndSelf().SelectMany(e => ReferencedNets(e).Select(n => (n, e)))
                                     .Concat(trailerReads.Select(n => (n, root))))
            {
                if (declared.Contains(net)) continue;
                var dot = net.IndexOf('.');
                if (dot <= 0 || dot == net.Length - 1) continue;
                var uid = net[..dot];
                var term = net[(dot + 1)..];
                if (duplicate.Contains(uid) || !byUid.TryGetValue(uid, out var source)) continue;
                if (source.Attribute("outputs") is not null || !MayDerive(source)) continue;
                if (MayRepeat(source, term))
                {
                    var text = $"<{source.Name.LocalName} uid=\"{uid}\"> has no outputs, and `{net}` " +
                               $"reads its `{term}` - a terminal that repeats, so which one is meant is " +
                               "not in the document. Write that element's outputs in full.";
                    if (!notDerived.Contains(text)) notDerived.Add(text);
                    refused.Add(source);
                    continue;
                }
                if (!derived.TryGetValue(source, out var list)) derived[source] = list = [];
                if (!list.Any(p => p.Net == net)) list.Add((term, net));
            }

        // A control, constant, tunnel or shift-register end has ONE output, `value`. A net naming
        // any other terminal of it is a slip the check reports (terminalWithoutNetAttribute), not
        // a terminal to invent - so such an element is left exactly as written.
        foreach (var (element, list) in derived)
            if (SingleValue.Contains(element.Name.LocalName) && list.Any(p => p.Term != "value"))
                refused.Add(element);

        var outputs = 0;
        foreach (var (element, list) in derived)
        {
            if (refused.Contains(element)) continue;   // all or nothing per element
            Add(element, "outputs", string.Join(",", list.Select(p => p.Term + ":" + p.Net)));
            outputs++;
        }
        foreach (var element in root.Descendants())
            if (element.Name.LocalName is "Control" or "Constant"
                && element.Attribute("outputs") is null && !derived.ContainsKey(element) && !refused.Contains(element)
                && element.Attribute("uid") is not null)
            {
                Add(element, "outputs", "value:");
                outputs++;
            }

        if (additions.Count == 0) return unchanged with { NotDerived = notDerived };
        return new Result(Insert(xml, document, additions), parents, outputs, notDerived);
    }

    /// <summary>
    /// The path to read in place of <paramref name="aixmlPath"/>: the file itself when it leaves
    /// nothing out (or cannot be read - its reader reports that), otherwise an expanded copy under
    /// TEMP, kept so the document the tools actually read can be inspected.
    /// </summary>
    internal static string ExpandedPath(string aixmlPath)
    {
        string text;
        try { text = File.ReadAllText(aixmlPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                  or ArgumentException or NotSupportedException)
        {
            return aixmlPath;
        }
        var expanded = Expand(text);
        if (!expanded.Changed) return aixmlPath;
        var target = DerivedPath("expanded", aixmlPath, Path.GetFileName(aixmlPath));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, expanded.Xml, new UTF8Encoding(false));
            return target;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return aixmlPath;
        }
    }

    /// <summary>
    /// Where a rewritten copy of a source document goes: one folder per SOURCE path, so two
    /// Initialize.xml of one parallel batch never meet, and the folder count stays the number of
    /// files ever rewritten. The numbered and the repaired copy went by the file name alone until
    /// 2026-12-27: of two agents with an `edited.xml` each, one was answered for the other's document.
    /// </summary>
    internal static string DerivedPath(string kind, string aixmlPath, string fileName) =>
        Path.Combine(Path.GetTempPath(), "LabVIEWMCP", kind,
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                         Encoding.UTF8.GetBytes(Path.GetFullPath(aixmlPath).ToUpperInvariant())))[..12], fileName);

    private static bool MayDerive(XElement element)
    {
        var tag = element.Name.LocalName;
        if (!Derivable.Contains(tag)) return false;
        if (tag != "Tunnel") return true;

        // A tunnel's outputs are on the side its data leaves: inside a frame for an In tunnel,
        // at the structure for an Out tunnel. A loop has no frames and carries both on one element.
        var id = (string?)element.Attribute("_id") ?? "";
        var parent = element.Parent;
        if (parent is null) return false;
        if (parent.Name.LocalName == "CaseFrame") return id.StartsWith("In", StringComparison.Ordinal);
        var hasFrames = parent.Elements().Any(e => e.Name.LocalName == "CaseFrame");
        if (hasFrames) return id.StartsWith("Out", StringComparison.Ordinal);
        return id.StartsWith("In", StringComparison.Ordinal) || id.StartsWith("Out", StringComparison.Ordinal);
    }

    private static IEnumerable<string> ReferencedNets(XElement element)
    {
        foreach (var net in NetsIn((string?)element.Attribute("inputs"))) yield return net;
        foreach (var name in SingleNetAttributes)
            if ((string?)element.Attribute(name) is { Length: > 0 } value && value.Contains('.'))
                yield return value;
    }

    /// <summary>The terminal names of a <c>term:net,term:net</c> list.</summary>
    internal static IEnumerable<string> TermsIn(string? list)
    {
        if (string.IsNullOrEmpty(list)) yield break;
        foreach (var item in list.Split(','))
        {
            var colon = item.LastIndexOf(':');
            if (colon > 0) yield return item[..colon];
        }
    }

    /// <summary>The nets of a <c>term:net,term:net</c> list - the part after each LAST colon,
    /// as the composer reads it (<c>pairs()</c> in aixml2vi.py).</summary>
    internal static IEnumerable<string> NetsIn(string? list)
    {
        if (string.IsNullOrEmpty(list)) yield break;
        foreach (var item in list.Split(','))
        {
            var colon = item.LastIndexOf(':');
            var net = colon < 0 ? "" : item[(colon + 1)..];
            if (net.Length > 0) yield return net;
        }
    }

    private static string Insert(string xml, XDocument document,
                                 Dictionary<XElement, List<(string Name, string Value)>> additions)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < xml.Length; i++)
            if (xml[i] == '\n') lineStarts.Add(i + 1);

        var edits = new List<(int Offset, string Text)>();
        foreach (var (element, list) in additions)
        {
            var info = (IXmlLineInfo)element;
            var name = element.Name.LocalName;
            var offset = info.HasLineInfo() && info.LineNumber - 1 < lineStarts.Count
                ? lineStarts[info.LineNumber - 1] + info.LinePosition - 1
                : -1;
            if (offset <= 0 || offset + name.Length > xml.Length || xml[offset - 1] != '<'
                || string.CompareOrdinal(xml, offset, name, 0, name.Length) != 0)
                return Serialised(document, additions);   // never guess a position
            var text = string.Concat(list.Select(a => $" {a.Name}=\"{Escape(a.Value)}\""));
            edits.Add((offset + name.Length, text));
        }

        var builder = new StringBuilder(xml);
        foreach (var (offset, text) in edits.OrderByDescending(e => e.Offset))
            builder.Insert(offset, text);
        return builder.ToString();
    }

    /// <summary>The fallback when a position cannot be read: the same attributes, written by
    /// LINQ to XML. Correct, only the layout of the start tags may change.</summary>
    private static string Serialised(XDocument document,
                                     Dictionary<XElement, List<(string Name, string Value)>> additions)
    {
        foreach (var (element, list) in additions)
            foreach (var (name, value) in list)
                element.SetAttributeValue(name, value);
        var declaration = document.Declaration is { } d ? d + "\n" : "";
        return declaration + document.ToString(SaveOptions.DisableFormatting);
    }

    private static string Escape(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
             .Replace("<", "&lt;", StringComparison.Ordinal)
             .Replace("\"", "&quot;", StringComparison.Ordinal);
}
