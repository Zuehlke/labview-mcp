// =============================================================================
// FlatPath.cs - a flattened path as LabVIEW stores one in a file, both forms, and
// a NAME's bytes. One name sits in a LabVIEW file in two encodings.
// =============================================================================
using System.Buffers.Binary;
using System.Text;

namespace LabVIEWMcp.Infra;

/// <summary>
/// <c>PTH0</c>: a big-endian u32 length of what follows, a u16 kind (0 absolute or symbolic, 1
/// relative, 2 not a path, 3 a network share), a u16 component count, then each component with a
/// one-byte length in Windows-1252. <c>PTH2</c>: the u32 length, a four-letter kind, then the
/// components to the end, each with a two-byte length in UTF-8. LabVIEW 2026 writes <c>PTH2</c>
/// where a component is not ASCII and <c>PTH0</c> everywhere else (measured 2026-12-24 on
/// `Größe.lvclass`); the qualified NAME beside the path is Windows-1252 in both cases. Until then
/// only <c>PTH0</c> was read, so a caller of `Länge.vi` was not seen as one.
/// </summary>
internal static class FlatPath
{
    internal sealed record Parsed(int Kind, IReadOnlyList<string> Parts, int End);

    /// <summary>Where the next path record starts at or after <paramref name="from"/>, -1 for none.</summary>
    internal static int IndexIn(ReadOnlySpan<byte> block, int from = 0)
    {
        while (from < block.Length)
        {
            var hit = block[from..].IndexOf("PTH"u8);
            if (hit < 0) return -1;
            from += hit;
            if (from + 3 < block.Length && block[from + 3] is (byte)'0' or (byte)'1' or (byte)'2') return from;
            from += 3;
        }
        return -1;
    }

    /// <summary>The path at <paramref name="at"/>; null where the bytes do not add up to one.</summary>
    internal static Parsed? Parse(ReadOnlySpan<byte> b, int at)
    {
        if (at < 0 || at + 12 > b.Length || !b[at..].StartsWith("PTH"u8)) return null;
        var length = BinaryPrimitives.ReadUInt32BigEndian(b[(at + 4)..]);
        if (length < 4 || at + 8 + (long)length > b.Length) return null;
        var end = at + 8 + (int)length;
        var c = at + 12;
        var parts = new List<string>();
        if (b[at + 3] == '0')
        {
            var count = BinaryPrimitives.ReadUInt16BigEndian(b[(at + 10)..]);
            for (var i = 0; i < count; i++)
            {
                if (c >= end || c + 1 + b[c] > end) return null;
                parts.Add(AnsiText.Windows1252.GetString(b.Slice(c + 1, b[c])));
                c += 1 + b[c];
            }
            return c == end ? new Parsed(BinaryPrimitives.ReadUInt16BigEndian(b[(at + 8)..]), parts, end) : null;
        }
        int kind;
        var ident = b.Slice(at + 8, 4);
        if (ident.SequenceEqual("abs "u8)) kind = 0;
        else if (ident.SequenceEqual("rel "u8)) kind = 1;
        else if (ident.SequenceEqual("!pth"u8)) kind = 2;
        else if (ident.SequenceEqual("unc "u8)) kind = 3;
        else return null;
        while (c < end)
        {
            if (c + 2 > end) return null;
            int n = BinaryPrimitives.ReadUInt16BigEndian(b[c..]);
            if (c + 2 + n > end) return null;
            parts.Add(Text(b.Slice(c + 2, n), utf8: b[at + 3] == '2'));
            c += 2 + n;
        }
        return new Parsed(kind, parts, end);
    }

    private static string Text(ReadOnlySpan<byte> b, bool utf8)
    {
        if (utf8)
            try { return new UTF8Encoding(false, true).GetString(b); }
            catch (DecoderFallbackException) { }
        return AnsiText.Windows1252.GetString(b);
    }

    /// <summary>A name's bytes in a link record, or null for one Windows-1252 cannot spell - no
    /// LabVIEW file holds such a name.</summary>
    internal static byte[]? NameBytes(string name)
    {
        try { return AnsiText.Windows1252.GetBytes(name); }
        catch (EncoderFallbackException) { return null; }
    }
}
