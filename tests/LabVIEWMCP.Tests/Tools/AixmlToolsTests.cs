using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

public class AixmlConvertViToAixmlTests : IDisposable
{
    private const string Xml =
        """<VI _name="My.vi"><Node _name="Add" uid="143"/></VI>""";

    private readonly TempTree _dir = new("lvai-export-tests");
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    public void Dispose() => _dir.Dispose();

    private Task<string> ExportAsync(string xmlPath, bool returnContent = true, int maxContentChars = 60000) =>
        new AixmlTools(PyLabviewStandIn.NoService())
            .ConvertViToAixmlAsync(@"C:\p\My.vi", xmlPath, returnContent, maxContentChars);

    [Fact]
    public async Task The_reader_reads_the_named_vi_into_the_named_file()
    {
        var xmlPath = _dir.PathOf("out.xml");

        await ExportAsync(xmlPath);

        Assert.Equal([@"C:\p\My.vi"], _lv.ReadVis);
        Assert.Equal([Path.GetFullPath(xmlPath)], _lv.ReadTargets);
    }

    [Fact]
    public async Task Reports_the_written_file_and_returns_its_content_inline()
    {
        _lv.ReadXml = Xml;
        var xmlPath = _dir.PathOf("out.xml");

        var result = await ExportAsync(xmlPath);

        Assert.Equal(0, Res.Int(result, "errorCode"));
        Assert.True(Res.Bool(result, "xmlWritten"));
        Assert.Equal(Path.GetFullPath(xmlPath), Res.Str(result, "xmlPath"));
        Assert.Equal(Xml.Length, Res.Long(result, "xmlBytes"));
        Assert.False(Res.Bool(result, "xmlTruncated"));
        Assert.Equal(Xml, Res.Str(result, "xml"));
    }

    [Fact]
    public async Task Content_can_be_left_out_for_a_large_conversion()
    {
        _lv.ReadXml = Xml;

        var result = await ExportAsync(_dir.PathOf("out.xml"), returnContent: false);

        Assert.True(Res.Bool(result, "xmlWritten"));
        Assert.False(Res.Has(result, "xml"));
    }

    [Fact]
    public async Task Inline_content_is_truncated_at_the_requested_size_and_says_so()
    {
        _lv.ReadXml = Xml;

        var result = await ExportAsync(_dir.PathOf("out.xml"), maxContentChars: 10);

        Assert.True(Res.Bool(result, "xmlTruncated"));
        Assert.Equal(10, Res.Str(result, "xml").Length);
        Assert.Equal(Xml.Length, Res.Long(result, "xmlBytes"));   // the real size is still reported
    }

    [Fact]
    public async Task maxContentChars_zero_means_unlimited()
    {
        _lv.ReadXml = Xml;

        var result = await ExportAsync(_dir.PathOf("out.xml"), maxContentChars: 0);

        Assert.False(Res.Bool(result, "xmlTruncated"));
        Assert.Equal(Xml, Res.Str(result, "xml"));
    }

    [Fact]
    public async Task A_missing_output_file_is_reported_rather_than_faked()
    {
        // the reader answered success but wrote nothing: xmlWritten must be false
        _lv.OnRead = (_, _) => PyLabviewStandIn.Written();

        var result = await ExportAsync(_dir.PathOf("never-written.xml"));

        Assert.False(Res.Bool(result, "xmlWritten"));
        Assert.False(Res.Has(result, "xmlPath"));
    }

    [Fact]
    public async Task A_failed_read_is_surfaced_with_the_readers_message()
    {
        _lv.OnRead = (_, _) => PyLabviewStandIn.Failed("Traceback: the heap could not be parsed");

        var result = await ExportAsync(_dir.PathOf("out.xml"));

        Assert.Equal(1, Res.Int(result, "errorCode"));
        Assert.Equal("composerFailed", Res.Str(result, "errorKind"));
        Assert.Equal("Traceback: the heap could not be parsed", Res.Str(result, "errorMessage"));
        Assert.False(Res.Bool(result, "xmlWritten"));
    }
}

/// <summary>
/// The export cache as the pylabview read uses it (CachedReader). The store's own rules are
/// covered in AixmlExportStoreTests; what matters here is that a hit never reaches the reader,
/// that a miss still stores, and that the answer says which of the two happened.
///
/// The installation roots are passed through the internal core method rather than set on a
/// static, so these tests can run beside every other test class without one of them deciding what
/// counts as installed LabVIEW for the others.
/// </summary>
public class AixmlExportCacheTests : IDisposable
{
    private const string ExportedXml =
        """<VI _name="Scale TDMS Data.vi"><Node _name="Add" uid="143"/></VI>""";

