using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A primitive's FIXED MODE ENUM keeps its own items (issue #223). The composer's plain() dropped
/// enum items from every donor type, so Open/Create/Replace File's `operation` (6 items) and
/// `access` (3 items) both became a U16 and shared one polymorphic group: unwired, both came out
/// U16 (Create Constant made a number); with only `operation` wired, `access` took its six items.
/// aixml2vi.py's FIXED_ENUM_INPUTS names these inputs by (primResID, parmIndex); each keeps its
/// part's enum, wired or not, and a wire of other items wears a coercion dot.
///
/// Read from the FILE: composed, extracted again with pylabview, each terminal's type resolved
/// through the heap's TypeID. Measured in LabVIEW 2026 on 2026-12-13: all probes below and
/// log-append.xml load executable. SKIPS where the bundled interpreter or the composer is missing.
/// </summary>
public sealed class ComposerFixedEnumTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fixenum-" + Guid.NewGuid().ToString("n")[..8]);

    public ComposerFixedEnumTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static readonly string ComposerDir = Path.Combine(RepoTree.Root, "scripts", "aixml-pylabview");

    private const string Operation =
        "uint16{open,replace,create,open or create,replace or create,replace or create with confirmation}";

    /// <summary>The table in aixml2vi.py, as (primResID, parmIndex) pairs.</summary>
    private static HashSet<(string, string)> Table()
    {
        var source = File.ReadAllText(Path.Combine(ComposerDir, "aixml2vi.py"));
        var block = Regex.Match(source, @"FIXED_ENUM_INPUTS = frozenset\(\{(.*?)\}\)", RegexOptions.Singleline);
        Assert.True(block.Success, "FIXED_ENUM_INPUTS not found in aixml2vi.py");
        return Regex.Matches(block.Groups[1].Value, @"\(""(\d+)"", ""(\w+)""\)")
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToHashSet();
    }

    /// <summary>
    /// The rule the table was cut by, re-applied to the shipped parts: every enum INPUT whose items
    /// occur once in its part. A re-harvest that adds or loses one fails here - decide by hand
    /// whether the new enum is a mode (add it) or the donor's data (leave it out and say why).
    /// </summary>
    [Fact]
    public void The_table_is_every_singular_enum_input_of_the_parts()
    {
        var parts = Path.Combine(ComposerDir, "parts");
        if (!Directory.Exists(parts)) return;
        var found = new HashSet<(string, string)>();
        foreach (var file in Directory.EnumerateFiles(parts, "prim__*.xml"))
        {
            var rid = Regex.Match(Path.GetFileName(file), @"prim__(\d+)").Groups[1].Value;
            var part = XDocument.Load(file).Root!;
            var types = part.Element("types")!.Elements("TypeDesc").ToList();
            var terms = part.Element("heap")!.Elements().First().Element("termList")!.Elements()
                .Where(t => (string?)t.Attribute("class") == "term").ToList();
            string Items(XElement t) => (string?)t.Attribute("Type") + ":" +
                string.Join("|", t.Elements("EnumLabel").Select(e => e.Value.Trim()));
            for (var i = 0; i < types.Count && i < terms.Count; i++)
            {
                if (!types[i].Elements("EnumLabel").Any()) continue;
                if (types.Count(t => Items(t) == Items(types[i])) != 1) continue;
                var dco = terms[i].Element("dco")!;
                if ((int?)dco.Element("objFlags") is { } f && (f & 1) != 0) continue;   // an output
                found.Add((rid, (string?)dco.Element("parmIndex") ?? "out"));
            }
        }
        Assert.Equal(found.OrderBy(x => x).ToList(), Table().OrderBy(x => x).ToList());
    }

    /// <summary>Compose, extract again, and answer per primitive terminal (primIndex, parmIndex)
    /// its enum items and whether it wears a coercion dot.</summary>
    private async Task<List<(string Prim, string Slot, List<string> Items, bool Coerced)>?> TerminalsAsync(string document, string name)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        var xml = Path.Combine(_dir, name + ".xml");
        var vi = Path.Combine(_dir, name + ".vi");
        await File.WriteAllTextAsync(xml, document);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            ["--parts", setup.PartsDirectory, "--lv-version", "26", xml, vi], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);

        var back = Path.Combine(_dir, "x-" + name, "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(back)!);
        var extract = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", back], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);

        var main = XDocument.Load(back).Root!;
        var vctp = main.Element("VCTP")!.Element("Section")!;
        var flat = vctp.Elements("TypeDesc").ToList();
        var top = vctp.Element("TopLevel")!.Elements()
            .ToDictionary(t => (int)t.Attribute("Index")!, t => (int)t.Attribute("FlatTypeID")!);
        var shift = (int?)main.Element("DTHP")?.Element("Section")?.Element("TypeDescSlice")?.Attribute("IndexShift") ?? 0;
        var heap = XDocument.Load(Path.Combine(_dir, "x-" + name, "a_BDHb.xml")).Root!;

        var answer = new List<(string, string, List<string>, bool)>();
        foreach (var term in heap.Descendants().Where(e => (string?)e.Attribute("class") == "term"))
        {
            var dco = term.Element("dco");
            if (dco?.Element("primIndex") is not { } prim || dco.Element("typeDesc") is not { } td) continue;
            var tid = int.Parse(Regex.Match(td.Value, @"TypeID\((\d+)\)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var type = flat[top[shift + tid - 1]];
            var flags = (long?)term.Element("objFlags") ?? 0;
            answer.Add((prim.Value.Trim(), dco.Element("parmIndex")?.Value.Trim() ?? "out",
                        type.Elements("EnumLabel").Select(e => e.Value.Trim()).ToList(), (flags & 0x40000) != 0));
        }
        return answer;
    }

    private static (List<string> Items, bool Coerced) Slot(List<(string Prim, string Slot, List<string> Items, bool Coerced)> terms, string slot)
    {
        var t = Assert.Single(terms, t => t.Prim == "385" && t.Slot == slot);   // Open/Create/Replace File
        return (t.Items, t.Coerced);
    }

    [Fact]
    public async Task Unwired_mode_inputs_keep_their_items()
    {
        if (await TerminalsAsync("""
                <VI _name="file-modes.vi" description="Inspect terminal types only.">
                  <Node _name="Open/Create/Replace File" uid="4200" uid_parent="root" inputs="" outputs=""/>
                </VI>
                """, "none") is not { } terms) return;
        Assert.Equal(["read/write", "read-only", "write-only"], Slot(terms, "9").Items);
        Assert.Equal(6, Slot(terms, "10").Items.Count);
        Assert.Equal("open", Slot(terms, "10").Items[0]);
    }

    [Fact]
    public async Task One_wired_mode_does_not_lend_its_items_to_the_other()
    {
        if (await TerminalsAsync($"""
                <VI _name="file-modes2.vi" description="Inspect terminal types only.">
                  <Constant _name="operation" type="{Operation}" value="3" outputs="value:4201.value" uid="4201" uid_parent="root"/>
                  <Node _name="Open/Create/Replace File" uid="4200" uid_parent="root" inputs="operation (0:open):4201.value" outputs=""/>
                </VI>
                """, "op") is not { } terms) return;
        Assert.Equal(3, Slot(terms, "9").Items.Count);
        Assert.Equal(6, Slot(terms, "10").Items.Count);
        Assert.False(Slot(terms, "10").Coerced);   // the same items: no coercion
    }

    [Fact]
    public async Task A_plain_integer_into_a_mode_keeps_the_enum_and_wears_a_dot()
    {
        if (await TerminalsAsync("""
                <VI _name="file-modes3.vi" description="Inspect terminal types only.">
                  <Constant _name="operation" type="uint16" value="3" outputs="value:4201.value" uid="4201" uid_parent="root"/>
                  <Constant _name="access" type="uint16" value="1" outputs="value:4202.value" uid="4202" uid_parent="root"/>
                  <Node _name="Open/Create/Replace File" uid="4200" uid_parent="root" inputs="operation (0:open):4201.value,access (0:read/write):4202.value" outputs=""/>
                </VI>
                """, "u16") is not { } terms) return;
        Assert.Equal((3, true), (Slot(terms, "9").Items.Count, Slot(terms, "9").Coerced));
        Assert.Equal((6, true), (Slot(terms, "10").Items.Count, Slot(terms, "10").Coerced));
    }

    /// <summary>The issue's second repro: the skeleton's unwired `access` took the six operations and
    /// Set File Position's `from` lost its three items.</summary>
    [Fact]
    public async Task The_log_append_skeleton_keeps_every_mode()
    {
        var skeleton = AixmlShorthand.Expand(await File.ReadAllTextAsync(Path.Combine(RepoTree.Root, "scripts", "aixml-skeletons", "log-append.xml"))).Xml;
        if (await TerminalsAsync(skeleton, "log") is not { } terms) return;
        Assert.Equal(3, Slot(terms, "9").Items.Count);
        Assert.Contains(terms, t => t.Slot == "5" && t.Items.SequenceEqual(["start", "end", "current"]));
    }
}
