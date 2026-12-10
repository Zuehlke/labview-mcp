using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Primitives no NI example uses had no part and often no name until 2026-12-10, so the composer
/// refused 154 of the 507 primitives on LabVIEW's palettes (docs/unsupported-primitives.md).
/// learn_primitives.py takes the names from LabVIEW itself - resource\labview.rsc, block DNm#,
/// one section per primResID: the palette name, then one terminal name per parmIndex (1 507 of
/// 1 531 agreed with the names learned from NI's exports) - and the parts from LabVIEW's own
/// save, a donor Add turned into the primitive by {LV.Node} Replace. Measured: 134 of the new
/// primitives composed WIRED and loaded executable with no unexpected DWarn; suite t244 runs
/// seven of them with documented answers. These tests hold the tables to what the composer reads.
/// </summary>
public sealed class LearnedPrimitivesTests
{
    private static string Composer => RepoTree.Path("scripts", "aixml-pylabview");

    private static Dictionary<string, HashSet<string>>? Load()
    {
        var bundle = PyLabview.Locate();
        return bundle is null ? null : PrimitiveTerminalNames.Load(bundle.PrimitiveNamesTsv, bundle.TerminalNamesTsv, Composer);
    }

    [Fact]
    public void Learned_primitives_carry_labviews_terminal_names()
    {
        var names = Load();
        if (names is null) return;
        Assert.Equal(new HashSet<string> { "set in", "element", "set out", "not included?" }, names["Remove From Set"]);
        Assert.Contains("1/cos(x)", names["Secant"]);
        Assert.Contains("UTF-8 string", names["System String to UTF-8 String"]);
        Assert.Equal(new HashSet<string> { "TCP connection", "TLS?" }, names["TLS Connection?"]);
    }

    /// <summary>
    /// DNm# names NODE CLASSES too - Build Array, Bundle, Property Node, Format Into File. Read
    /// without the part condition, 57 names of NI's code turned from the composer's own node
    /// templates into "primitives" (measured 2026-12-10). A LabVIEW name counts only where a prim
    /// part of that primResID exists.
    /// </summary>
    [Fact]
    public void A_labview_name_without_a_prim_part_is_not_a_primitive()
    {
        var table = Path.Combine(Composer, "primitive-names-labview.tsv");
        var rows = File.ReadLines(table).Where(l => l.Length > 0 && char.IsDigit(l[0])).Select(l => l.Split('\t')).ToList();
        Assert.True(rows.Count > 800, $"{rows.Count} rows in {table}");
        Assert.Contains(rows, r => r[1] == "Build Array" && !File.Exists(Path.Combine(Composer, "parts", $"prim__{r[0]}.xml")));
        var names = Load();
        if (names is null) return;
        // Build Array is in the base tables with its own terminals, not DNm#'s growable node
        Assert.DoesNotContain("Format Into File", names.Keys);
    }

    /// <summary>Every prim part on disk has a name the composer can be asked for.</summary>
    [Fact]
    public void Every_prim_part_is_named()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in new[] { bundle.PrimitiveNamesTsv, Path.Combine(Composer, "primitive-names-extra.tsv"),
                                  Path.Combine(Composer, "primitive-names-labview.tsv") })
            foreach (var l in File.ReadLines(f!))
                if (l.Length > 0 && char.IsDigit(l[0])) named.Add(l.Split('\t')[0]);
        var unnamed = Directory.GetFiles(Path.Combine(Composer, "parts"), "prim__*.xml")
            .Select(p => Path.GetFileNameWithoutExtension(p)[6..])
            .Where(id => id.All(char.IsDigit) && !named.Contains(id)).ToList();
        Assert.True(unnamed.Count == 0, "prim parts with no name: " + string.Join(", ", unnamed));
    }
}
