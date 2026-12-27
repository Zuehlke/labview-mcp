using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The file-side fixes of issues #287, #288, #289, #293 and #295 (2026-12-24), each on the shape
/// that failed. The .ctl files in Fixtures\collection-typedef were written by
/// lvai_create_typedef's file route and loaded and run in LabVIEW 2026 through a VI that uses
/// them. SKIPS where the composer, the bundled interpreter or the Fuse palette is missing.
/// </summary>
public sealed class ComposerIssues287To295Tests : IDisposable
{
    private static readonly string Typedefs =
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "collection-typedef");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "issues287-" + Guid.NewGuid().ToString("n")[..8]);

    public ComposerIssues287To295Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task<(AixmlComposer.Result Result, string Vi)?> ComposeAsync(string document)
    {
        if (AixmlComposer.Locate(out _) is not { } setup || PyLabview.Locate() is null) return null;
        var xml = Path.Combine(_dir, "probe.xml");
        var vi = Path.Combine(_dir, "Probe.vi");
        await File.WriteAllTextAsync(xml, document);
        return (await AixmlComposer.ComposeAsync(setup, xml, vi, [], 300, default), vi);
    }

    private async Task<string> RunAsync(string verb, string rsrc, string folder)
    {
        var bundle = PyLabview.Locate()!;
        var xml = Path.Combine(_dir, folder, "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(xml)!);
        var run = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            verb == "-d" ? ["-d", "-i", rsrc, "-m", xml] : [verb, "-m", xml, "-i", rsrc], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return xml;
    }

    private async Task<byte[]> VctpAsync(string rsrc, string folder) =>
        await File.ReadAllBytesAsync(Path.Combine(Path.GetDirectoryName(await RunAsync("-d", rsrc, folder))!, "a_VCTP.bin"));

    private static void Same(byte[] expected, byte[] actual, string what = "the rebuilt type table differs") =>
        Assert.True(expected.SequenceEqual(actual), $"{what}: {expected.Length} against {actual.Length} bytes");

    /// <summary>
    /// #287: a refnum type descriptor holding bytes pylabview does not read (NI's FPGA `Close
    /// Session.vi`) came back shorter, and LabVIEW refused the file as damaged. The FPGA files are
    /// NI's, so the tail is put into a composed VI's own refnum here.
    /// </summary>
    [Fact]
    public async Task A_refnum_types_unread_bytes_survive_the_rebuild()
    {
        if (await ComposeAsync("""
            <VI _name="Probe.vi" description="x">
              <Control _name="queue" type="ref{Queue}{int32}" uid="4200" uid_parent="root" value="" outputs="value:4200.value"/>
              <Indicator _name="queue out" type="ref{Queue}{int32}" uid="4201" uid_parent="root" value="" inputs="value:4200.value"/>
            </VI>
            """) is not var (result, vi)) return;
        Assert.True(result.Written, result.Message);

        var xml = await RunAsync("-x", vi, "x0");
        var text = await File.ReadAllTextAsync(xml);
        var refnums = Regex.Matches(text, "<TypeDesc [^>]*RefType=\"Queue\"[^>]* Label=\"queue\">");
        Assert.Single(refnums);   // the labelled one: its label stands BEHIND the unread bytes
        Assert.DoesNotContain("Unread=", text, StringComparison.Ordinal);   // nothing is invented
        text = text.Replace(refnums[0].Value, refnums[0].Value.Replace(" RefType=", " Unread=\"00070001\" RefType="));
        await File.WriteAllTextAsync(xml, text);
        var grown = Path.Combine(_dir, "grown.vi");
        await RunAsync("-c", grown, "x0");

        Assert.Equal((await VctpAsync(vi, "d0")).Length + 4, (await VctpAsync(grown, "d1")).Length);
        var again = await RunAsync("-x", grown, "x1");
        Assert.Matches("<TypeDesc [^>]*(Unread=\"00070001\"[^>]* Label=\"queue\"|Label=\"queue\"[^>]* Unread=\"00070001\")",
                       await File.ReadAllTextAsync(again));
        var rebuilt = Path.Combine(_dir, "rebuilt.vi");
        await RunAsync("-c", rebuilt, "x1");
        Same(await VctpAsync(grown, "d2"), await VctpAsync(rebuilt, "d3"));
    }

    /// <summary>
    /// #293: a typedef that IS a map or set holds its type inline, and every rebuild added two
    /// bytes or lost the label - the VI using it then failed to load with error 1.
    /// </summary>
    [Theory]
    [InlineData("Map.ctl")]
    [InlineData("MapC.ctl")]
    [InlineData("Set.ctl")]
    public async Task A_map_or_set_typedef_is_rebuilt_byte_for_byte(string name)
    {
        if (PyLabview.Locate() is null) return;
        var ctl = Path.Combine(_dir, "a.ctl");
        File.Copy(Path.Combine(Typedefs, name), ctl);
        await RunAsync("-x", ctl, "x0");
        var once = Path.Combine(_dir, "once.ctl");
        await RunAsync("-c", once, "x0");
        await RunAsync("-x", once, "x1");
        var twice = Path.Combine(_dir, "twice.ctl");
        await RunAsync("-c", twice, "x1");

        var original = await VctpAsync(ctl, "d0");
        Same(original, await VctpAsync(once, "d1"), "first rebuild differs");
        Same(original, await VctpAsync(twice, "d2"), "second rebuild differs");
    }

    /// <summary>#293: the composer died on `ctl=` naming such a typedef.</summary>
    [Theory]
    [InlineData("Map.ctl", "map{string,double}")]
    [InlineData("MapC.ctl", "map{string,cluster{double.A,string.B}}")]
    [InlineData("Set.ctl", "set{string}")]
    [InlineData("Clu.ctl", "cluster{map{string,double}.M,int32.N}")]
    public async Task A_VI_naming_a_map_or_set_typedef_is_composed_bound_and_reads_back(string name, string type)
    {
        var ctl = Path.Combine(Typedefs, name).Replace("\\", "\\5C", StringComparison.Ordinal);
        if (await ComposeAsync($"""
            <VI _name="Probe.vi" description="x">
              <Control _name="In" type="{type}" ctl="{ctl}" uid="4200" uid_parent="root" value="" outputs="value:4200.value"/>
              <Indicator _name="Out" type="{type}" ctl="{ctl}" uid="4201" uid_parent="root" value="" inputs="value:4200.value"/>
            </VI>
            """) is not var (result, vi)) return;
        Assert.True(result.Written, result.Message);

        Assert.DoesNotContain(result.Report, r => r.StartsWith("typedefNotBound", StringComparison.Ordinal));   // no LabVIEW needed

        var back = Path.Combine(_dir, "back.xml");
        Assert.True((await AixmlComposer.ReadAsync(AixmlComposer.Locate(out _)!, vi, back, 120, default)).Written);
        var read = XElement.Load(back).Elements().First(e => (string?)e.Attribute("_name") == "In");
        Assert.Equal(type, ((string)read.Attribute("type")!).Replace(" ", "", StringComparison.Ordinal));
        Assert.EndsWith(name, (string?)read.Attribute("ctl"), StringComparison.Ordinal);

        // the type table a rebuild must leave alone: what made the first fix pass and the VI not load
        await RunAsync("-x", vi, "x0");
        var again = Path.Combine(_dir, "again.vi");
        await RunAsync("-c", again, "x0");
        Same(await VctpAsync(vi, "d0"), await VctpAsync(again, "d1"));
    }

    /// <summary>
    /// #288: without the symbol's two link records LabVIEW never evaluates the conditions again on
    /// another target. One pair per symbol, whatever the number of structures; a structure on no
    /// symbol of its own writes none.
    /// </summary>
    [Fact]
    public async Task A_conditional_disable_structure_writes_its_symbols_link_records()
    {
        static string Structure(int uid, string net) => $"""
              <Node _name="Conditional Disable Structure" uid="{uid}" uid_parent="root">
                <Diagram selector=" TARGET_TYPE==RT " uid="{uid + 1}" uid_parent="{uid}">
                  <Tunnel _id="Out1" uid="{uid + 2}" uid_parent="{uid + 1}" inputs="value:{uid + 3}.value"/>
                  <Constant _name="A{uid}" type="string" uid="{uid + 3}" uid_parent="{uid + 1}" value="RT" outputs="value:{uid + 3}.value"/>
                </Diagram>
                <Diagram selector=" TARGET_TYPE==Windows " uid="{uid + 4}" uid_parent="{uid}">
                  <Tunnel _id="Out1" uid="{uid + 5}" uid_parent="{uid + 4}" inputs="value:{uid + 6}.value"/>
                  <Constant _name="B{uid}" type="string" uid="{uid + 6}" uid_parent="{uid + 4}" value="Windows" outputs="value:{uid + 6}.value"/>
                </Diagram>
                <Tunnel _id="Out1" uid="{uid + 7}" uid_parent="{uid}" cond="true" outputs="value:{net}"/>
              </Node>
            """;
        if (await ComposeAsync($"""
            <VI _name="Probe.vi" description="x">
              <Indicator _name="Frame" type="string" uid="5000" uid_parent="root" value="" inputs="value:5107.value"/>
              <Indicator _name="Frame 2" type="string" uid="5001" uid_parent="root" value="" inputs="value:5207.value"/>
              {Structure(5100, "5107.value")}
              {Structure(5200, "5207.value")}
            </VI>
            """) is not var (result, vi)) return;
        Assert.True(result.Written, result.Message);

        await RunAsync("-x", vi, "x");
        var records = Directory.GetFiles(Path.Combine(_dir, "x"), "*.xml").Select(f => XElement.Load(f))
            .SelectMany(x => x.Descendants()).Where(e => e.Name.LocalName is "V2CC" or "H2CC").ToList();
        Assert.Equal(["H2CC", "V2CC"], records.Select(r => r.Name.LocalName).Order(StringComparer.Ordinal));
        Assert.All(records, r => Assert.Equal("TARGET_TYPE", r.Element("CCSymbolStr")!.Value));
        Assert.All(records, r => Assert.Equal("Windows", r.Element("String")!.Value));
        Assert.Equal(2, records.Single(r => r.Name.LocalName == "H2CC").Descendants("Offset").Count());
    }

    /// <summary>#289: LabVIEW 2020 crashed opening the VI, which was written without a word.</summary>
    [Theory]
    [InlineData("""<Node _name="Insert Into Map" uid="5100" uid_parent="root" inputs="map in:,key:5000.value,value:5010.value" outputs="map out:,key already included?:,value unchanged?:"/>""", "map in")]
    [InlineData("""<Node _name="Look In Map" uid="5100" uid_parent="root" inputs="key:5000.value" outputs="value:,found?:"/>""", "map")]
    [InlineData("""<Node _name="Insert Into Set" uid="5100" uid_parent="root" inputs="element:5000.value" outputs="set out:,already included?:"/>""", "set in")]
    public async Task A_map_or_set_node_without_its_collection_is_refused_by_name(string node, string input)
    {
        if (await ComposeAsync($"""
            <VI _name="Probe.vi" description="x">
              <Control _name="key" type="string" uid="5000" uid_parent="root" value="" outputs="value:5000.value"/>
              <Control _name="value" type="double" uid="5010" uid_parent="root" value="0" outputs="value:5010.value"/>
              {node}
            </VI>
            """) is not var (result, vi)) return;
        Assert.True(result.Refused, result.Message);
        Assert.Contains($"'{input}' is not wired", result.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(vi));
    }

    [Fact]
    public async Task The_same_node_with_its_map_wired_is_composed()
    {
        if (await ComposeAsync("""
            <VI _name="Probe.vi" description="x">
              <Control _name="key" type="string" uid="5000" uid_parent="root" value="" outputs="value:5000.value"/>
              <Control _name="value" type="double" uid="5010" uid_parent="root" value="0" outputs="value:5010.value"/>
              <Constant _name="empty" type="map{string,double}" uid="5030" uid_parent="root" value="" outputs="value:5030.value"/>
              <Indicator _name="unchanged" type="bool" uid="5020" uid_parent="root" value="false" inputs="value:5100.u"/>
              <Node _name="Insert Into Map" uid="5100" uid_parent="root" inputs="map in:5030.value,key:5000.value,value:5010.value" outputs="map out:,key already included?:,value unchanged?:5100.u"/>
            </VI>
            """) is not var (result, _)) return;
        Assert.True(result.Written, result.Message);
    }

    /// <summary>
    /// #295: 1D arrays and clusters, nested too, built from the palette's shells with their types
    /// kept. What the palette has no control for stays LabVIEW's own and is NAMED.
    /// </summary>
    [Theory]
    [InlineData("fuse", "NXG_controls")]
    [InlineData("silver", "silver_ctls")]
    public async Task Arrays_and_clusters_are_built_from_the_palettes_shells(string style, string folder)
    {
        var lv = Path.Combine(InstalledLabView.Ni, "LabVIEW 2026");
        if (!Directory.Exists(Path.Combine(lv, "vi.lib", folder))) return;
        const string Inner = "cluster{string.Title,array{double}.Values,cluster{bool.Active,path.File}.Inner,cluster{bool.status,int32.code,string.source}.Last Error,timestamp.When}";
        var types = new Dictionary<string, string>
        {
            ["Counts"] = "array{int32}", ["Flags"] = "array{bool}", ["Names"] = "array{string}",
            ["Points"] = "array{cluster{double.X,string.Name}}", ["Job"] = Inner,
        };
        var uid = 4200;
        var plan = ControlLook.Rewrite("<VI _name=\"Probe.vi\" description=\"x\">" + string.Concat(types.Select(t =>
            $"<Control _name=\"{t.Key}\" type=\"{t.Value}\" uid=\"{++uid}\" uid_parent=\"root\" value=\"\" outputs=\"value:\"/>"))
            + $"<Control _name=\"Odd\" type=\"cluster{{double.A,variant.Extra}}\" uid=\"{++uid}\" uid_parent=\"root\" value=\"\" outputs=\"value:\"/></VI>",
            style, lv, keepTypedefCtl: true);
        Assert.Null(plan.Refusal);
        if (await ComposeAsync(plan.Aixml) is not var (result, vi)) return;
        Assert.True(result.Written, result.Message);

        var report = new JsonArray([.. result.Report.Select(r => (JsonNode)r)]);
        var built = ControlLook.CustomByComposer(report).Select(b => b.Label).ToHashSet();
        Assert.All(types.Keys, k => Assert.Contains(k, built));
        Assert.Contains(ControlLook.CustomByComposer(report, ControlLook.CustomClassicPartPrefix),
                        p => (p.Label + p.Detail).Contains("Extra", StringComparison.Ordinal));

        var back = Path.Combine(_dir, "back.xml");
        Assert.True((await AixmlComposer.ReadAsync(AixmlComposer.Locate(out _)!, vi, back, 120, default)).Written);
        var read = ControlLook.TypesOf(XElement.Load(back));
        foreach (var (label, type) in types) Assert.Equal(type, read[label]);
    }
}
