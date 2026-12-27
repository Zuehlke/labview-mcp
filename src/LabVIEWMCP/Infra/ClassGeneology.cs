using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A class's MUTATION HISTORY - the decoded <c>NI.LVClass.Geneology</c> property - and the entry
/// LabVIEW appends to it when fields are added (lvai_add_class_field's file route,
/// docs/lvclass-creation.md §10i). Read off LabVIEW 2026's own adds on 2026-12-06: Pump.lvclass at
/// 1.0.0.1 with Gain/Mode/Rate, then two fields, then four with non-zero defaults; the blob after
/// each add is what <see cref="Append"/> rebuilds byte for byte from the blob before and LabVIEW's
/// new private data control (ClassGeneologyTests).
///
/// THE LAYOUT, all big-endian:
/// - a header: u32 name count, the class's qualified name as Pascal strings, padding to an even
///   offset, an empty path (<c>PTH0</c>, u32 0), four zero bytes and padding to 4 - then the u32
///   ENTRY COUNT (header measured on 22 classes, plain and library members, 2026-12-06);
/// - per class version one entry, starting at an even offset: the version as four u16
///   (1.0.0.2), one byte (0 in every entry seen), u32 type count and that many flattened type
///   descriptors - the fields in cluster order, then the private data TypeDef whose cluster names
///   them by index into this list - then u16 1 and u16 the TypeDef's index, u32 field count and
///   one i32 per field: its index in the PREVIOUS version, -1 for a new field. Then the cluster's
///   DEFAULT DATA flattened (a DBL 1.5 as 3FF8..., a string as u32 length and bytes, a bool one
///   byte, an empty path PTH0 00000004 0000 0000), zero padding to a 4-byte offset of the blob, and
///   the PARENT section (u32 name count, the parent's name, its path and a version), which
///   this copies from the last entry.
///
/// What it refuses (<see cref="Refused"/>), so the caller can let LabVIEW do the add: a blob it
/// cannot place the last entry in (its types must be the OLD control's, byte for byte), and any
/// field that is not a plain scalar - a typedef, a cluster, an array, an object.
/// </summary>
internal static class ClassGeneology
{
    internal sealed class Refused(string kind, string message) : Exception(message)
    {
        public string Kind { get; } = kind;
    }

    /// <summary>The history's encoded text in a .lvclass: group 2.</summary>
    internal static readonly System.Text.RegularExpressions.Regex Property = new(
        """(<Property Name="NI\.LVClass\.Geneology" Type="Xml"><String>\s*<Name></Name>\s*<Val>)([^<]*)(</Val>)""");

    /// <summary>The class version (<c>NI.Lib.Version</c>): group 2.</summary>
    internal static readonly System.Text.RegularExpressions.Regex LibVersion = new(
        """(<Property Name="NI\.Lib\.Version" Type="Str">)([^<]*)(</Property>)""");

    /// <summary>The private data control's text: group 2.</summary>
    internal static readonly System.Text.RegularExpressions.Regex PrivateData = new(
        """(<Property Name="NI\.LVClass\.FlattenedPrivateDataCTL" Type="Bin">)([^<]*)(</Property>)""");

    private const byte TypeDefCode = 0xF1;
    private const byte ClusterCode = 0x50;
    private const byte ArrayCode = 0x40;

