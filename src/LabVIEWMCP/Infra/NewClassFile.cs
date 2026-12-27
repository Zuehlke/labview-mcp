// =============================================================================================
// NewClassFile.cs - a NEW .lvclass (class or interface) as LabVIEW 2026's own project providers
// write it, composed with no LabVIEW (the file route of lvai_create_class and
// lvai_create_interface, 2026-12-24).
// =============================================================================================
using System.Buffers.Binary;
using System.Text;

namespace LabVIEWMcp.Infra;

/// <summary>
/// WHAT LabVIEW WRITES, read off 26 classes and interfaces its providers made on 2026-12-24
/// (docs/lvclass-creation.md §11): UTF-8 with a BOM, CRLF, one tab per level, the properties in name
/// order, the parents in name order under one <c>Parent Libraries</c> item, then the private data.
/// <list type="bullet">
/// <item>THE VERSION counts what was done to the class: 1.0.0.0 as created, +1 for a parent CLASS,
/// +1 for the fields (all of them in one step). <c>LowestCompatibleVersion</c> is 1.0.0.1 with a
/// parent class, else 1.0.0.0. An interface among the parents counts for neither;</item>
/// <item>THE HISTORY (<c>NI.LVClass.Geneology</c>, <see cref="History"/>) has one entry per such
/// step;</item>
/// <item>AN INTERFACE has <c>IsInterface</c> and neither private data nor history, transfer flag or
/// DVR flag, and stays at 1.0.0.0;</item>
/// <item><c>NI.Lib.SourceVersion</c> only in the running LabVIEW's version, as for a library
/// (<see cref="NewLibraryFile"/>, whose default banner is a new class's icon too).</item>
/// </list>
/// Composed from the same values and LabVIEW's own private data control, every property but the
/// icon's colour is LabVIEW's byte for byte (NewClassFileTests).
/// </summary>
internal static class NewClassFile
{
    /// <summary>A parent as its child names it: `Lib.lvlib:X.lvclass`, the URL, and what it is.</summary>
    internal sealed record Parent(string QualifiedName, string Url, bool IsInterface);

    /// <summary>The LVVersion (`26008000`) as the four bytes every blob of the class starts with.</summary>
    internal static uint Word(string lvVersion) => OwnerIconProperty.Version(lvVersion);

    internal static string Version(bool parentClass, bool fields) => $"1.0.0.{(parentClass ? 1 : 0) + (fields ? 1 : 0)}";