    private readonly string _tree;
    private readonly string _install;
    private readonly string _viPath;
    private readonly IReadOnlyList<string> _roots;
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    public AixmlExportCacheTests()
    {
        _tree = Path.Combine(Path.GetTempPath(), "lvai-cache-tool-tests",
                             Guid.NewGuid().ToString("N"));
        _install = Path.Combine(_tree, "LabVIEW 2026");

        var examples = Path.Combine(_install, "examples");
        Directory.CreateDirectory(examples);

        _viPath = Path.Combine(examples, "Scale TDMS Data.vi");
        File.WriteAllText(_viPath, "PRETEND-VI-BYTES");
        _roots = [_install];
        _lv.ReadXml = ExportedXml;
    }

    public void Dispose()
    {
        try
        {
            foreach (var sidecar in Directory.EnumerateFiles(AixmlExportStore.Directory, "*.json"))
            {
                if (!File.ReadAllText(sidecar).Contains(
                        _tree.Replace(@"\", @"\\"), StringComparison.OrdinalIgnoreCase)) continue;

                File.Delete(Path.ChangeExtension(sidecar, ".xml"));
                File.Delete(sidecar);
            }
        }
        catch { /* best effort */ }

        try { Directory.Delete(_tree, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string Out(string name) => Path.Combine(_tree, "out", name);

    private Task<string> ConvertAsync(string viPath, string xmlPath, bool refresh = false) =>
        AixmlTools.ReadViCoreAsync(viPath, xmlPath, returnContent: true, maxContentChars: 60000,
                                   timeoutSeconds: 180, refresh: refresh, roots: _roots);

    /// <summary>
    /// Issues #215 and #217 at their root: the answer describes the file at the target path, so a
    /// failed export over a file an EARLIER call left there answered that file - `xmlWritten` true
    /// and the other VI's content - as this export. The target is removed first now.
    /// </summary>
    [Fact]
    public async Task A_failed_export_never_answers_a_file_an_earlier_call_left_at_the_path()
    {
        var target = Out("shared.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllTextAsync(target, """<VI _name="Other.vi"><Call target="Z.vi" uid="1"/></VI>""");
        _lv.ReadXml = null;   // the read writes nothing

        var answer = await ConvertAsync(Path.Combine(_tree, "Mine.vi"), target, refresh: true);

        Assert.NotEqual(0, Res.Int(answer, "errorCode"));
        Assert.False(Res.Bool(answer, "xmlWritten"));
        Assert.Null(System.Text.Json.Nodes.JsonNode.Parse(answer)!["xml"]);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task An_installation_vi_is_exported_once_and_served_from_disk_after_that()
    {
        var first = await ConvertAsync(_viPath, Out("first.xml"));
        Assert.False(Res.Bool(first, "fromCache"));
        Assert.Contains("Written to the export cache", Res.Str(first, "cacheNote"));

        var second = await ConvertAsync(_viPath, Out("second.xml"));

        Assert.True(Res.Bool(second, "fromCache"));
        Assert.Equal(ExportedXml, Res.Str(second, "xml"));
        Assert.Equal(1, _lv.Reads);   // read once
    }

    /// <summary>
    /// A hit is two file reads and a copy. It has to answer with no reader behind it at all,
    /// because that is half of what the cache is worth.
    /// </summary>
    [Fact]
    public async Task A_hit_writes_the_destination_file_the_caller_asked_for()
    {
        await ConvertAsync(_viPath, Out("first.xml"));
        var destination = Out("second.xml");
        var result = await ConvertAsync(_viPath, destination);

        Assert.True(Res.Bool(result, "xmlWritten"));
        Assert.Equal(ExportedXml, await File.ReadAllTextAsync(destination));
        Assert.Equal(0, Res.Int(result, "errorCode"));
    }

    [Fact]
    public async Task refresh_reads_again_even_when_an_entry_exists()
    {
        await ConvertAsync(_viPath, Out("first.xml"));
        var result = await ConvertAsync(_viPath, Out("again.xml"), refresh: true);

        Assert.False(Res.Bool(result, "fromCache"));
        Assert.Equal(2, _lv.Reads);
    }

    [Fact]
    public async Task User_code_is_re_exported_every_time_and_the_answer_says_why()
    {
        var mine = Path.Combine(_tree, "MyProject", "Analysis.vi");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        await File.WriteAllTextAsync(mine, "PRETEND-VI-BYTES");

        await ConvertAsync(mine, Out("first.xml"));
        var result = await ConvertAsync(mine, Out("second.xml"));

        Assert.False(Res.Bool(result, "fromCache"));
        Assert.Contains("outside the LabVIEW installation", Res.Str(result, "cacheNote"));
        Assert.Equal(2, _lv.Reads);
    }

    /// <summary>
    /// A failed read can still leave a partial file behind. Caching that would serve the failure
    /// back for as long as the VI sits untouched, which is the one way this cache could do damage.
    /// </summary>
    [Fact]
    public async Task A_failed_export_is_not_cached()
    {
        _lv.OnRead = (_, target) =>
        {
            File.WriteAllText(target, "<VI-partial");
            return PyLabviewStandIn.Failed("the reader stopped half way");
        };

        var first = await ConvertAsync(_viPath, Out("first.xml"));
        Assert.Contains("the read failed", Res.Str(first, "cacheNote"));

        var second = await ConvertAsync(_viPath, Out("second.xml"));

        Assert.False(Res.Bool(second, "fromCache"));
        Assert.Equal(2, _lv.Reads);
    }

    [Fact]
    public async Task A_rewritten_vi_is_exported_again_rather_than_served_stale()
    {
        await ConvertAsync(_viPath, Out("first.xml"));
        await File.WriteAllTextAsync(_viPath, "PRETEND-VI-BYTES-BUT-DIFFERENT");

        var result = await ConvertAsync(_viPath, Out("second.xml"));

        Assert.False(Res.Bool(result, "fromCache"));
        Assert.Equal(2, _lv.Reads);
    }
}

/// <summary>
/// The batch export, which exists for candidate triage: deciding which example or template is the
/// right starting point costs one export per candidate, and one tool call per export.
///
/// What is asserted here is the split that makes it worth having - cached exports served together
/// without a connection, everything else sequential through LabVIEW, because LabVIEW serialises
/// those regardless (measured: six concurrent generate calls took 559 ms against 543 ms one after
/// another).
/// </summary>
public class AixmlBatchExportTests : IDisposable
{
    private const string ExportedXml = """<VI _name="Candidate.vi"><Node _name="Add" uid="1"/></VI>""";

    private readonly string _tree;
    private readonly string _install;
    private readonly string _examples;
    private readonly string _out;
    private readonly IReadOnlyList<string> _roots;

    public AixmlBatchExportTests()
    {
        _tree = Path.Combine(Path.GetTempPath(), "lvai-batch-tests", Guid.NewGuid().ToString("N"));
        _install = Path.Combine(_tree, "LabVIEW 2026");
        _examples = Path.Combine(_install, "examples");
        _out = Path.Combine(_tree, "out");
        Directory.CreateDirectory(_examples);
        _roots = [_install];
    }

    public void Dispose()
    {
        try
        {
            foreach (var sidecar in Directory.EnumerateFiles(AixmlExportStore.Directory, "*.json"))
            {
                if (!File.ReadAllText(sidecar).Contains(
                        _tree.Replace(@"\", @"\\"), StringComparison.OrdinalIgnoreCase)) continue;

                File.Delete(Path.ChangeExtension(sidecar, ".xml"));
                File.Delete(sidecar);
            }
        }
        catch { /* best effort */ }

        try { Directory.Delete(_tree, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>An example VI at <paramref name="relative"/> under the fake installation.</summary>
    private string Example(string relative)
    {
        var path = Path.Combine(_examples, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "PRETEND-VI-BYTES");
        return path;
    }

    private Task<string> BatchAsync(AixmlTools tools, IEnumerable<string> vis,
                                    bool returnContent = false, bool refresh = false) =>
        tools.ConvertVisToAixmlCoreAsync(string.Join(Environment.NewLine, vis), _out,
                                         returnContent, maxContentChars: 20000,
                                         timeoutSeconds: 180, refresh: refresh, roots: _roots, composed: true);

    /// <summary>The reader the batch runs on the pylabview route, answered by the test.</summary>
    private static PyLabviewStandIn Reader()
    {
        var lv = PyLabviewStandIn.Use();
        lv.ReadXml = ExportedXml;
        return lv;
    }

    private static AixmlTools Tools() => new(PyLabviewStandIn.NoService());

    private static JsonNode Parse(string result) => JsonNode.Parse(result)!;
    private static JsonArray Rows(string result) => Parse(result)["results"]!.AsArray();

    [Fact]
    public async Task Cached_candidates_are_served_and_only_the_rest_reach_labview()
    {
        var lv = Reader();
        var tools = Tools();

        var a = Example("A/First.vi");
        var b = Example("B/Second.vi");
        var c = Example("C/Third.vi");

        await BatchAsync(tools, [a, b]);                      // first pass: both exported
        Assert.Equal(2, lv.Reads);

        var second = await BatchAsync(tools, [a, b, c]);      // a and b cached, c is new

        Assert.Equal(3, (int)Parse(second)["requested"]!);
        Assert.Equal(2, (int)Parse(second)["fromCache"]!);
        Assert.Equal(1, (int)Parse(second)["exported"]!);
        Assert.Equal(0, (int)Parse(second)["failed"]!);
        Assert.Equal(3, lv.Reads);   // only c was asked for
    }

    [Fact]
    public async Task A_second_pass_over_the_same_candidates_does_not_touch_labview_at_all()
    {
        var lv = Reader();
        var tools = Tools();
        var vis = new[] { Example("A/First.vi"), Example("B/Second.vi") };

        await BatchAsync(tools, vis);
        var again = await BatchAsync(tools, vis);

        Assert.Equal(2, (int)Parse(again)["fromCache"]!);
        Assert.Equal(2, lv.Reads);
        Assert.Contains("no LabVIEW asked", (string)Parse(again)["note"]!);
    }

    [Fact]
    public async Task Every_row_names_the_file_it_wrote()
    {
        var lv = Reader();
        var tools = Tools();

        var result = await BatchAsync(tools, [Example("A/First.vi")]);
        var row = Rows(result)[0]!;

        Assert.True((bool)row["xmlWritten"]!);
        Assert.Equal(ExportedXml.Length, (long)row["xmlBytes"]!);
        Assert.Equal(ExportedXml, await File.ReadAllTextAsync((string)row["xmlPath"]!));
    }

    [Fact]
    public async Task Duplicate_paths_collapse_into_one_export()
    {
        var lv = Reader();
        var tools = Tools();
        var a = Example("A/First.vi");

        var result = await BatchAsync(tools, [a, a, a]);

        Assert.Equal(1, (int)Parse(result)["requested"]!);
        Assert.Equal(1, lv.Reads);
    }

    /// <summary>
    /// "Read Data.vi" in two example folders is two different examples. Naming the output after
    /// the leaf alone would have one silently overwrite the other, and the caller would compare
    /// two candidates that were the same file.
    /// </summary>
    [Fact]
    public async Task Two_candidates_with_the_same_leaf_name_get_separate_files()
    {
        var lv = Reader();
        var tools = Tools();

        var result = await BatchAsync(tools,
            [Example("A/Read Data.vi"), Example("B/Read Data.vi")]);

        var paths = Rows(result).Select(r => (string)r!["xmlPath"]!).ToList();
        Assert.Equal(2, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(paths, p => Assert.Contains("Read Data.", p));
    }

    /// <summary>
    /// A comma is legal in a Windows path, so the shared comma/newline splitter would tear this
    /// one in half and report two paths that do not exist.
    /// </summary>
    [Fact]
    public async Task A_comma_in_a_path_survives_because_the_split_is_on_newlines()
    {
        var lv = Reader();
        var tools = Tools();

        var vi = Example("Rev 2, final/First.vi");
        var result = await BatchAsync(tools, [vi]);

        Assert.Equal(1, (int)Parse(result)["requested"]!);
        Assert.Equal(vi, (string)Rows(result)[0]!["viPath"]!);
        Assert.Equal(0, (int)Parse(result)["failed"]!);
    }

    [Fact]
    public async Task Content_is_left_out_by_default_and_returned_on_request()
    {
        var lv = Reader();
        var tools = Tools();
        var vi = Example("A/First.vi");

        var quiet = await BatchAsync(tools, [vi]);
        Assert.Null(Rows(quiet)[0]!["xml"]);

        var loud = await BatchAsync(tools, [vi], returnContent: true);
        Assert.Equal(ExportedXml, (string)Rows(loud)[0]!["xml"]!);
        Assert.False((bool)Rows(loud)[0]!["xmlTruncated"]!);
    }

    [Fact]
    public async Task A_failing_export_is_reported_per_vi_and_the_batch_still_finishes()
    {
        var lv = Reader();
        lv.ReadXml = null;
        var tools = Tools();

        var result = await BatchAsync(tools, [Example("A/First.vi"), Example("B/Second.vi")]);

        Assert.Equal(2, (int)Parse(result)["failed"]!);
        Assert.Equal(0, (int)Parse(result)["exported"]!);
        Assert.Equal(2, Rows(result).Count);
        Assert.All(Rows(result), r => Assert.Equal(-1, (int)r!["errorCode"]!));
        Assert.All(Rows(result), r => Assert.Contains("stand-in", (string)r!["errorMessage"]!));
    }

    [Fact]
    public async Task refresh_ignores_the_cache_for_every_candidate()
    {
        var lv = Reader();
        var tools = Tools();
        var vis = new[] { Example("A/First.vi"), Example("B/Second.vi") };

        await BatchAsync(tools, vis);
        var refreshed = await BatchAsync(tools, vis, refresh: true);

        Assert.Equal(0, (int)Parse(refreshed)["fromCache"]!);
        Assert.Equal(4, lv.Reads);
    }
}

public class AixmlValidateTests : IDisposable
{
    private readonly TempTree _dir = new("lvai-validate-tests");
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    public void Dispose() => _dir.Dispose();

    private string Doc(string name) =>
        _dir.Write(name, """<VI _name="Doc.vi" description="d"><Node _name="Add" uid="4200"/></VI>""");

    [Fact]
    public async Task It_composes_the_document_into_scratch_and_leaves_nothing_behind()
    {
        var result = await new AixmlTools(PyLabviewStandIn.NoService()).ValidateAixmlAsync(Doc("ok.xml"));

        Assert.Equal(0, Res.Int(result, "errorCode"));
        Assert.Equal("No Error", Res.Str(result, "errorMessage"));
        Assert.Equal("composer", Res.Str(result, "validatedBy"));
        var composed = Assert.Single(_lv.ComposedVis);
        Assert.EndsWith("ok.vi", composed);
        Assert.False(File.Exists(composed));
    }

    [Fact]
    public async Task Reports_a_validation_failure()
    {
        _lv.OnCompose = (_, _) => PyLabviewStandIn.Refused("UNSUPPORTED: node Bogus");

        var result = await new AixmlTools(PyLabviewStandIn.NoService()).ValidateAixmlAsync(Doc("bad.xml"));

        Assert.Equal(2, Res.Int(result, "errorCode"));
        Assert.Equal("composerRefused", Res.Str(result, "errorKind"));
        Assert.Contains("Bogus", Res.Str(result, "errorMessage"));
    }
}

public class AixmlConvertAixmlToViTests : IDisposable
{
    private readonly TempTree _dir = new("lvai-convert-tests");
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    public void Dispose() => _dir.Dispose();

    private string Doc() =>
        _dir.Write("src.xml", """<VI _name="New.vi" description="d"><Node _name="Add" uid="4200"/></VI>""");

    private Task<string> ConvertAsync(string viPath) =>
        new AixmlTools(PyLabviewStandIn.NoService()).ConvertAixmlToViAsync(Doc(), viPath);

    [Fact]
    public async Task Reports_that_a_new_vi_appeared_and_how_big_it_is()
    {
        _lv.OnCompose = (_, vi) => { File.WriteAllText(vi, "PRETEND-VI-BYTES"); return PyLabviewStandIn.Written(); };
        var viPath = _dir.PathOf("New.vi");

        var result = await ConvertAsync(viPath);

        Assert.False(Res.Bool(result, "viExisted"));
        Assert.True(Res.Bool(result, "viExistsNow"));
        Assert.Equal("PRETEND-VI-BYTES".Length, Res.Long(result, "viBytes"));
        Assert.Equal(Path.GetFullPath(viPath), Res.Str(result, "viPath"));
        Assert.True(Res.Bool(result, "executable"));
    }

    [Fact]
    public async Task Flags_an_overwrite_of_an_existing_vi()
    {
        var viPath = _dir.Write("Existing.vi", "old");
        _lv.OnCompose = (_, vi) => { File.WriteAllText(vi, "new-and-longer"); return PyLabviewStandIn.Written(); };

        var result = await ConvertAsync(viPath);

        Assert.True(Res.Bool(result, "viExisted"));
        Assert.True(Res.Bool(result, "viExistsNow"));
    }

    [Fact]
    public async Task Reports_when_no_vi_was_produced()
    {
        _lv.OnCompose = (_, _) => PyLabviewStandIn.Refused("UNSUPPORTED: node Add");

        var result = await ConvertAsync(_dir.PathOf("Nope.vi"));

        Assert.False(Res.Bool(result, "viExistsNow"));
        Assert.Equal("composerRefused", Res.Str(result, "errorKind"));
    }
}

/// <summary>
/// <c>lvai_check_aixml</c> at the TOOL boundary — reading the file, writing the repaired one, and
/// the answer a caller reads. The checks themselves are covered in <c>AixmlCheckTests</c>; what is
/// exercised here is everything between those and the client, which is where the 2026-09-04
/// additions could still be wired up wrong while every unit test passes.
///
/// No LabVIEW: this tool never touches gRPC, which is the point of it existing.
/// </summary>
public sealed class AixmlCheckToolTests : IDisposable
{
    private readonly string _dir =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())).FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string name, string xml)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, xml);
        return path;
    }

    /// <summary>Both 2026-09-04 faults in one file, plus a terminal that is already correct.</summary>
    private const string Faulty = """
        <VI _name="Probe.vi" description="d">
          <Constant _name="mode" type="uint32{open,open or create,create or replace}" value="open or create" outputs="value:4300.value" uid="4300" uid_parent="root"/>
          <Control _name="in" conIdx="1" connection="recommended" outputs="value:4310.value" type="double" uid="4310" uid_parent="root" value="0"/>
          <Indicator _name="out" conIdx="2" inputs="value:4310.value" type="double" uid="4320" uid_parent="root" value="0"/>
        </VI>
        """;

    [Fact]
    public async Task Reports_the_enum_label_and_the_required_output_without_touching_the_file()
    {
        var path = Write("probe.xml", Faulty);

        var result = await new AixmlTools(null!).CheckAixmlAsync(path);
        var findings = JsonNode.Parse(result)!["findings"]!.AsArray()
                               .Select(f => (string)f!["code"]!).ToList();

        Assert.Contains("enumValueIsALabel", findings);
        Assert.Contains("outputTerminalDefaultsToRequired", findings);
        // Read-only unless fix was asked for - a check that rewrites by default would be a trap.
        Assert.Equal(Faulty, File.ReadAllText(path));
    }

    [Fact]
    public async Task Fix_writes_the_repaired_file_in_place()
    {
        var path = Write("probe.xml", Faulty);

        await new AixmlTools(null!).CheckAixmlAsync(path, fix: true);

        var repaired = File.ReadAllText(path);
        Assert.Contains("value=\"1\"", repaired, StringComparison.Ordinal);          // the enum index
        Assert.Contains("connection=\"recommended\"", repaired, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"open or create\"", repaired, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fix_can_write_to_a_separate_path_and_leave_the_source_alone()
    {
        var path = Write("probe.xml", Faulty);
        var target = Path.Combine(_dir, "repaired.xml");

        await new AixmlTools(null!).CheckAixmlAsync(path, fix: true, fixedPath: target);

        Assert.Equal(Faulty, File.ReadAllText(path));
        Assert.Contains("value=\"1\"", File.ReadAllText(target), StringComparison.Ordinal);
    }

    /// <summary>
    /// What <c>lvai_generate_vi</c> consumes. The repairs have to reach the COPY it generates from,
    /// or the tool reports a repair it never applied - the failure mode this pair guards.
    /// </summary>
    [Fact]
    public void The_generate_path_gets_a_repaired_copy_and_leaves_the_original()
    {
        var path = Write("probe.xml", Faulty);

        var (source, report) = AixmlTools.Repaired(path);

        Assert.NotNull(report);
        Assert.NotEqual(path, source);
        Assert.Equal(Faulty, File.ReadAllText(path));
        Assert.Contains("value=\"1\"", File.ReadAllText(source), StringComparison.Ordinal);
        Assert.Contains("connection=\"recommended\"", File.ReadAllText(source), StringComparison.Ordinal);
    }

    [Fact]
    public void A_clean_file_is_generated_from_ITSELF_rather_than_from_a_copy()
    {
        // Same reasoning as ACleanFileIsNotREWRITTENByARepair: a caller comparing the two paths
        // must be able to tell "nothing to do" from "rewritten".
        var path = Write("clean.xml", """
            <VI _name="X.vi" description="d"><Indicator _name="out" conIdx="2" connection="recommended" inputs="value:4300.value" type="double" uid="4320" uid_parent="root" value="0"/></VI>
            """);

        var (source, report) = AixmlTools.Repaired(path);

        Assert.Null(report);
        Assert.Equal(path, source);
    }
}
