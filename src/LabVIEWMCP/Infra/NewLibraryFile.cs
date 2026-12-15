// =============================================================================================
// NewLibraryFile.cs - a NEW, empty .lvlib as LabVIEW 2026's Library.Create and Save write it,
// composed with no LabVIEW (the file route of lvai_create_library, 2026-12-14).
// =============================================================================================
using System.Text;

namespace LabVIEWMcp.Infra;

/// <summary>
/// WHAT LabVIEW WRITES, measured 2026-12-14 on LabVIEW 2026 (docs/library-creation.md §10): five
/// libraries made by Library.Create and Save, one per project kind - unpinned (26.0), pinned to
/// 25.0 and 20.0, two with a description (Fixtures/new-library). UTF-8 with a BOM, CRLF, one tab
/// per level, root <c>&lt;Library LVVersion&gt;</c>, no item, and the properties in name order:
/// <list type="bullet">
/// <item><c>NI.Lib.Description</c> (Str) only when there is one;</item>
/// <item><c>NI.Lib.Icon</c> (Bin) - the default banner, <see cref="DefaultIcon"/>;</item>
/// <item><c>NI.Lib.SourceVersion</c> (Int, the LVVersion in decimal) ONLY in the running
/// version: LabVIEW 2026 left it out of every library it saved for 25.0 or 20.0. An outside
/// hand-over (LabVIEW 2025 saving 25.0, its own version) listed it as always there;</item>
/// <item><c>NI.Lib.Version</c> (Str) <c>1.0.0.0</c>;</item>
/// <item><c>NI.LV.All.SourceOnly</c> (Bool) <c>true</c>.</item>
/// </list>
/// Composed from the same values with LabVIEW's icon text, each of the five is LabVIEW's file
/// byte for byte, and so is the whole file with our icon for LabVIEW's fill (<see cref="IconText"/>,
/// NewLibraryFileTests).
/// </summary>
internal static class NewLibraryFile
{
    /// <summary>
    /// The banner fills LabVIEW chose: palette indices 5, 11, 61, 120 and 185 in our five libraries,
    /// and those plus 21 in 986 of 1 008 such banners an outside count read. Which one LabVIEW picks
    /// follows no rule read; ours is <see cref="FillFor"/>.
    /// </summary>
    internal static readonly byte[] BannerFills = [5, 11, 21, 61, 120, 185];

    /// <summary>The rows of the banner, 0 to 11; the frame is palette index 255.</summary>
    internal const int BannerRows = 12;

    private const byte Frame = 255;

