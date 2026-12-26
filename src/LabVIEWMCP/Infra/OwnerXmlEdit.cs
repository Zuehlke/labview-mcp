// ============================================================================================
// OwnerXmlEdit.cs - the description and the virtual folders of a .lvclass / .lvlib written into
// the FILE, as LabVIEW's own save lays them out, every other byte left as it was.
// ============================================================================================
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LabVIEWMcp.Infra;

/// <summary>
/// Text-level edits of an owner file - no XML re-serialisation, so what the edit does not touch
/// stays byte for byte (a re-serialised file would rewrite quoting, empty elements and the
/// multi-line values LabVIEW keeps in it).
///
/// WHAT LabVIEW WRITES, measured 2026-12-05 by a diff of a class (`Driver.lvclass`) and a library
/// (`Dosing Line.lvlib`), both kept for 20.0, before and after lvai_set_class_description and
/// lvai_move_to_folder on the LabVIEW route (LabVIEW 2026):
/// - the description is the top-level <c>NI.Lib.Description</c> property, between the other
///   properties in name order (before <c>NI.Lib.Icon</c>), the text XML-escaped (&amp; &lt; &gt;),
///   UTF-8 like the rest of the file, a line break CRLF;
/// - a member moved into a folder lands in it in name order, ignoring case (High Flow before Scale
///   Flow), a new folder in the owner's root the same way (Alpha before API, Format before
///   Helpers; the private data control stays first), indented one tab per level;
/// - a folder left empty is written self-closed, <c>&lt;Item Name="X" Type="Folder"/&gt;</c>.
/// The class save ALSO dropped <c>NI.Lib.SourceVersion</c>, re-flattened the private data control
/// in LabVIEW 2026's form and rewrote the Geneology's line breaks as CR CR LF - none of which was
/// asked for, and none of which this edit does.
/// </summary>
internal static class OwnerXmlEdit
{
    /// <summary>Item types that keep their place when something is inserted beside them.</summary>
    private static readonly string[] Pinned = ["Class Private Data", "Parent Libraries"];

    private static readonly Regex Attr = new("(\\w+)=\"([^\"]*)\"", RegexOptions.Compiled);

    // ------------------------------------------------------------------ file

    internal sealed record Text(string Content, bool Bom);

