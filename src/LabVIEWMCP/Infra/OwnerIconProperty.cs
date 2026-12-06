// ============================================================================================
// OwnerIconProperty.cs - the NI.Lib.Icon property of a .lvclass / .lvlib, encoded from a 32x32
// image and decoded again, with no LabVIEW.
// ============================================================================================
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A class's or a library's icon is ONE property of the owner file,
/// <c>&lt;Property Name="NI.Lib.Icon" Type="Bin"&gt;</c>. Decoded 2026-12-06 from LabVIEW's own
/// writes (lvai_set_owner_icon on LabVIEW's route, a class and a library, LabVIEW 2026, plus seven
/// fixtures written by LabVIEW 2020 and 2026):
/// <list type="bullet">
/// <item>THE TEXT is LabVIEW's 6-bit binary encoding: each character is 0x21 + six bits, the bits
/// taken most significant first, the last character padded with zero bits; XML-escaped in the file.
/// The re-encoding of every decoded fixture was its text character for character.</item>
/// <item>THE BYTES: the owner's LVVersion as a big-endian u32 (<c>20008000</c> is 0x20008000), 25
/// constant bytes (<see cref="Constant"/>), a u32 block length (4 + the zlib stream's length), the
/// u32 2496 (the uncompressed size), the zlib stream, then four zero bytes.</item>
/// <item>THE 2496 UNCOMPRESSED BYTES are two LabVIEW Image Data clusters, big-endian: imageType 0,
/// depth, image (i32 length + bytes), mask (i32 length + bytes), colors (i32 count + u32 each),
/// rectangle (4 x i16: 0 0 32 32). First the 8-bit image - 1024 palette indices, a 128-byte mask,
/// LabVIEW's 256 colours (the Mac OS table with index 0 WHITE, as LabVIEW writes it, not pylabview's
/// F1F1F1); then the 1-bit image - 128 bytes (1 = black), the same mask, the colours 00FFFFFF
/// 00000000.</item>
/// </list>
/// WHAT IS LabVIEW's AND WHAT IS OURS. Measured on four PNGs (web-safe blocks, an off-cube ramp,
/// two of 1024 random colours, an alpha ramp): a pixel is in the MASK where its alpha is 14 or
/// more (13 and less: transparent) AND it is not white - an opaque FFFFFF pixel is outside the
/// mask, white being a template's transparent colour (every icon set from a PNG among 26 fixtures
/// agrees; icons drawn in the icon editor carry their own masks); a transparent pixel is stored
/// white, a partly transparent one laid over white; a web-safe colour is stored as its cube
/// index, identical to LabVIEW's. An off-cube colour is ours: LabVIEW's Set Icon
/// picked another colour than the nearest one for 3-4 % of random colours, by a rule no metric,
/// table or dither tried reproduced (docs/class-icons.md §9c), so this encoder takes the NEAREST
/// colour of the table, as the composer's write_icon does for a VI. The 1-bit image is likewise
/// ours: the chosen colour's luminance (0.299 R + 0.587 G + 0.114 B) below 128 is black; LabVIEW's
/// own matched that on all but 2 of 180 colours that it mapped one way only. The zlib stream is
/// .NET's: LabVIEW reads any valid stream (it does not match LabVIEW's own byte for byte).
/// </summary>
internal static class OwnerIconProperty
{
    internal const int Size = 32;
    internal const int UncompressedSize = 2496;

    /// <summary>The alpha from which a pixel is in the mask, measured (13 is out, 14 is in).</summary>
    internal const int MaskAlpha = 14;

    private static readonly IconImage.Rgb White = new(0xFF, 0xFF, 0xFF);

    /// <summary>The bytes between the version and the block length, the same in every write read.</summary>
    internal static readonly byte[] Constant = Convert.FromHexString("000000020005000500000C00400001FFFFFFFF000000010001");

    /// <summary>The colours LabVIEW writes into the 8-bit cluster: the Mac OS table, index 0 white.</summary>
    internal static readonly IconImage.Rgb[] Palette = BuildPalette();

    private static IconImage.Rgb[] BuildPalette()
    {
        var p = (IconImage.Rgb[])ViIconFile.MacPalette256.Clone();
        p[0] = new IconImage.Rgb(0xFF, 0xFF, 0xFF);
        return p;
    }