    /// <summary>
    /// A fill for <paramref name="libraryFileName"/>, stable across calls (FNV-1a of the lower-cased
    /// name), so two new libraries usually differ as LabVIEW's do. OURS, not LabVIEW's rule.
    /// </summary>
    internal static byte FillFor(string libraryFileName)
    {
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(libraryFileName.ToLowerInvariant()))
            hash = (hash ^ b) * 16777619u;
        return BannerFills[hash % (uint)BannerFills.Length];
    }

    /// <summary>
    /// LabVIEW's default library icon: a 12-row banner - index 255 on rows 0 and 11 and on
    /// columns 0 and 31, <paramref name="fill"/> inside, index 0 below; the mask opaque on the 12
    /// rows; the 1-bit image the frame alone.
    /// </summary>
    internal static OwnerIconProperty.Icon DefaultIcon(uint version, byte fill)
    {
        const int size = OwnerIconProperty.Size;
        var indices = new byte[size * size];
        var mask = new byte[size * size / 8];
        var bits = new byte[size * size / 8];
        for (var row = 0; row < BannerRows; row++)
            for (var col = 0; col < size; col++)
            {
                var i = row * size + col;
                var edge = row is 0 or BannerRows - 1 || col is 0 or size - 1;
                indices[i] = edge ? Frame : fill;
                mask[i / 8] |= (byte)(0x80 >> (i % 8));
                if (edge) bits[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        return new OwnerIconProperty.Icon(version, indices, mask, bits, OwnerIconProperty.Palette);
    }

    /// <summary>
    /// THE ICON'S zlib STREAM per fill, as LabVIEW writes it: the banner's 2 496 inflated bytes
    /// depend on the fill alone (the version sits outside the stream), and LabVIEW compresses them
    /// as standard zlib at level 6 - `zlib.compress(data, 6)` gave LabVIEW's stream in every file
    /// tried. .NET's ZLibStream gives another valid stream, so these six are stored: with them a new
    /// library is LabVIEW's file byte for byte. NewLibraryFileTests inflates each to
    /// <see cref="DefaultIcon"/>.
    /// </summary>
    internal static readonly IReadOnlyDictionary<byte, string> BannerStreams = new Dictionary<byte, string>
    {
        [5] = "eJzt1cFtGzEQBdBJkAC5qoNALUwLakEtTAu6+qgWpgW1oBamBbWgFpynDWHkFOUQIzmY65FXf7nkM5dYR2ztW8SXeH3Wvv62fVx/dv1Ji4/20f5te3m6Sd99z36Kx4tIjWpVKuMx1evIRz7ykY985C1vectb3vKWl7zkJS95yUue8pSnPOUpT/l2yEMe8pAjjcnHRGPQMcDojBLjY3iGZ3iGx9cYnuEZnuEZHl1ieIZneIZneNwWwzM8wzM8w2OoTTLbIecZHsNH8zRP8zRP85gymqcB2mRt4DYIRrSL7aR5mqd5nEbzNE/zNE/zuBzN0zzN0zzN45ZtVXrTPA45j2GieIqneIqneAwdxVM8xVM8xWO6KJ7iKYgyYRkcIcpNpUP5UjzF41cUT/EUT/EUj0vbE6ptZR6axyHnSZ7kSZ7kSR5DRPIkT/IkT/IYNpIneZIneZLHVJE8yZM8CZImNX2kwdKNqVMKksfPtltye0q9SXI7ItbmjbUpY222WJso1uaI9dBjPcxYDynW4sda1FiLFWsRYv1xsdCxMLEmiXXzo2Pcfd7UVV3UWZ3UUR3UXu0et/7ljvf7PW63W1yv17hcLnE+n+N0OsXxeIzD4RD7/T52u93ba+C74+2F8PO99OL8T+qd/pf+B+/G+By/jmuNfgDr6yv0",
        [11] = "eJzt1cFtGzEQBdBJkEOAnNRBoBamBbWgFqYFXX1UC9OCWlAL04JaUAvO04YwcopyiJEczPXIq79c8plLrCO29jXiS7w+a99+2z6uP7v+pMVH+2j/tr083aTvvmc/xeNFpEa1KpXxmOp15CMf+chHPvKWt7zlLW95y0te8pKXvOQlT3nKU57ylKd8O+QhD3nIkcbkY6Ix6BhgdEaJ8TE8wzM8w+NrDM/wDM/wDI8uMTzDMzzDMzxui+EZnuEZnuEx1CaZ7ZDzDI/ho3map3map3lMGc3TAG2yNnAbBCPaxXbSPM3TPE6jeZqneZqneVyO5mme5mme5nHLtiq9aR6HnMcwUTzFUzzFUzyGjuIpnuIpnuIxXRRP8RREmbAMjhDlptKhfCme4vEriqd4iqd4isel7QnVtjIPzeOQ8yRP8iRP8iSPISJ5kid5kid5DBvJkzzJkzzJY6pInuRJngRJk5o+0mDpxtQpBcnjZ9stuT2l3iS5HRFr88balLE2W6xNFGtzxHrosR5mrIcUa/FjLWqsxYq1CLH+uFjoWJhYk8S6+dEx7j5v6qou6qxO6qgOaq92j1v/csf7/R632y2u12tcLpc4n89xOp3ieDzG4XCI/X4fu93u7TXw3fH2Qvj5Xnpx/if1Tv9L/4N3Y3yOX8e1Rj8A5sAy/A==",
        [21] = "eJzt1bFxGzEQBdC1x4FTBs49bGFbYAtsYVtgqpAtbAtsgS1sC2yBLciPZ4zGkenAGjsQTksd/+GAJxzmFLG1rxFf4vVZ+/bb9nH92fUnLT7aR/u37eXpJn33PfspHi8iNapVqYzHVK8jH/nIRz7ykbe85S1vectbXvKSl7zkJS95ylOe8pSnPOXbIQ95yEOONCYfE41BxwCjM0qMj+EZnuEZHl9jeIZneIZneHSJ4Rme4Rme4XFbDM/wDM/wDI+hNslsh5xneAwfzdM8zdM8zWPKaJ4GaJO1gdsgGNEutpPmaZ7mcRrN0zzN0zzN43I0T/M0T/M0j1u2VelN8zjkPIaJ4ime4ime4jF0FE/xFE/xFI/poniKpyDKhGVwhCg3lQ7lS/EUj19RPMVTPMVTPC5tT6i2lXloHoecJ3mSJ3mSJ3kMEcmTPMmTPMlj2Eie5Eme5EkeU0XyJE/yJEia1PSRBks3pk4pSB4/227J7Sn1JsntiFibN9amjLXZYm2iWJsj1kOP9TBjPaRYix9rUWMtVqxFiPXHxULHwsSaJNbNj45x93lTV3VRZ3VSR3VQe7V73PqXO97v97jdbnG9XuNyucT5fI7T6RTH4zEOh0Ps9/vY7XZvr4HvjrcXws/30ovzP6l3+l/6H7wb43P8Oq41+gHeIz60",
        [61] = "eJzt1bFxGzEQBdC1x4FTduBhCxs7YwtsYVtgqpAtbAtsgS1sC2yBLciPZ4zGkenAGjsQTksd/+GAJxzmFLG1rxFf4vVZ+/7b9nH92fUnLT7aR/u37eXpJn33PfspHi8iNapVqYzHVK8jH/nIRz7ykbe85S1vectbXvKSl7zkJS95ylOe8pSnPOXbIQ95yEOONCYfE41BxwCjM0qMj+EZnuEZHl9jeIZneIZneHSJ4Rme4Rme4XFbDM/wDM/wDI+hNslsh5xneAwfzdM8zdM8zWPKaJ4GaJO1gdsgGNEutpPmaZ7mcRrN0zzN0zzN43I0T/M0T/M0j1u2VelN8zjkPIaJ4ime4ime4jF0FE/xFE/xFI/poniKpyDKhGVwhCg3lQ7lS/EUj19RPMVTPMVTPC5tT6i2lXloHoecJ3mSJ3mSJ3kMEcmTPMmTPMlj2Eie5Eme5EkeU0XyJE/yJEia1PSRBks3pk4pSB4/227J7Sn1JsntiFibN9amjLXZYm2iWJsj1kOP9TBjPaRYix9rUWMtVqxFiPXHxULHwsSaJNbNj45x93lTV3VRZ3VSR3VQe7V73PqXO97v97jdbnG9XuNyucT5fI7T6RTH4zEOh0Ps9/vY7XZvr4FvjrcXws/30ovzP6l3+l/6H7wb43P8Oq41+gG7r22U",
        [120] = "eJzt1cFx2zAQBdBNJodc1UFGLWwLakEtbAvK0Ue1sC2oBbWwLagFteA8MRhPTlEO8SQHg16Z+gSBZxBDR2zta8SXeH3Wvv+2fVx/dv1Ji4/20f5te3m6Sd99z36Kx4tIjWpVKuMx1evIRz7ykY985C1vectb3vKWl7zkJS95yUue8pSnPOUpT/l2yEMe8pAjjcnHRGPQMcDojBLjY3iGZ3iGx9cYnuEZnuEZHl1ieIZneIZneNwWwzM8wzM8w2OoTTLbIecZHsNH8zRP8zRP85gymqcB2mRt4DYIRrSL7aR5mqd5nEbzNE/zNE/zuBzN0zzN0zzN45ZtVXrTPA45j2GieIqneIqneAwdxVM8xVM8xWO6KJ7iKYgyYRkcIcpNpUP5UjzF41cUT/EUT/EUj0vbE6ptZR6axyHnSZ7kSZ7kSR5DRPIkT/IkT/IYNpIneZIneZLHVJE8yZM8CZImNX2kwdKNqVMKksfPtltye0q9SXI7ItbmjbUpY222WJso1uaI9dBjPcxYDynW4sda1FiLFWsRYv1xsdCxMLEmiXXzo2Pcfd7UVV3UWZ3UUR3UXu0et/7ljvf7PW63W1yv17hcLnE+n+N0OsXxeIzD4RD7/T52u93ba+Cb4+2F8PO99OL8T+qd/pf+B+/G+By/jmuNfgAI5bK4",
        [185] = "eJzt1bFxGzEQBdC1x4FTduBhC9sCW2AL2wJThWxhW2AHHrawLbAFtiA/njEaR6YDa+xAOC11/IcDnnCYU8TWvkZ8iddn7ftv28f1Z9eftPhoH+3ftpenm/Td9+yneLyI1KhWpTIeU72OfOQjH/nIR97ylre85S1veclLXvKSl7zkKU95ylOe8pRvhzzkIQ850ph8TDQGHQOMzigxPoZneIZneHyN4Rme4Rme4dElhmd4hmd4hsdtMTzDMzzDMzyG2iSzHXKe4TF8NE/zNE/zNI8po3kaoE3WBm6DYES72E6ap3max2k0T/M0T/M0j8vRPM3TPM3TPG7ZVqU3zeOQ8xgmiqd4iqd4isfQUTzFUzzFUzymi+IpnoIoE5bBEaLcVDqUL8VTPH5F8RRP8RRP8bi0PaHaVuaheRxynuRJnuRJnuQxRCRP8iRP8iSPYSN5kid5kid5TBXJkzzJkyBpUtNHGizdmDqlIHn8bLslt6fUmyS3I2Jt3libMtZmi7WJYm2OWA891sOM9ZBiLX6sRY21WLEWIdYfFwsdCxNrklg3PzrG3edNXdVFndVJHdVB7dXucetf7ni/3+N2u8X1eo3L5RLn8zlOp1Mcj8c4HA6x3+9jt9u9vQa+Od5eCD/fSy/O/6Te6X/pf/BujM/x67jW6AdQ4f7k",
    };

    /// <summary>
    /// LabVIEW's 6-bit text (not escaped) of the default icon: the version, the constant bytes, the
    /// block length, 2 496, LabVIEW's stream for <paramref name="fill"/>, four zero bytes
    /// (<see cref="OwnerIconProperty"/>).
    /// </summary>
    internal static string IconText(uint version, byte fill)
    {
        var stream = Convert.FromBase64String(BannerStreams[fill]);
        var constant = OwnerIconProperty.Constant;
        var bytes = new byte[4 + constant.Length + 8 + stream.Length + 4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, version);
        constant.CopyTo(bytes, 4);
        var at = 4 + constant.Length;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), (uint)(4 + stream.Length));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at + 4), (uint)OwnerIconProperty.UncompressedSize);
        stream.CopyTo(bytes, at + 8);
        return OwnerIconProperty.SixBit(bytes);
    }

    /// <summary>
    /// The LVVersion of a pinned save version: "20.0" is <c>20008000</c>, "25.3" <c>25308000</c>
    /// (<see cref="SaveVersions.FromWord"/> read the other way); null for anything else.
    /// </summary>
    internal static string? StampFor(string saveVersion)
    {
        var parts = saveVersion.Trim().Split('.');
        if (parts.Length is < 1 or > 2
            || !int.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var major)
            || major is < 1 or > 99) return null;
        var minor = 0;
        if (parts.Length == 2 && (!int.TryParse(parts[1], System.Globalization.NumberStyles.None,
                                                System.Globalization.CultureInfo.InvariantCulture, out minor) || minor > 9))
            return null;
        return $"{major:00}{minor}08000";
    }

    /// <summary>
    /// The library's text (no BOM; <see cref="OwnerXmlEdit.Bytes"/> adds it) with
    /// <paramref name="iconText"/> - LabVIEW's 6-bit text, not escaped - and
    /// <c>NI.Lib.SourceVersion</c> when <paramref name="sourceVersion"/>; a description is set
    /// afterwards with <see cref="OwnerXmlEdit.SetDescription"/>.
    /// </summary>
    internal static string Compose(string lvVersion, string iconText, bool sourceVersion)
    {
        var word = OwnerIconProperty.Version(lvVersion);
        var text = new StringBuilder();
        text.Append("<?xml version='1.0' encoding='UTF-8'?>\r\n");
        text.Append($"<Library LVVersion=\"{lvVersion}\">\r\n");
        text.Append($"\t<Property Name=\"NI.Lib.Icon\" Type=\"Bin\">{Escape(iconText)}</Property>\r\n");
        if (sourceVersion)
            text.Append($"\t<Property Name=\"NI.Lib.SourceVersion\" Type=\"Int\">{(int)word}</Property>\r\n");
        text.Append("\t<Property Name=\"NI.Lib.Version\" Type=\"Str\">1.0.0.0</Property>\r\n");
        text.Append("\t<Property Name=\"NI.LV.All.SourceOnly\" Type=\"Bool\">true</Property>\r\n");
        text.Append("</Library>\r\n");
        return text.ToString();
    }

    /// <summary>The whole new library, BOM included: default icon, optional description.</summary>
    internal static byte[] Bytes(string libraryFileName, string lvVersion, bool sourceVersion, string? description)
    {
        var icon = IconText(OwnerIconProperty.Version(lvVersion), FillFor(libraryFileName));
        var content = Compose(lvVersion, icon, sourceVersion);
        if (description is { Length: > 0 }) content = OwnerXmlEdit.SetDescription(content, description);
        return OwnerXmlEdit.Bytes(new OwnerXmlEdit.Text(content, Bom: true));
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}