    internal static Text Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        return new Text(new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)), bom);
    }

    internal static byte[] Bytes(Text text) =>
        [.. (text.Bom ? new byte[] { 0xEF, 0xBB, 0xBF } : []), .. new UTF8Encoding(false).GetBytes(text.Content)];

    /// <summary>Write an owner's text back, the BOM as it was read (<see cref="Load"/>); a new file's is asked for.</summary>
    internal static Task WriteAsync(string path, Text text, CancellationToken ct = default) =>
        File.WriteAllBytesAsync(path, Bytes(text), ct);

    // ------------------------------------------------------------------ the tree

    private sealed record Line(string Value, bool Continuation);

    private sealed class Node
    {
        public required string Open;
        public string? Close;
        public bool SelfClosing => Close is null;
        public string Name = "";
        public string Type = "";
        public int Depth;
        public readonly List<object> Parts = [];   // Line or Node
    }

    private sealed class Doc
    {
        public readonly List<string> Before = [];  // declaration, root open tag
        public required Node Root;
        public readonly List<string> After = [];
        public string Nl = "\r";                   // what ends a line besides '\n'
    }

    private static int Tabs(string line) => line.Length - line.TrimStart('\t').Length;

    private static string Content(string line) => line.TrimEnd('\r');

    private static Doc Parse(string xml)
    {
        var lines = xml.Split('\n');
        var nl = xml.Contains("\r\n") ? "\r" : "";
        var i = 0;
        var doc = new Doc { Root = null!, Nl = nl };
        while (i < lines.Length && !Regex.IsMatch(Content(lines[i]), "^<(LVClass|Library)\\b")) doc.Before.Add(lines[i++]);
        if (i == lines.Length) throw new FormatException("No <LVClass> or <Library> root element.");
        var rootLine = Content(lines[i]);
        if (rootLine.EndsWith("/>")) throw new FormatException("The root element is empty.");
        var root = new Node { Open = lines[i++], Depth = 0, Type = "root" };
        var rootTag = rootLine.StartsWith("<LVClass") ? "</LVClass>" : "</Library>";
        var stack = new Stack<Node>();
        stack.Push(root);
        var inValue = false;
        for (; i < lines.Length; i++)
        {
            var line = lines[i];
            var c = Content(line);
            var top = stack.Peek();
            if (inValue)
            {
                top.Parts.Add(new Line(line, true));
                if (c.Contains("</Property>")) inValue = false;
                continue;
            }
            var t = c.TrimStart('\t');
            if (stack.Count == 1 && t == rootTag && Tabs(c) == 0)
            {
                root.Close = line;
                for (i++; i < lines.Length; i++) doc.After.Add(lines[i]);
                doc.Root = root;
                return doc;
            }
            if (t.StartsWith("<Item "))
            {
                var node = new Node { Open = line, Depth = Tabs(c), Close = "" };
                foreach (Match m in Attr.Matches(t[..(t.IndexOf('>') + 1)]))
                {
                    if (m.Groups[1].Value == "Name") node.Name = WebUtility.HtmlDecode(m.Groups[2].Value);
                    if (m.Groups[1].Value == "Type") node.Type = WebUtility.HtmlDecode(m.Groups[2].Value);
                }
                top.Parts.Add(node);
                if (t.EndsWith("/>")) node.Close = null;
                else stack.Push(node);
                continue;
            }
            if (t == "</Item>")
            {
                if (stack.Count == 1) throw new FormatException($"Unbalanced </Item> at line {i + 1}.");
                stack.Pop().Close = line;
                continue;
            }
            top.Parts.Add(new Line(line, false));
            if (t.StartsWith("<Property ") && !t.Contains("</Property>") && !t.EndsWith("/>")) inValue = true;
        }
        throw new FormatException("The root element is not closed.");
    }

    private static string Render(Doc doc)
    {
        var lines = new List<string>(doc.Before) { doc.Root.Open };
        void Emit(Node n)
        {
            foreach (var part in n.Parts)
                if (part is Line l) lines.Add(l.Value);
                else
                {
                    var child = (Node)part;
                    lines.Add(child.Open);
                    if (!child.SelfClosing) { Emit(child); lines.Add(child.Close!); }
                }
        }
        Emit(doc.Root);
        lines.Add(doc.Root.Close!);
        lines.AddRange(doc.After);
        return string.Join('\n', lines);
    }

    private static IEnumerable<Node> Walk(Node n)
    {
        foreach (var child in n.Parts.OfType<Node>())
        {
            yield return child;
            foreach (var deeper in Walk(child)) yield return deeper;
        }
    }

    private static Node? ParentOf(Node root, Node target) =>
        root.Parts.Contains(target) ? root : Walk(root).FirstOrDefault(n => n.Parts.Contains(target));

    private static string Shift(string line, int delta) =>
        delta >= 0 ? new string('\t', delta) + line : line[Math.Min(-delta, Tabs(line))..];

    private static void Reindent(Node n, int delta)
    {
        if (delta == 0) return;
        n.Depth += delta;
        n.Open = Shift(n.Open, delta);
        if (n.Close is { Length: > 0 }) n.Close = Shift(n.Close, delta);
        for (var i = 0; i < n.Parts.Count; i++)
            if (n.Parts[i] is Line { Continuation: false } l) n.Parts[i] = l with { Value = Shift(l.Value, delta) };
            else if (n.Parts[i] is Node child) Reindent(child, delta);
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    // ------------------------------------------------------------------ description

    /// <summary>The file with <c>NI.Lib.Description</c> set to <paramref name="description"/>.</summary>
    internal static string SetDescription(string xml, string description) =>
        SetProperty(xml, OwnerFile.DescriptionProperty, "Str",
                    Escape(description.Replace("\r\n", "\n").Replace('\r', '\n')).Split('\n'));

    internal const string IconProperty = "NI.Lib.Icon";

    /// <summary>
    /// The file with <c>NI.Lib.Icon</c> set to <paramref name="iconText"/> (LabVIEW's 6-bit text,
    /// <see cref="OwnerIconProperty"/>), on one line as LabVIEW writes it.
    /// </summary>
    internal static string SetIcon(string xml, string iconText) =>
        SetProperty(xml, IconProperty, "Bin", [Escape(iconText)]);

    /// <summary>
    /// The file with the top-level property <paramref name="key"/> replaced, or inserted before the
    /// first property whose name sorts after it; <paramref name="value"/> is the escaped value, one
    /// entry per line.
    /// </summary>
    private static string SetProperty(string xml, string key, string type, string[] value)
    {
        var doc = Parse(xml);
        var root = doc.Root;
        var fresh = new List<object>();
        for (var k = 0; k < value.Length; k++)
        {
            var text = (k == 0 ? $"\t<Property Name=\"{key}\" Type=\"{type}\">" : "") + value[k]
                       + (k == value.Length - 1 ? "</Property>" : "") + doc.Nl;
            fresh.Add(new Line(text, k > 0));
        }

        int? PropertyAt(int index, out string? name)
        {
            name = null;
            if (root.Parts[index] is not Line { Continuation: false } l) return null;
            var m = Regex.Match(Content(l.Value), "^\t<Property Name=\"([^\"]*)\"");
            if (!m.Success) return null;
            name = WebUtility.HtmlDecode(m.Groups[1].Value);
            return index;
        }

        int End(int start)
        {
            var end = start;
            if (!Content(((Line)root.Parts[start]).Value).Contains("</Property>"))
                while (end + 1 < root.Parts.Count && root.Parts[end + 1] is Line { Continuation: true }) end++;
            return end;
        }

        int? insertAt = null;
        var lastPropertyEnd = -1;
        for (var i = 0; i < root.Parts.Count; i++)
        {
            if (PropertyAt(i, out var name) is null) continue;
            var end = End(i);
            if (name == key)
            {
                root.Parts.RemoveRange(i, end - i + 1);
                root.Parts.InsertRange(i, fresh);
                return Render(doc);
            }
            if (insertAt is null && string.CompareOrdinal(name, key) > 0) insertAt = i;
            lastPropertyEnd = end;
        }
        var at = insertAt ?? (lastPropertyEnd >= 0 ? lastPropertyEnd + 1
                                                   : root.Parts.FindIndex(p => p is Node) is var n and >= 0 ? n
                                                   : root.Parts.Count);
        root.Parts.InsertRange(at, fresh);
        return Render(doc);
    }

    // ------------------------------------------------------------------ scope

    /// <summary>
    /// The access scope each item carries of its OWN (1 public, 2 private, 3 protected, 4 community):
    /// <c>NI.LibItem.Scope</c>, the one LabVIEW enforces; an item without it is public.
    /// </summary>
    internal static IReadOnlyDictionary<string, int> Scopes(string xml)
    {
        var scopes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in Walk(Parse(xml).Root).Where(n => n.Type != "Folder"))
            scopes.TryAdd(item.Name, item.Parts.OfType<Line>()
                .Select(l => Regex.Match(l.Value, "^\t*<Property Name=\"NI\\.LibItem\\.Scope\" Type=\"Int\">(\\d+)<"))
                .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).FirstOrDefault(1));
        return scopes;
    }

    /// <summary>
    /// The file with each item's scope set as LabVIEW's <c>Set Source Scope</c> writes it (measured
    /// 2026-12-24): <c>NI.LibItem.Scope</c> after the item's other properties, no line at all for
    /// public, and on a class member <c>NI.ClassItem.MethodScope</c> beside it - without which LabVIEW
    /// enforces the scope all the same, while MethodScope alone enforces nothing.
    /// </summary>
    internal static string SetScope(string xml, IReadOnlyList<string> items, int scope, bool classMembers)
    {
        var doc = Parse(xml);
        foreach (var name in items)
        {
            var hits = Walk(doc.Root).Where(n => n.Type != "Folder" && n.Name == name).ToList();
            if (hits.Count != 1) throw new FormatException($"{hits.Count} items are named '{name}'.");
            var item = hits[0];
            if (item.SelfClosing)
            {
                item.Open = Content(item.Open)[..^2].TrimEnd() + ">" + doc.Nl;
                item.Close = new string('\t', item.Depth) + "</Item>" + doc.Nl;
            }
            if (classMembers) Put(item, "NI.ClassItem.MethodScope", "UInt", scope, remove: false, doc.Nl);
            Put(item, "NI.LibItem.Scope", "Int", scope, remove: scope == 1, doc.Nl);
        }
        return Render(doc);

        static void Put(Node item, string key, string type, int value, bool remove, string nl)
        {
            var text = new string('\t', item.Depth + 1) + $"<Property Name=\"{key}\" Type=\"{type}\">{value}</Property>" + nl;
            string? NameOf(object part) =>
                part is Line { Continuation: false } l && Regex.Match(l.Value, "^\t*<Property Name=\"([^\"]*)\"") is { Success: true } m
                    ? m.Groups[1].Value : null;
            var at = item.Parts.FindIndex(p => NameOf(p) == key);
            if (at >= 0)
            {
                if (remove) item.Parts.RemoveAt(at);
                else item.Parts[at] = new Line(text, false);
                return;
            }
            if (remove) return;
            // LabVIEW writes an item's properties in name order, before any child item
            var before = item.Parts.FindIndex(p => p is Node || NameOf(p) is { } n && string.CompareOrdinal(n, key) > 0);
            item.Parts.Insert(before >= 0 ? before : item.Parts.Count, new Line(text, false));
        }
    }

    // ------------------------------------------------------------------ folders

    /// <summary>
    /// Insert <paramref name="node"/> among <paramref name="container"/>'s items where LabVIEW's
    /// save puts it: a `Friends List` first, then the items with no URL (folders), then files,
    /// each run in <see cref="LabViewNameOrder"/>. Under `NI.SortType` 3 the author's order
    /// stands and the item goes last. docs/library-creation.md §8c.
    /// </summary>
    private static void InsertSorted(Node container, Node node)
    {
        var at = -1;
        if (!AuthorOrdered(container))
        {
            var rank = Rank(node);
            for (var i = 0; i < container.Parts.Count; i++)
                if (container.Parts[i] is Node sibling && !Pinned.Contains(sibling.Type)
                    && (Rank(sibling) > rank
                        || Rank(sibling) == rank && LabViewNameOrder.Instance.Compare(sibling.Name, node.Name) > 0))
                {
                    at = i;
                    break;
                }
        }
        if (at < 0)
        {
            var last = container.Parts.FindLastIndex(p => p is Node);
            at = last >= 0 ? last + 1 : container.Parts.Count;
        }
        container.Parts.Insert(at, node);
    }

    private static int Rank(Node item) =>
        item.Type == "Friends List" ? 0 : Content(item.Open).Contains(" URL=\"", StringComparison.Ordinal) ? 2 : 1;

    private static bool AuthorOrdered(Node container) =>
        container.Parts.OfType<Line>().Any(l =>
            Content(l.Value).TrimStart('\t').StartsWith("<Property Name=\"NI.SortType\"", StringComparison.Ordinal)
            && Content(l.Value).Contains(">3</Property>", StringComparison.Ordinal));

    /// <summary>
    /// The file with each of <paramref name="items"/> listed as a VI item (`Name`, `URL` as the
    /// owner file writes it) in the root in name order - then moved into <paramref name="folder"/>
    /// when one is named. A BARE item, no properties: LabVIEW fills in its NI.ClassItem properties
    /// on its next save of the owner, and loads the member as it is (measured 2026-11-29 and
    /// 2026-12-06, docs/lvclass-creation.md §10g). A <paramref name="privateScope"/> item carries
    /// <c>NI.LibItem.Scope</c> 2 as its one property, the way LabVIEW writes a private member.
    /// </summary>
    internal static string AddItems(string xml, IReadOnlyList<(string Name, string Url)> items, string? folder,
                                    bool privateScope = false)
    {
        var doc = Parse(xml);
        foreach (var (name, url) in items)
        {
            if (Walk(doc.Root).Any(n => n.Type != "Folder" && n.Name == name))
                throw new FormatException($"An item named '{name}' is listed already.");
            var attr = (string s) => Escape(s).Replace("\"", "&quot;");
            var head = $"\t<Item Name=\"{attr(name)}\" Type=\"VI\" URL=\"{attr(url)}\"";
            var node = new Node { Open = head + "/>" + doc.Nl, Close = null, Name = name, Type = "VI", Depth = 1 };
            if (privateScope)
            {
                node.Open = head + ">" + doc.Nl;
                node.Close = "\t</Item>" + doc.Nl;
                node.Parts.Add(new Line("\t\t<Property Name=\"NI.LibItem.Scope\" Type=\"Int\">2</Property>" + doc.Nl, false));
            }
            InsertSorted(doc.Root, node);
        }
        var rendered = Render(doc);
        return folder is null ? rendered : MoveToFolder(rendered, folder, [.. items.Select(i => i.Name)]);
    }

    /// <summary>
    /// One accessor as NI's wizard lists it: <c>NI.ClassItem.Flags</c> 0 on dynamic dispatch and
    /// 0x1000000 static, <c>InvokeUsage</c> 1 without error terminals, else 2/3 for a static
    /// Read/Write and 4/5 for a dynamic one (docs/lvclass-creation.md §11).
    /// </summary>
    internal sealed record Accessor(string Name, string Url, string Field, int Flags, int InvokeUsage, int State);

    /// <summary>
    /// The class with each accessor listed as the wizard's save lists it - its six
    /// <c>NI.ClassItem</c> properties, in name order, in <paramref name="folder"/> when one is named.
    /// With <paramref name="asProperties"/> each sits in a <c>Property Definition</c> of its field,
    /// which is created beside the others when the class has none yet.
    /// </summary>
    internal static string AddAccessors(string xml, IReadOnlyList<Accessor> accessors, string? folder, bool asProperties)
    {
        var doc = Parse(xml);
        var target = folder is { Length: > 0 } ? FolderNode(doc, folder) : doc.Root;
        var attr = (string s) => Escape(s).Replace("\"", "&quot;");
        foreach (var a in accessors)
        {
            if (Walk(doc.Root).Any(n => n.Type == "VI" && string.Equals(n.Name, a.Name, StringComparison.OrdinalIgnoreCase)))
                throw new FormatException($"An item named '{a.Name}' is listed already.");
            var into = target;
            if (asProperties)
            {
                into = Walk(doc.Root).FirstOrDefault(n => n.Type == "Property Definition" && n.Name == a.Field)
                       ?? NewNode(doc, target, $"<Item Name=\"{attr(a.Field)}\" Type=\"Property Definition\">",
                                  a.Field, "Property Definition",
                                  [("NI.ClassItem.Property.LongName", "Str", Escape(a.Field)),
                                   ("NI.ClassItem.Property.ShortName", "Str", Escape(a.Field)),
                                   ("NI.ClassItem.Property.SortKey", "Int", "-1")]);
            }
            NewNode(doc, into, $"<Item Name=\"{attr(a.Name)}\" Type=\"VI\" URL=\"{attr(a.Url)}\">", a.Name, "VI",
                    [("NI.ClassItem.ExecutionSystem", "Int", "-1"),
                     ("NI.ClassItem.Flags", "Int", Number(a.Flags)),
                     ("NI.ClassItem.InvokeUsage", "UInt", Number(a.InvokeUsage)),
                     ("NI.ClassItem.MethodScope", "UInt", "1"),
                     ("NI.ClassItem.Priority", "Int", "1"),
                     ("NI.ClassItem.State", "Int", Number(a.State))]);
        }
        return Render(doc);
    }

    /// <summary>
    /// The class with its <c>Parent Libraries</c> changed: the links named in <paramref name="remove"/>
    /// (as the item spells them) out, <paramref name="add"/> in, in name order. The item is made as
    /// the first one when the class had no parent, and goes with its last link - LabVIEW's own save
    /// after <c>Write Parent Interfaces</c>, which touches neither the class's version nor its history
    /// (measured 2026-12-24, docs/lvclass-interfaces.md).
    /// </summary>
    internal static string ChangeParents(string xml, IReadOnlyList<(string Name, string Url)> add, IReadOnlyList<string> remove)
    {
        var doc = Parse(xml);
        var parents = doc.Root.Parts.OfType<Node>().FirstOrDefault(n => n.Type == ParentLibraries);
        foreach (var name in remove)
        {
            var link = parents?.Parts.OfType<Node>().FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase))
                       ?? throw new FormatException($"No parent item '{name}' is listed.");
            parents!.Parts.Remove(link);
        }
        if (add.Count > 0)
        {
            if (parents is null)
            {
                parents = new Node
                {
                    Open = $"\t<Item Name=\"{ParentLibraries}\" Type=\"{ParentLibraries}\">{doc.Nl}", Close = $"\t</Item>{doc.Nl}",
                    Name = ParentLibraries, Type = ParentLibraries, Depth = 1,
                };
                var first = doc.Root.Parts.FindIndex(p => p is Node);
                doc.Root.Parts.Insert(first < 0 ? doc.Root.Parts.Count : first, parents);
            }
            Opened(doc, parents);
            foreach (var (name, url) in add)
            {
                if (parents.Parts.OfType<Node>().Any(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)))
                    throw new FormatException($"A parent item '{name}' is listed already.");
                InsertSorted(parents, new Node
                {
                    Open = $"\t\t<Item Name=\"{Attribute(name)}\" Type=\"Parent\" URL=\"{Attribute(url)}\"/>{doc.Nl}",
                    Close = null, Name = name, Type = "Parent", Depth = 2,
                });
            }
        }
        if (parents is not null && !parents.Parts.OfType<Node>().Any()) doc.Root.Parts.Remove(parents);
        return Render(doc);
    }

    /// <summary>A friend as its owner lists it: `Friended Library` (a .lvlib or .lvclass) or `Friended VI`.</summary>
    internal sealed record Friend(string Name, string Type, string Url);

    private const string FriendsList = "Friends List";

    /// <summary>The friends the owner lists, in file order.</summary>
    internal static IReadOnlyList<Friend> Friends(string xml) =>
        [.. FriendNodes(Parse(xml)).Select(n => new Friend(n.Name, n.Type, UrlOf(n)))];

    private static IEnumerable<Node> FriendNodes(Doc doc) =>
        doc.Root.Parts.OfType<Node>().FirstOrDefault(n => n.Type == FriendsList)?.Parts.OfType<Node>() ?? [];

    private static string UrlOf(Node item) =>
        Regex.Match(Content(item.Open), " URL=\"([^\"]*)\"") is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value) : "";

    /// <summary>
    /// The owner with friends added and removed: the list the FIRST item, a new friend last in it, and
    /// no list left when the last friend goes, as in LabVIEW's own files (docs/lvlib-lvclass-structure.md
    /// §1a). A friend with the URL of a listed one takes its place - its name changed, as a class's
    /// does when it joins a library.
    /// </summary>
    internal static string ChangeFriends(string xml, IReadOnlyList<Friend> add, IReadOnlyList<string> removeNames)
    {
        var doc = Parse(xml);
        var list = doc.Root.Parts.OfType<Node>().FirstOrDefault(n => n.Type == FriendsList);
        foreach (var name in removeNames)
        {
            var friend = list?.Parts.OfType<Node>().FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase))
                         ?? throw new FormatException($"No friend '{name}' is listed.");
            list!.Parts.Remove(friend);
        }
        if (add.Count > 0)
        {
            if (list is null)
            {
                list = new Node
                {
                    Open = $"\t<Item Name=\"{FriendsList}\" Type=\"{FriendsList}\">{doc.Nl}", Close = $"\t</Item>{doc.Nl}",
                    Name = FriendsList, Type = FriendsList, Depth = 1,
                };
                var first = doc.Root.Parts.FindIndex(p => p is Node);
                doc.Root.Parts.Insert(first < 0 ? doc.Root.Parts.Count : first, list);
            }
            Opened(doc, list);
            foreach (var friend in add)
            {
                var node = new Node
                {
                    Open = $"\t\t<Item Name=\"{Attribute(friend.Name)}\" Type=\"{friend.Type}\" URL=\"{Attribute(friend.Url)}\"/>{doc.Nl}",
                    Close = null, Name = friend.Name, Type = friend.Type, Depth = 2,
                };
                var at = list.Parts.FindIndex(p => p is Node n && string.Equals(UrlOf(n), friend.Url, StringComparison.OrdinalIgnoreCase));
                if (at >= 0) list.Parts[at] = node;
                else list.Parts.Add(node);
            }
        }
        if (list is not null && !list.Parts.OfType<Node>().Any()) doc.Root.Parts.Remove(list);
        return Render(doc);
    }

    /// <summary>
    /// The class with an override listed as NI's provider lists it: <c>NI.ClassItem.Flags</c> is the
    /// VI's reentrancy (0x1000000, and 0x80 for shared clones), <c>InvokeUsage</c> what the parent's
    /// item says, the scope the parent's, in both of its properties unless public
    /// (47 overrides, 2026-12-24). LabVIEW writes the state word anew on its next save.
    /// </summary>
    internal static string AddOverride(string xml, string name, string url, int reentrant, int priority, int invokeUsage, int scope)
    {
        var doc = Parse(xml);
        if (Walk(doc.Root).Any(n => n.Type == "VI" && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new FormatException($"An item named '{name}' is listed already.");
        List<(string, string, string)> properties =
        [
            ("NI.ClassItem.ExecutionSystem", "Int", "-1"),
            ("NI.ClassItem.Flags", "Int", Number(reentrant)),
            ("NI.ClassItem.InvokeUsage", "UInt", Number(invokeUsage)),
            ("NI.ClassItem.MethodScope", "UInt", Number(scope)),
            ("NI.ClassItem.Priority", "Int", Number(priority)),
            ("NI.ClassItem.State", "Int", Number(OverrideState)),
        ];
        if (scope != 1) properties.Add(("NI.LibItem.Scope", "Int", Number(scope)));
        NewNode(doc, doc.Root, $"<Item Name=\"{Attribute(name)}\" Type=\"VI\" URL=\"{Attribute(url)}\">", name, "VI", properties);
        return Render(doc);
    }

    /// <summary>The state word of a compiled override that calls its parent, as LabVIEW 2026 saved it.</summary>
    private const int OverrideState = 1353196048;

    private const string ParentLibraries = "Parent Libraries";

    private static string Attribute(string text) => Escape(text).Replace("\"", "&quot;").Replace("'", "&apos;");

    private static string Number(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static Node NewNode(Doc doc, Node parent, string open, string name, string type,
                                IReadOnlyList<(string Key, string Type, string Value)> properties)
    {
        var depth = parent.Depth + 1;
        var tabs = new string('\t', depth);
        var node = new Node { Open = tabs + open + doc.Nl, Close = $"{tabs}</Item>{doc.Nl}", Name = name, Type = type, Depth = depth };
        foreach (var (key, kind, value) in properties)
            node.Parts.Add(new Line($"{tabs}\t<Property Name=\"{key}\" Type=\"{kind}\">{value}</Property>{doc.Nl}", false));
        InsertSorted(parent, node);
        return node;
    }

    /// <summary>
    /// The file with each item of <paramref name="items"/> (names as the owner spells them) moved
    /// into the folder <paramref name="folder"/>, which is created in the root when missing.
    /// </summary>
    internal static string MoveToFolder(string xml, string folder, IReadOnlyList<string> items)
    {
        var doc = Parse(xml);
        var root = doc.Root;
        var target = FolderNode(doc, folder);

        foreach (var name in items)
        {
            var hits = Walk(root).Where(n => n.Type != "Folder" && n.Name == name).ToList();
            if (hits.Count != 1) throw new FormatException($"{hits.Count} items are named '{name}'.");
            var item = hits[0];
            var from = ParentOf(root, item)!;
            from.Parts.Remove(item);
            if (from.Type == "Folder" && from != target && from.Parts.Count == 0)
            {
                // LabVIEW writes a folder left empty self-closed
                from.Open = Content(from.Open)[..^1] + "/>" + doc.Nl;
                from.Close = null;
            }
            Reindent(item, target.Depth + 1 - item.Depth);
            InsertSorted(target, item);
        }
        return Render(doc);
    }

    /// <summary>
    /// The folder <paramref name="folder"/> names (<see cref="OwnerFolderSpec"/>), opened for
    /// children. A bare NAME is searched anywhere, must be unique and is created in the root when
    /// missing; a PATH is walked from the root, ignoring case, and each missing level is created
    /// in its parent in name order, one tab deeper - LabVIEW's layout of a nested folder.
    /// </summary>
    private static Node FolderNode(Doc doc, string folder)
    {
        if (!OwnerFolderSpec.IsPath(folder))
        {
            var named = Walk(doc.Root).Where(n => n.Type == "Folder" && n.Name == folder).ToList();
            if (named.Count > 1) throw new FormatException($"{named.Count} folders are named '{folder}'.");
            return Opened(doc, named.FirstOrDefault() ?? NewFolder(doc, doc.Root, folder));
        }

        var segments = OwnerFolderSpec.Segments(folder)
                       ?? throw new FormatException($"'{folder}' is not a folder path.");
        var at = doc.Root;
        foreach (var name in segments)
        {
            var hits = at.Parts.OfType<Node>()
                .Where(n => n.Type == "Folder" && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (hits.Count > 1) throw new FormatException($"{hits.Count} folders are named '{name}' in one parent.");
            at = Opened(doc, hits.FirstOrDefault() ?? NewFolder(doc, at, name));
        }
        return at;
    }

    private static Node NewFolder(Doc doc, Node parent, string name)
    {
        var depth = parent.Depth + 1;
        var tabs = new string('\t', depth);
        var node = new Node
        {
            Open = $"{tabs}<Item Name=\"{Escape(name).Replace("\"", "&quot;")}\" Type=\"Folder\">{doc.Nl}",
            Close = $"{tabs}</Item>{doc.Nl}", Name = name, Type = "Folder", Depth = depth,
        };
        InsertSorted(parent, node);
        return node;
    }

    /// <summary>A self-closed (empty) folder rewritten with an open and a close line.</summary>
    private static Node Opened(Doc doc, Node folder)
    {
        if (!folder.SelfClosing) return folder;
        folder.Open = Content(folder.Open)[..^2].TrimEnd() + ">" + doc.Nl;
        folder.Close = new string('\t', folder.Depth) + "</Item>" + doc.Nl;
        return folder;
    }
}