    /// <summary>What the property carries.</summary>
    internal sealed record Icon(uint Version, byte[] Indices, byte[] Mask, byte[] Bits, IconImage.Rgb[] Colours);

    // ------------------------------------------------------------------ encode

    /// <summary>The icon as LabVIEW's 8-bit indices, mask and 1-bit image.</summary>
    internal static Icon FromImage(PngPixels.Image image, uint version)
    {
        if (image.Width != Size || image.Height != Size)
            throw new ArgumentException($"The image is {image.Width}x{image.Height}, not 32x32.");
        var indices = new byte[Size * Size];
        var mask = new byte[Size * Size / 8];
        var bits = new byte[Size * Size / 8];
        var cache = new Dictionary<IconImage.Rgb, byte>();
        for (var i = 0; i < Size * Size; i++)
        {
            var p = image.Pixels[i];
            var c = p.A >= MaskAlpha ? Blend(p) : White;
            if (!cache.TryGetValue(c, out var k)) cache[c] = k = Nearest(c);
            indices[i] = k;
            if (c != White) mask[i / 8] |= (byte)(0x80 >> (i % 8));
            var lv = Palette[k];
            if (0.299 * lv.R + 0.587 * lv.G + 0.114 * lv.B < 128) bits[i / 8] |= (byte)(0x80 >> (i % 8));
        }
        return new Icon(version, indices, mask, bits, Palette);
    }

    /// <summary>A pixel laid over white, as LabVIEW stores a partly transparent pixel.</summary>
    private static IconImage.Rgb Blend(PngPixels.Rgba p)
    {
        byte Over(byte v) => (byte)Math.Round((v * p.A + 255.0 * (255 - p.A)) / 255.0);
        return p.A == 255 ? new IconImage.Rgb(p.R, p.G, p.B) : new IconImage.Rgb(Over(p.R), Over(p.G), Over(p.B));
    }

    /// <summary>The nearest colour of the table, Euclidean, the lowest index on a tie.</summary>
    private static byte Nearest(IconImage.Rgb c)
    {
        var best = 0;
        var bestDistance = int.MaxValue;
        for (var k = 0; k < Palette.Length; k++)
        {
            int dr = c.R - Palette[k].R, dg = c.G - Palette[k].G, db = c.B - Palette[k].B;
            var d = dr * dr + dg * dg + db * db;
            if (d < bestDistance) { bestDistance = d; best = k; }
        }
        return (byte)best;
    }