    /// <summary>
    /// The private data property's bytes: the version, the 25 constant bytes the icon's blob
    /// has as well, the control behind its length, four zero bytes.
    /// </summary>
    internal static byte[] Wrap(string lvVersion, ReadOnlySpan<byte> control)
    {
        var head = OwnerIconProperty.Constant;
        var blob = new byte[4 + head.Length + 4 + control.Length + 4];
        BinaryPrimitives.WriteUInt32BigEndian(blob, Word(lvVersion));
        head.CopyTo(blob, 4);
        var at = 4 + head.Length;
        BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(at), (uint)control.Length);
        control.CopyTo(blob.AsSpan(at + 4));
        return blob;
    }

    /// <summary>
    /// The mutation history of a class just created (the layout: <see cref="ClassGeneology"/>).
    /// Entry one is the empty class under LabVIEW Object. A parent class adds an entry whose cluster
    /// maps to -2 - the same empty cluster - and is announced by <c>00000001 FFFF</c> in the entry
    /// before; the fields add one with every index -1 and their defaults. Each entry ends in the
    /// parent of its time and that parent's save version: the RUNNING LabVIEW's, also in a class
    /// saved for an older one.
    /// </summary>
    /// <param name="control">The private data control; read only when there are fields.</param>
    /// <param name="defaults">The fields' defaults, flattened, in order.</param>
    internal static byte[] History(string className, string? parentClass, string runningVersion,
                                   byte[]? control, byte[] defaults)
    {
        var s = new MemoryStream();
        void Bytes(params byte[] b) => s.Write(b);
        void U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); s.Write(b); }
        void Pascal(string t) { var b = AnsiText.Windows1252.GetBytes(t); s.WriteByte(checked((byte)b.Length)); s.Write(b); }
        void Even() { if (s.Length % 2 != 0) s.WriteByte(0); }
        void To4() { while (s.Length % 4 != 0) s.WriteByte(0); }

        void EmptyCluster()
        {
            var name = AnsiText.Windows1252.GetBytes(className);
            var length = 7 + name.Length;
            Bytes(0, (byte)(length + length % 2), 0x40, 0x50, 0, 0);
            Pascal(className);
            if (length % 2 != 0) s.WriteByte(0);       // even in itself, wherever it starts
        }
        void ParentSection(string qualified, bool last, bool parentFollows = false)
        {
            To4();
            var names = qualified.Split(':');
            U32((uint)names.Length);
            foreach (var n in names) Pascal(n);
            Even();
            s.Write("PTH0"u8);
            Bytes(0, 0, 0, 0, 0, 0, 0, 0, 0);
            U32(Word(runningVersion));
            if (last) { s.Write(new byte[10]); return; }      // whatever the offset
            To4();
            U32(parentFollows ? 1u : 0u);
            if (parentFollows) Bytes(0xFF, 0xFF); else Bytes(0, 0);
            Bytes(0, 0);
        }

        U32(1);
        Pascal(className + ".lvclass");
        Even();
        s.Write("PTH0"u8);
        U32(0);
        U32(0);
        To4();
        U32(1u + (parentClass is null ? 0u : 1u) + (control is null ? 0u : 1u));

        const string root = "LabVIEW Object";
        s.Write(ClassGeneology.VersionBytes("1.0.0.0"));
        Bytes(0, 0, 0, 0, 1);
        EmptyCluster();
        Bytes(0, 1, 0, 0);
        U32(0);
        ParentSection(root, last: parentClass is null && control is null, parentFollows: parentClass is not null);
        if (parentClass is not null)
        {
            Even();
            s.Write(ClassGeneology.VersionBytes("1.0.0.1"));
            Bytes(0, 0, 0, 0, 1);
            EmptyCluster();
            Bytes(0, 1, 0, 0);
            U32(1);
            U32(0xFFFFFFFE);
            ParentSection(parentClass, last: control is null);
        }
        if (control is not null)
        {
            var (types, fields) = ClassGeneology.NestedEntryTypes(control, className + ".lvclass");
            Even();
            s.Write(ClassGeneology.VersionBytes(Version(parentClass is not null, fields: true)));
            Bytes(0);
            ClassGeneology.WriteTypes(s, types, fields);
            for (var i = 0; i < fields; i++) U32(0xFFFFFFFF);
            s.Write(defaults);
            ParentSection(parentClass ?? root, last: true);
        }
        return s.ToArray();
    }

    /// <summary>
    /// A field's default as the history stores it, from its AIXML type and literal: a cluster element
    /// by element, an enum by its index, an empty array as one zero length per dimension, a scalar
    /// through <see cref="ClassGeneology.FlattenDefault"/>. Refuses the rest.
    /// </summary>
    internal static byte[] Flatten(string type, string? literal)
    {
        var text = (literal ?? "").Trim();
        if (type.StartsWith("cluster{", StringComparison.Ordinal) && type.EndsWith('}'))
        {
            var elements = Tools.ClassFieldTools.SplitTopLevel(type["cluster{".Length..^1]);
            var values = text.Length == 0 ? [.. elements.Select(_ => "")]
                : text.StartsWith('[') && text.EndsWith(']') ? Tools.ClassFieldTools.SplitTopLevel(text[1..^1])
                : throw new ClassGeneology.Refused("fieldDefault", $"'{text}' is no cluster default");
            // a cluster of one empty string is `[]`, which splits into nothing
            if (values.Count == 0 && elements.Count == 1) values = [""];
            if (values.Count != elements.Count)
                throw new ClassGeneology.Refused("fieldDefault", $"{values.Count} values for the {elements.Count} elements of {type}");
            return [.. elements.Zip(values).SelectMany(e => Flatten(ElementType(e.First), e.Second))];
        }
        if (type.StartsWith("array", StringComparison.Ordinal))
        {
            if (text.Any(c => c is not ('[' or ']' or ' ')))
                throw new ClassGeneology.Refused("fieldDefault", "an array default with elements is not written in the file");
            var brace0 = type.IndexOf('{');
            var dimensions = type[..brace0] == "array" ? 1
                : type.StartsWith("array.", StringComparison.Ordinal) &&
                  int.TryParse(type["array.".Length..brace0], System.Globalization.NumberStyles.None,
                               System.Globalization.CultureInfo.InvariantCulture, out var n) && n is > 0 and < 64 ? n
                : throw new ClassGeneology.Refused("fieldType", $"'{type}' is no array type this route reads");
            return new byte[4 * dimensions];
        }
        var brace = type.IndexOf('{');
        if (brace > 0 && type.StartsWith("uint", StringComparison.Ordinal)) type = type[..brace];     // an enum: its index
        return ClassGeneology.FlattenDefault(type, text.Replace("\\2C", ",").Replace("\\3A", ":").Replace("\\5C", "\\"));
    }

    private static readonly System.Text.RegularExpressions.Regex Dimensions = new(@"^\.[0-9]+\{");

    /// <summary>`cluster{string.Id}.Entry` -> `cluster{string.Id}`: the type ends at the first dot outside braces, `array.2{` read as one.</summary>
    internal static string ElementType(string element)
    {
        var depth = 0;
        for (var i = 0; i < element.Length; i++)
            if (element[i] == '{') depth++;
            else if (element[i] == '}') depth--;
            else if (element[i] == '.' && depth == 0 && !(element[..i] == "array" && Dimensions.IsMatch(element[i..]))) return element[..i];
        return element;
    }

    /// <summary>
    /// The class's text (no BOM; <see cref="OwnerXmlEdit.Bytes"/> adds it). <paramref name="control"/>
    /// null makes an INTERFACE.
    /// </summary>
    internal static string Compose(string className, string lvVersion, string runningVersion, string iconText,
                                   byte[]? control, bool fields, byte[] defaults, IReadOnlyList<Parent> parents)
    {
        var parentClass = parents.FirstOrDefault(p => !p.IsInterface);
        var version = Version(parentClass is not null, fields);
        var t = new StringBuilder();
        void Line(int depth, string text) => t.Append('\t', depth).Append(text).Append("\r\n");
        void Property(string name, string type, string value) =>
            Line(1, $"<Property Name=\"{name}\" Type=\"{type}\">{value}</Property>");

        Line(0, "<?xml version='1.0' encoding='UTF-8'?>");
        Line(0, $"<LVClass LVVersion=\"{lvVersion}\">");
        Property("NI.Lib.Icon", "Bin", Escape(iconText));
        if (string.Equals(lvVersion, runningVersion, StringComparison.Ordinal))
            Property("NI.Lib.SourceVersion", "Int", ((int)Word(lvVersion)).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Property("NI.Lib.Version", "Str", control is null ? "1.0.0.0" : version);
        Property("NI.LV.All.SourceOnly", "Bool", "true");
        Property("NI.LVClass.ClassNameVisibleInProbe", "Bool", "true");
        if (control is null)
        {
            Property("NI.LVClass.IsInterface", "Bool", "true");
            Property("NI.LVClass.LowestCompatibleVersion", "Str", "1.0.0.0");
        }
        else
        {
            Property("NI.LVClass.DataValRefToSelfLimitedLibFlag", "Bool", "true");
            Property("NI.LVClass.FlattenedPrivateDataCTL", "Bin", LvClass.EncodeProperty(Wrap(lvVersion, control)));
            var history = History(className, parentClass?.QualifiedName, runningVersion, fields ? control : null, defaults);
            // LabVIEW ends the flattened string's own lines with CR CR LF
            t.Append("\t<Property Name=\"NI.LVClass.Geneology\" Type=\"Xml\"><String>\r\r\n<Name></Name>\r\r\n<Val>")
                .Append(LvClass.EncodeProperty(history)).Append("</Val>\r\r\n</String>\r\r\n</Property>\r\n");
            Property("NI.LVClass.IsTransferClass", "Bool", "false");
            Property("NI.LVClass.LowestCompatibleVersion", "Str", parentClass is null ? "1.0.0.0" : "1.0.0.1");
        }
        if (parents.Count > 0)
        {
            Line(1, "<Item Name=\"Parent Libraries\" Type=\"Parent Libraries\">");
            foreach (var p in parents.OrderBy(p => p.QualifiedName, LabViewNameOrder.Instance))
                Line(2, $"<Item Name=\"{Attribute(p.QualifiedName)}\" Type=\"Parent\" URL=\"{Attribute(p.Url)}\"/>");
            Line(1, "</Item>");
        }
        if (control is not null)
        {
            Line(1, $"<Item Name=\"{Attribute(className)}.ctl\" Type=\"Class Private Data\" URL=\"{Attribute(className)}.ctl\">");
            Line(2, "<Property Name=\"NI.LibItem.Scope\" Type=\"Int\">2</Property>");
            Line(1, "</Item>");
        }
        Line(0, "</LVClass>");
        return t.ToString();
    }

    /// <summary>
    /// How a new class names a parent: relative to the <c>.lvclass</c>, or <c>/&lt;vilib&gt;/...</c>
    /// (also user.lib and instr.lib) for one in the installation. Null for a parent inside an
    /// <c>.llb</c> or an add-on, whose spelling was not measured.
    /// </summary>
    internal static string? ParentUrl(string classPath, string parentPath)
    {
        var parent = Path.GetFullPath(parentPath);
        if (parent.Contains(".llb\\", StringComparison.OrdinalIgnoreCase)) return null;
        if (LvClass.InstallRootOf(parent) is { } root && LvClass.InstallRootOf(classPath) is null)
        {
            var inside = parent[(root.Length + 1)..].Replace('\\', '/');
            foreach (var (folder, alias) in new[] { ("vi.lib/", "vilib"), ("user.lib/", "userlib"), ("instr.lib/", "instrlib") })
                if (inside.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                    return $"/<{alias}>/{inside[folder.Length..]}";
            return null;
        }
        return LvClass.RelativeUrl(classPath, parent);
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string Attribute(string text) =>
        Escape(text).Replace("\"", "&quot;").Replace("'", "&apos;");
}
