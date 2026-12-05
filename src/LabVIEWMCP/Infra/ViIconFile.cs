namespace LabVIEWMcp.Infra;

/// <summary>
/// A VI's icon read straight out of the FILE, with no LabVIEW: the icon is three resources of the
/// VI - icl8 (one palette index per pixel, 32x32 = 1024 bytes), icl4 (two pixels per byte) and
/// ICON (one bit per pixel, 1 = black). Index 0-214 is the 6x6x6 cube of FF/CC/99/66/33/00 and
/// 255 black, in LabVIEW and in pylabview alike (pylabview paints index 0 F1F1F1; LabVIEW means
/// white). The 40 entries between are the Mac OS ramps EE, DD, BB, ... 11 of red, green, blue and
/// grey in pylabview and in LabVIEW's WRITER (the composer's write_icon matched Set VI Icon byte for
/// byte, 2026-12-04) - but LabVIEW's READER (Get VI Icon, the "labview" route of lvai_read_icons)
/// answers them as web-safe pairs: FF CC CC 99 99 66 66 33 33 00 per primary and DD DD AA AA 77 77
/// 44 44 11 11 for grey. Measured 2026-12-05 with a VI whose icl8 held every index four times; 140
/// of 1024 pixels differed from the Mac table, all in those 40 entries. So this reader uses
/// LabVIEW's reading table, and a write is checked by its INDICES (<see cref="MacPalette256"/>).
/// The most detailed resource a file carries wins; icl4 and ICON are read with pylabview's tables,
/// not measured against LabVIEW (every VI read on 2026-12-05 carried an icl8). docs/class-icons.md §9b.
/// </summary>
internal static class ViIconFile
{
    internal const int Size = 32;
    internal const string Icl8 = "icl8";
    internal const string Icl4 = "icl4";
    internal const string Icon1 = "ICON";

    /// <summary>The 256 colours LabVIEW's Get VI Icon answers for the icl8 indices.</summary>
    internal static readonly IconImage.Rgb[] Palette256 = BuildPalette256(reading: true);

    /// <summary>The Mac OS table pylabview writes PNGs with (index 0 as F1F1F1, as pylabview has it).</summary>
    internal static readonly IconImage.Rgb[] MacPalette256 = BuildPalette256(reading: false);

    /// <summary>The 16-colour palette of icl4, as pylabview's LABVIEW_COLOR_PALETTE_16.</summary>
    internal static readonly IconImage.Rgb[] Palette16 =
    [
        .. new uint[]
        {
            0xFFFFFF, 0xFFFF00, 0x000080, 0xFF0000, 0xFF00FF, 0x800080, 0x0000FF, 0x00FFFF,
            0x00FF00, 0x008000, 0x800000, 0x808000, 0xC0C0C0, 0x808080, 0x008080, 0x000000,
        }.Select(Rgb),
    ];

    private static IconImage.Rgb Rgb(uint c) => new((byte)(c >> 16), (byte)(c >> 8), (byte)c);

    private static IconImage.Rgb[] BuildPalette256(bool reading)
    {
        var colours = new List<IconImage.Rgb>(256);
        byte[] cube = [0xFF, 0xCC, 0x99, 0x66, 0x33, 0x00];
        foreach (var r in cube)
            foreach (var g in cube)
                foreach (var b in cube)
                    colours.Add(new IconImage.Rgb(r, g, b));
        colours.RemoveAt(colours.Count - 1);              // black comes last, after the ramps
        if (!reading) colours[0] = new IconImage.Rgb(0xF1, 0xF1, 0xF1);
        IReadOnlyList<byte> primary = reading
            ? [0xFF, 0xCC, 0xCC, 0x99, 0x99, 0x66, 0x66, 0x33, 0x33, 0x00]
            : [0xEE, 0xDD, 0xBB, 0xAA, 0x88, 0x77, 0x55, 0x44, 0x22, 0x11];
        IReadOnlyList<byte> grey = reading
            ? [0xDD, 0xDD, 0xAA, 0xAA, 0x77, 0x77, 0x44, 0x44, 0x11, 0x11]
            : primary;
        foreach (var (r, g, b) in new[] { (1, 0, 0), (0, 1, 0), (0, 0, 1) })
            foreach (var s in primary)
                colours.Add(new IconImage.Rgb((byte)(r * s), (byte)(g * s), (byte)(b * s)));
        foreach (var s in grey)
            colours.Add(new IconImage.Rgb(s, s, s));
        colours.Add(new IconImage.Rgb(0, 0, 0));
        return [.. colours];
    }

    /// <summary>
    /// The icon's 1024 pixels, row-major, and the resource they came from - null when the file
    /// carries no icon resource of the right size. Throws InvalidDataException for a file that is
    /// no resource file.
    /// </summary>
    internal static (IconImage.Rgb[] Pixels, string Source)? Read(byte[] file)
    {
        if (RsrcMap.Blocks(file, Icl8) is [{ Length: Size * Size } icl8, ..])
            return ([.. icl8.Select(i => Palette256[i])], Icl8);
        if (RsrcMap.Blocks(file, Icl4) is [{ Length: Size * Size / 2 } icl4, ..])
            return ([.. Enumerable.Range(0, Size * Size)
                        .Select(i => Palette16[(icl4[i / 2] >> (i % 2 == 0 ? 4 : 0)) & 0xF])], Icl4);
        if (RsrcMap.Blocks(file, Icon1) is [{ Length: Size * Size / 8 } icon, ..])
            return ([.. Enumerable.Range(0, Size * Size)
                        .Select(i => (icon[i / 8] >> (7 - i % 8) & 1) == 1
                            ? new IconImage.Rgb(0, 0, 0) : new IconImage.Rgb(0xFF, 0xFF, 0xFF))], Icon1);
        return null;
    }

    /// <summary>The icl8 indices of a pylabview icl8 PNG (Mac table), or null for a colour off it.</summary>
    internal static byte[]? IndicesOfPylabviewIcl8(string png)
    {
        var image = PngPixels.Decode(png);
        if (image.Width != Size || image.Height != Size) return null;
        var lookup = new Dictionary<IconImage.Rgb, byte>();
        for (var i = MacPalette256.Length - 1; i >= 0; i--) lookup[MacPalette256[i]] = (byte)i;
        var indices = new byte[Size * Size];
        for (var i = 0; i < indices.Length; i++)
        {
            var p = image.Pixels[i];
            if (!lookup.TryGetValue(new IconImage.Rgb(p.R, p.G, p.B), out indices[i])) return null;
        }
        return indices;
    }

    /// <summary>The file's icl8 indices, or null when it has none.</summary>
    internal static byte[]? Icl8Indices(byte[] file) =>
        RsrcMap.Blocks(file, Icl8) is [{ Length: Size * Size } icl8, ..] ? icl8 : null;

    /// <summary>
    /// Writes the VI's icon as a 32x32 PNG; the resource it came from, or null when the VI has
    /// none (nothing written).
    /// </summary>
    internal static string? WritePng(string viPath, string pngPath)
    {
        if (Read(File.ReadAllBytes(viPath)) is not { } icon) return null;
        File.WriteAllBytes(pngPath, IconImage.Encode(icon.Pixels));
        return icon.Source;
    }
}