    /// <summary>The property text (not XML-escaped) for <paramref name="icon"/>.</summary>
    internal static string Encode(Icon icon)
    {
        using var raw = new MemoryStream();
        WriteCluster(raw, 8, icon.Indices, icon.Mask, icon.Colours);
        WriteCluster(raw, 1, icon.Bits, icon.Mask, [new(0xFF, 0xFF, 0xFF), new(0, 0, 0)]);
        if (raw.Length != UncompressedSize) throw new InvalidOperationException($"The icon is {raw.Length} bytes, not {UncompressedSize}.");

        using var z = new MemoryStream();
        using (var zlib = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) raw.WriteTo(zlib);
        var stream = z.ToArray();

        var bytes = new byte[4 + Constant.Length + 8 + stream.Length + 4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, icon.Version);
        Constant.CopyTo(bytes, 4);
        var at = 4 + Constant.Length;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), (uint)(4 + stream.Length));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at + 4), UncompressedSize);
        stream.CopyTo(bytes, at + 8);
        return SixBit(bytes);
    }

    private static void WriteCluster(Stream s, int depth, byte[] image, byte[] mask, IconImage.Rgb[] colours)
    {
        void I32(int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); s.Write(b); }
        void I16(short v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(b, v); s.Write(b); }
        I32(0);
        I32(depth);
        I32(image.Length); s.Write(image);
        I32(mask.Length); s.Write(mask);
        I32(colours.Length);
        foreach (var c in colours) I32((c.R << 16) | (c.G << 8) | c.B);
        I16(0); I16(0); I16(Size); I16(Size);
    }

    /// <summary>LabVIEW's 6-bit text of <paramref name="bytes"/>.</summary>
    internal static string SixBit(byte[] bytes)
    {
        var sb = new StringBuilder((bytes.Length * 8 + 5) / 6);
        int bits = 0, n = 0;
        foreach (var b in bytes)
        {
            bits = ((bits << 8) | b) & 0xFFFF;
            n += 8;
            while (n >= 6)
            {
                n -= 6;
                sb.Append((char)(0x21 + ((bits >> n) & 63)));
            }
        }
        if (n > 0) sb.Append((char)(0x21 + ((bits << (6 - n)) & 63)));
        return sb.ToString();
    }

    // ------------------------------------------------------------------ decode

    /// <summary>The bytes of LabVIEW's 6-bit text.</summary>
    internal static byte[] FromSixBit(string text)
    {
        var bytes = new List<byte>(text.Length * 6 / 8);
        int bits = 0, n = 0;
        foreach (var ch in text)
        {
            var v = ch - 0x21;
            if (v is < 0 or > 63) throw new InvalidDataException($"'{ch}' is no character of LabVIEW's 6-bit text.");
            bits = ((bits << 6) | v) & 0xFFFF;
            n += 6;
            if (n >= 8)
            {
                n -= 8;
                bytes.Add((byte)(bits >> n));
            }
        }
        return [.. bytes];
    }

    /// <summary>The icon a property text (not XML-escaped) carries; throws InvalidDataException otherwise.</summary>
    internal static Icon Decode(string text)
    {
        var bytes = FromSixBit(text);
        var head = 4 + Constant.Length + 8;
        if (bytes.Length < head) throw new InvalidDataException("The icon property is too short.");
        var version = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        var block = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4 + Constant.Length));
        if (block < 4 || 4 + Constant.Length + 4 + block > bytes.Length)
            throw new InvalidDataException("The icon property's block length runs past its end.");
        byte[] raw;
        using (var zlib = new ZLibStream(new MemoryStream(bytes, head, block - 4), CompressionMode.Decompress))
        using (var o = new MemoryStream())
        {
            zlib.CopyTo(o);
            raw = o.ToArray();
        }

        var at = 0;
        int I32() { var v = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(at)); at += 4; return v; }
        byte[] Bytes() { var n = I32(); var b = raw.AsSpan(at, n).ToArray(); at += n; return b; }
        (int Depth, byte[] Image, byte[] Mask, IconImage.Rgb[] Colours) Cluster()
        {
            I32();
            var depth = I32();
            var image = Bytes();
            var mask = Bytes();
            var colours = new IconImage.Rgb[I32()];
            for (var k = 0; k < colours.Length; k++)
            {
                var c = I32();
                colours[k] = new IconImage.Rgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);
            }
            at += 8;
            return (depth, image, mask, colours);
        }
        try
        {
            var eight = Cluster();
            var one = Cluster();
            if (eight.Depth != 8 || eight.Image.Length != Size * Size || one.Depth != 1)
                throw new InvalidDataException($"The icon property holds depths {eight.Depth}/{one.Depth}, not 8/1.");
            return new Icon(version, eight.Image, eight.Mask, one.Image, eight.Colours);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new InvalidDataException("The icon property's image data is cut short.");
        }
    }

    /// <summary>The pixels LabVIEW's reader answers for <paramref name="icon"/> (Get Icon's table, a masked pixel white).</summary>
    internal static IconImage.Rgb[] Pixels(Icon icon) =>
        [.. icon.Indices.Select((k, i) => (icon.Mask[i / 8] & (0x80 >> (i % 8))) != 0 ? ViIconFile.Palette256[k] : new IconImage.Rgb(0xFF, 0xFF, 0xFF))];

    /// <summary>The u32 LabVIEW writes for an LVVersion attribute ("20008000" is 0x20008000).</summary>
    internal static uint Version(string? lvVersion) =>
        lvVersion is { Length: 8 } && uint.TryParse(lvVersion, System.Globalization.NumberStyles.HexNumber, null, out var v)
            ? v : throw new InvalidDataException($"LVVersion '{lvVersion}' is not 8 hex digits.");
}