    private static int U16(byte[] b, int at) => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at, 2));
    private static int U32(byte[] b, int at) => checked((int)BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at, 4)));
    private static int Align(int at, int to) => (at + to - 1) / to * to;

    /// <summary>The flattened type descriptors of a control's consolidated type list (VCTP).</summary>
    public static List<byte[]> ConsolidatedTypes(byte[] ctl)
    {
        var block = RsrcMap.Blocks(ctl, "VCTP") is { Count: > 0 } blocks ? blocks[0]
            : throw new Refused("noTypeTable", "the control has no consolidated type list (VCTP)");
        byte[] raw;
        using (var z = new ZLibStream(new MemoryStream(block, 4, block.Length - 4), CompressionMode.Decompress))
        using (var o = new MemoryStream())
        {
            z.CopyTo(o);
            raw = o.ToArray();
        }
        var count = U32(raw, 0);
        var at = 4;
        var types = new List<byte[]>(count);
        for (var i = 0; i < count; i++)
        {
            var length = U16(raw, at);
            if (length < 4 || at + length > raw.Length)
                throw new Refused("typeTableUnread", $"type descriptor {i} of the control does not parse");
            types.Add(raw[at..(at + length)]);
            at += length;
        }
        return types;
    }

    /// <summary>
    /// The type list of a history entry for a private data control: its fields' descriptors in
    /// cluster order, then the class's TypeDef with the cluster's indices renumbered into that list.
    /// Also the field labels.
    /// </summary>
    public static (List<byte[]> Types, List<string> Labels) EntryTypes(byte[] ctl, string classFile,
                                                                      bool typedefFields = false)
    {
        var types = ConsolidatedTypes(ctl);
        foreach (var td in types)
        {
            if (td[3] != TypeDefCode) continue;
            var names = new List<string>();
            var at = 8;
            var n = U32(td, at);
            at += 4;
            for (var i = 0; i < n; i++)
            {
                names.Add(AnsiText.Windows1252.GetString(td, at + 1, td[at]));
                at += 1 + td[at];
            }
            // the class, then its control; a class inside a library has the library before both
            // (PCTests, 2026-12-15: `PC Framework.lvlib`, `Message.lvclass`, ...). Until then only
            // a two-name TypeDef was read, and a library's class was refused as notPrivateData
            if (names.Count < 2 || !string.Equals(names[^2], classFile, StringComparison.OrdinalIgnoreCase))
                continue;
            if (td[at + 3] != ClusterCode)
                throw new Refused("notPrivateData", "the class's TypeDef holds no cluster");
            var fields = U16(td, at + 4);
            var entry = new List<byte[]>(fields + 1);
            var labels = new List<string>(fields);
            var typedef = (byte[])td.Clone();
            for (var i = 0; i < fields; i++)
            {
                var field = types[U16(td, at + 6 + 2 * i)];
                var body = typedefFields && field[3] == TypeDefCode ? TypedefBody(field) : field;
                if (body is null || !IsScalar(body[3]))
                    throw new Refused("fieldType",
                        $"field {i} is of type 0x{field[3]:X2}; only plain scalar fields are written in the file");
                entry.Add(field);
                labels.Add(Label(body));
                BinaryPrimitives.WriteUInt16BigEndian(typedef.AsSpan(at + 6 + 2 * i, 2), (ushort)i);
            }
            entry.Add(typedef);
            return (entry, labels);
        }
        throw new Refused("notPrivateData", $"the control carries no TypeDef of {classFile}");
    }

    /// <summary>
    /// The type list a NEW class's first entry with fields carries: as <see cref="EntryTypes"/>, but
    /// a field may be a cluster or a typedef of one. Its members stand BEFORE it in the list and it
    /// names them by index (Wide.lvclass of 2026-12-24: `Entry.ctl` = {Id, Balance} gave Id, Balance,
    /// then the TypeDef). An ARRAY names its element the same way, and a descriptor the list holds
    /// already is named again, not repeated: `Row.ctl` twice in `Pair.ctl` shares Name, Kind and Tags
    /// (Ref.lvclass of 2026-12-26). A refnum and an object are refused.
    /// </summary>
    public static (List<byte[]> Types, int Fields) NestedEntryTypes(byte[] ctl, string classFile)
    {
        var types = ConsolidatedTypes(ctl);
        var own = types.FirstOrDefault(td => td[3] == TypeDefCode && Names(td) is { Count: >= 2 } n &&
                                             string.Equals(n[^2], classFile, StringComparison.OrdinalIgnoreCase))
                  ?? throw new Refused("notPrivateData", $"the control carries no TypeDef of {classFile}");
        var entry = new List<byte[]>();

        int Emit(byte[] td)
        {
            var copy = (byte[])td.Clone();
            var at = copy[3] == TypeDefCode ? BodyAt(copy) : 0;
            if (at + 4 > copy.Length) throw new Refused("typeTableUnread", "a TypeDef of the control does not parse");
            if (copy[at + 3] == ClusterCode)
                for (int i = 0, n = U16(copy, at + 4); i < n; i++)
                    BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(at + 6 + 2 * i, 2), (ushort)Emit(types[U16(copy, at + 6 + 2 * i)]));
            else if (copy[at + 3] == ArrayCode)
            {
                var element = at + 6 + 4 * U16(copy, at + 4);
                BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(element, 2), (ushort)Emit(types[U16(copy, element)]));
            }
            else if (!IsScalar(copy[at + 3]) && copy[at + 3] != TimestampCode)
                throw new Refused("fieldType", $"a field is of type 0x{copy[at + 3]:X2}, which is not written in the file");
            var known = entry.FindIndex(e => e.AsSpan().SequenceEqual(copy));
            if (known >= 0) return known;
            entry.Add(copy);
            return entry.Count - 1;
        }

        Emit(own);
        return (entry, U16(own, BodyAt(own) + 4));
    }

    private static List<string> Names(byte[] td)
    {
        var names = new List<string>();
        var at = 12;
        for (var n = U32(td, 8); n > 0; n--)
        {
            names.Add(AnsiText.Windows1252.GetString(td, at + 1, td[at]));
            at += 1 + td[at];
        }
        return names;
    }

    private static int BodyAt(byte[] td)
    {
        var at = 12;
        for (var n = U32(td, 8); n > 0; n--) at += 1 + td[at];
        return at;
    }

    /// <summary>
    /// The type a TypeDef descriptor wraps (header, Flag1, u32 name count, Pascal names, then the
    /// body to the end), or null when it does not parse - a field bound to a <c>.ctl</c> (§10h). The
    /// body's own length word is not trusted: LabVIEW's bind wrote 0x0F over an 11-byte DBL.
    /// </summary>
    private static byte[]? TypedefBody(byte[] td)
    {
        if (td.Length < 12) return null;
        var at = 12;
        for (var n = U32(td, 8); n > 0; n--)
        {
            if (at >= td.Length) return null;
            at += 1 + td[at];
        }
        return at + 4 <= td.Length ? td[at..] : null;
    }

    /// <summary>numerics (incl. complex), enums, boolean, string, path.</summary>
    private const byte TimestampCode = 0x54;

    private static bool IsScalar(byte code) => code is (>= 0x01 and <= 0x0E) or (>= 0x15 and <= 0x18) or 0x21 or 0x30 or 0x32;

    /// <summary>A scalar descriptor's label: the Pascal string that ends it when flag 0x40 is set.</summary>
    private static string Label(byte[] td)
    {
        if ((td[2] & 0x40) == 0) return "";
        for (var start = td.Length - 1; start >= 4; start--)
        {
            var n = td[start];
            if (start + 1 + n == td.Length || start + 2 + n == td.Length && td[^1] == 0)
                if (n > 0 && td.AsSpan(start + 1, n).ToArray().All(c => c >= 0x20))
                    return AnsiText.Windows1252.GetString(td, start + 1, n);
        }
        return "";
    }

    /// <summary>How many bytes the flattened default of a scalar field takes at <paramref name="at"/>.</summary>
    private static int DataLength(byte code, byte[] data, int at) => code switch
    {
        0x01 or 0x05 or 0x15 or 0x21 => 1,
        0x02 or 0x06 or 0x16 => 2,
        0x03 or 0x07 or 0x09 or 0x17 => 4,
        0x04 or 0x08 or 0x0A or 0x0C or 0x18 => 8,
        0x0B or 0x0D or TimestampCode => 16,
        0x0E => 32,
        0x30 => 4 + U32(data, at),
        0x32 => 8 + U32(data, at + 4),
        _ => throw new Refused("fieldType", $"no default data length for type 0x{code:X2}"),
    };

    /// <summary>The version text as the entry's four u16.</summary>
    public static byte[] VersionBytes(string version)
    {
        var parts = version.Split('.');
        if (parts.Length != 4 || !parts.All(p => ushort.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            throw new Refused("badVersion", $"'{version}' is no four-part class version");
        var b = new byte[8];
        for (var i = 0; i < 4; i++)
            BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2 * i), ushort.Parse(parts[i], CultureInfo.InvariantCulture));
        return b;
    }

    /// <summary>LabVIEW's next version on a field add: the last part counted up (1.0.0.1 -> 1.0.0.2).</summary>
    public static string NextVersion(string version)
    {
        VersionBytes(version);
        var parts = version.Split('.');
        parts[3] = (int.Parse(parts[3], CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
        return string.Join('.', parts);
    }

    /// <summary>
    /// The history with the entry for <paramref name="newCtl"/> appended: its fields mapped onto the
    /// old ones by position (they are appended), the old defaults kept and <paramref name="newDefaults"/>
    /// (the new fields' flattened defaults, in order) after them.
    /// </summary>
    public static byte[] Append(byte[] old, byte[] oldCtl, byte[] newCtl, string classFile,
                                string oldVersion, string newVersion, byte[] newDefaults)
    {
        try
        {
            return AppendCore(old, oldCtl, newCtl, classFile, oldVersion, newVersion, newDefaults);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new Refused("geneologyUnread", "the class's history does not parse: " + e.Message);
        }
    }

    /// <summary>
    /// The history with its LAST entry's types replaced by <paramref name="newCtl"/>'s - what
    /// LabVIEW's bind of typedefs onto fields wrote (lvai_bind_class_fields' file route, §10h,
    /// measured on Fixtures/bind-class-fields 2026-12-06): version, entry count, index map, default
    /// data and parent section kept; each bound field's descriptor a TypeDef of its .ctl, and the
    /// class TypeDef with the control's new Flag1. Fields may already be bound.
    /// </summary>
    public static byte[] ReplaceLast(byte[] old, byte[] oldCtl, byte[] newCtl, string classFile, string version)
    {
        try
        {
            var (_, _, last, needleLength, oldTypes, oldLabels) = LastEntry(old, oldCtl, classFile, version, typedefFields: true);
            var (newTypes, newLabels) = EntryTypes(newCtl, classFile, typedefFields: true);
            if (!newLabels.SequenceEqual(oldLabels))
                throw new Refused("oldFieldsChanged", "the bound control's fields are not the class's fields");
            var (dataEnd, parentAt) = EntryEnd(old, last + needleLength, oldTypes, oldLabels.Count);
            var entry = new MemoryStream();
            entry.Write(old, 0, last + 9);
            WriteTypes(entry, newTypes);
            entry.Write(old, last + needleLength, dataEnd - (last + needleLength));   // index map, defaults
            while (entry.Length % 4 != 0) entry.WriteByte(0);
            entry.Write(old, parentAt, old.Length - parentAt);
            return entry.ToArray();
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new Refused("geneologyUnread", "the class's history does not parse: " + e.Message);
        }
    }

    /// <summary>The entry count's offset and value, and where the last entry starts: the one whose
    /// version and types are <paramref name="ctl"/>'s, byte for byte.</summary>
    private static (int CountAt, int Count, int Last, int NeedleLength, List<byte[]> Types, List<string> Labels)
        LastEntry(byte[] old, byte[] ctl, string classFile, string version, bool typedefFields = false)
    {
        var at = 4;
        for (var k = U32(old, 0); k > 0; k--) at += 1 + old[at];
        at = Align(at, 2);
        if (FlatPath.IndexIn(old, at) != at)
            throw new Refused("geneologyUnread", "no path where the history's header has one");
        var countAt = Align(at + 8 + U32(old, at + 4) + 4, 4);
        var count = U32(old, countAt);

        var (types, labels) = EntryTypes(ctl, classFile, typedefFields);
        var prefix = new MemoryStream();
        prefix.Write(VersionBytes(version));
        prefix.WriteByte(0);
        WriteTypes(prefix, types);
        var needle = prefix.ToArray();
        var last = old.AsSpan().LastIndexOf(needle);
        if (last < countAt + 4)
            throw new Refused("geneologyUnread",
                $"the history holds no entry for version {version} with the class's current fields");
        return (countAt, count, last, needle.Length, types, labels);
    }

    /// <summary>Where the last entry's default data ends and its parent section starts, from
    /// <paramref name="mapAt"/> (the index map after its types).</summary>
    private static (int DataEnd, int ParentAt) EntryEnd(byte[] old, int mapAt, List<byte[]> types, int fields)
    {
        var p = mapAt + 4 * fields;
        foreach (var td in types.Take(fields))
            p += DataLength((td[3] == TypeDefCode ? TypedefBody(td) ?? td : td)[3], old, p);
        var parentAt = Align(p, 4);
        if (old.AsSpan(p, parentAt - p).ContainsAnyExcept((byte)0))
            throw new Refused("geneologyUnread", "the last entry's default data does not end where its types say");
        var parent = old.AsSpan(parentAt);
        if (parent.Length < 12 || U32(old, parentAt) is < 1 or > 16 || FlatPath.IndexIn(parent) < 0)
            throw new Refused("geneologyUnread", "no parent section after the last entry");
        // THE LAST entry, not an earlier one with the same version and fields: after the parent's
        // path only its few trailing bytes (19 on every class seen) may follow, never another entry
        var path = FlatPath.IndexIn(parent);
        var tailAt = parentAt + path + 8 + U32(old, parentAt + path + 4);
        if (!IsHistoryTail(old, tailAt))
            throw new Refused("geneologyUnread", "the entry for the class's fields is not the history's last");
        return (p, parentAt);
    }

    /// <summary>
    /// The history's tail after the parent's path: 15 bytes, a u32 count, then that many
    /// u32-length strings - the class's EARLIER qualified names. Measured 2026-12-15 on PCTests'
    /// Message.lvclass, which had joined, left and joined PC Framework.lvlib: count 3,
    /// `Message.lvclass`, `PC Framework.lvlib:Message.lvclass`, `Message.lvclass` (103 bytes).
    /// A class never renamed has count 0 (19 bytes). Until then any tail over 32 bytes was taken
    /// for another entry, and such a class was refused.
    /// </summary>
    internal static bool IsHistoryTail(byte[] b, int at)
    {
        const int Fixed = 15;
        if (at < 0 || at + Fixed + 4 > b.Length) return false;
        var p = at + Fixed;
        var count = U32(b, p);
        p += 4;
        if (count is < 0 or > 64) return false;
        for (var i = 0; i < count; i++)
        {
            if (p + 4 > b.Length) return false;
            var n = U32(b, p);
            if (n is < 1 or > 1024 || p + 4 + n > b.Length) return false;
            p += 4 + n;
        }
        return p == b.Length;
    }

    private static byte[] AppendCore(byte[] old, byte[] oldCtl, byte[] newCtl, string classFile,
                                     string oldVersion, string newVersion, byte[] newDefaults)
    {
        // ---- the last entry: the OLD control's types, byte for byte, under the class's version
        var (countAt, count, last, needleLength, oldTypes, oldLabels) = LastEntry(old, oldCtl, classFile, oldVersion);
        const int flagAt = 8;
        var (p, parentAt) = EntryEnd(old, last + needleLength, oldTypes, oldLabels.Count);
        var oldData = old[(last + needleLength + 4 * oldLabels.Count)..p];
        var parent = old[parentAt..];

        // ---- the new entry
        var (newTypes, newLabels) = EntryTypes(newCtl, classFile);
        if (newLabels.Count < oldLabels.Count)
            throw new Refused("oldFieldsChanged", "the new control has fewer fields than the old");
        for (var i = 0; i < oldLabels.Count; i++)
            if (!newTypes[i].AsSpan().SequenceEqual(oldTypes[i]))
                throw new Refused("oldFieldsChanged", $"field '{oldLabels[i]}' is not the same in the new control");

        var start = Align(old.Length, 2);
        var entry = new MemoryStream();
        entry.Write(VersionBytes(newVersion));
        entry.WriteByte(old[last + flagAt]);
        WriteTypes(entry, newTypes);
        var map = new byte[4 * newLabels.Count];
        for (var i = 0; i < newLabels.Count; i++)
            BinaryPrimitives.WriteInt32BigEndian(map.AsSpan(4 * i), i < oldLabels.Count ? i : -1);
        entry.Write(map);
        entry.Write(oldData);
        entry.Write(newDefaults);
        while ((start + entry.Length) % 4 != 0) entry.WriteByte(0);
        entry.Write(parent);

        var result = new byte[start + entry.Length];
        old.CopyTo(result, 0);
        entry.ToArray().CopyTo(result, start);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(countAt, 4), (uint)(count + 1));
        return result;
    }

    /// <summary>
    /// The history with the entry LabVIEW appends when fields are DELETED (lvai_remove_class_field's
    /// file route, docs/lvclass-creation.md §10j). Measured 2026-12-15 on LabVIEW 2026: Gain deleted
    /// from Pump.lvclass (Gain, Speed, Rate at 1.0.0.1) gave 1.0.0.2 with one entry - the kept fields'
    /// descriptors and the new TypeDef, the index map [1, 2] (each kept field's index in the OLD
    /// entry) and the kept fields' default data, cut out of the old entry's
    /// (Fixtures/remove-class-field). <paramref name="kept"/> names the old index of each field of
    /// <paramref name="newCtl"/>, in order.
    /// </summary>
    public static byte[] AppendRemoved(byte[] old, byte[] oldCtl, byte[] newCtl, string classFile,
                                       string oldVersion, string newVersion, IReadOnlyList<int> kept)
    {
        try
        {
            var (countAt, count, last, needleLength, oldTypes, oldLabels) = LastEntry(old, oldCtl, classFile, oldVersion);
            const int flagAt = 8;
            var (p, parentAt) = EntryEnd(old, last + needleLength, oldTypes, oldLabels.Count);
            var parent = old[parentAt..];

            // each old field's default data, sliced by its type
            var slices = new List<byte[]>(oldLabels.Count);
            var at = last + needleLength + 4 * oldLabels.Count;
            foreach (var td in oldTypes.Take(oldLabels.Count))
            {
                var length = DataLength(td[3], old, at);
                slices.Add(old[at..(at + length)]);
                at += length;
            }
            if (at != p) throw new Refused("geneologyUnread", "the last entry's default data does not split into its fields");

            var (newTypes, newLabels) = EntryTypes(newCtl, classFile);
            if (newLabels.Count != kept.Count)
                throw new Refused("composedFieldsDiffer", $"the new control has {newLabels.Count} fields, {kept.Count} were to be kept");
            for (var i = 0; i < kept.Count; i++)
            {
                if (kept[i] < 0 || kept[i] >= oldLabels.Count)
                    throw new Refused("composedFieldsDiffer", $"kept field {i} names no old field");
                if (!newTypes[i].AsSpan().SequenceEqual(oldTypes[kept[i]]))
                    throw new Refused("oldFieldsChanged", $"field '{newLabels[i]}' is not the same in the new control");
            }

            var start = Align(old.Length, 2);
            var entry = new MemoryStream();
            entry.Write(VersionBytes(newVersion));
            entry.WriteByte(old[last + flagAt]);
            WriteTypes(entry, newTypes);
            var map = new byte[4 * kept.Count];
            for (var i = 0; i < kept.Count; i++)
                BinaryPrimitives.WriteInt32BigEndian(map.AsSpan(4 * i), kept[i]);
            entry.Write(map);
            foreach (var k in kept) entry.Write(slices[k]);
            while ((start + entry.Length) % 4 != 0) entry.WriteByte(0);
            entry.Write(parent);

            var result = new byte[start + entry.Length];
            old.CopyTo(result, 0);
            entry.ToArray().CopyTo(result, start);
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(countAt, 4), (uint)(count + 1));
            return result;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new Refused("geneologyUnread", "the class's history does not parse: " + e.Message);
        }
    }

    /// <summary>u32 count, the descriptors, u16 1, u16 the TypeDef's (last) index, u32 field count.</summary>
    internal static void WriteTypes(Stream s, List<byte[]> types, int? fields = null)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)types.Count);
        s.Write(b);
        foreach (var td in types) s.Write(td);
        BinaryPrimitives.WriteUInt16BigEndian(b, 1);
        BinaryPrimitives.WriteUInt16BigEndian(b[2..], (ushort)(types.Count - 1));
        s.Write(b);
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)(fields ?? types.Count - 1));
        s.Write(b);
    }

    /// <summary>
    /// A new scalar field's default as flattened data, from its AIXML type and literal (null = the
    /// type's empty default). Refuses what the file route does not write: a timestamp's own default, a non-empty
    /// path, a string outside ASCII.
    /// </summary>
    public static byte[] FlattenDefault(string type, string? literal)
    {
        var text = (literal ?? "").Trim();
        var inv = CultureInfo.InvariantCulture;
        byte[] Be(Action<byte[]> write, int size) { var b = new byte[size]; write(b); return b; }
        double D() => text.Length == 0 ? 0 : double.Parse(text, NumberStyles.Float, inv);
        long L() => text.Length == 0 ? 0 : long.Parse(text, NumberStyles.Integer, inv);
        ulong UL() => text.Length == 0 ? 0 : ulong.Parse(text, NumberStyles.Integer, inv);
        try
        {
            return type switch
            {
                "bool" => [(byte)(text.Equals("true", StringComparison.OrdinalIgnoreCase) ? 1 : 0)],
                "double" => Be(b => BinaryPrimitives.WriteDoubleBigEndian(b, D()), 8),
                "single" => Be(b => BinaryPrimitives.WriteSingleBigEndian(b, (float)D()), 4),
                "int8" => [unchecked((byte)checked((sbyte)L()))],
                "int16" => Be(b => BinaryPrimitives.WriteInt16BigEndian(b, checked((short)L())), 2),
                "int32" => Be(b => BinaryPrimitives.WriteInt32BigEndian(b, checked((int)L())), 4),
                "int64" => Be(b => BinaryPrimitives.WriteInt64BigEndian(b, L()), 8),
                "uint8" => [checked((byte)UL())],
                "uint16" => Be(b => BinaryPrimitives.WriteUInt16BigEndian(b, checked((ushort)UL())), 2),
                "uint32" => Be(b => BinaryPrimitives.WriteUInt32BigEndian(b, checked((uint)UL())), 4),
                "uint64" => Be(b => BinaryPrimitives.WriteUInt64BigEndian(b, UL()), 8),
                "timestamp" when text.Length == 0 => new byte[16],
                "string" when text.All(c => c is >= ' ' and <= '~') =>
                    [.. Be(b => BinaryPrimitives.WriteInt32BigEndian(b, text.Length), 4), .. Encoding.ASCII.GetBytes(text)],
                "path" when text.Length == 0 => [.. "PTH0"u8, 0, 0, 0, 4, 0, 0, 0, 0],
                _ => throw new Refused("fieldDefault",
                    $"a {type} field with default '{literal}' is not written in the file"),
            };
        }
        catch (Exception e) when (e is FormatException or OverflowException)
        {
            throw new Refused("fieldDefault", $"'{literal}' is no {type} default: {e.Message}");
        }
    }
}
