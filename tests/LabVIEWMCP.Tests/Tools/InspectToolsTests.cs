using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_vi_terminals, at the tool level. The parser has its own tests; what is pinned here is the
/// PROVENANCE line - whether the export came from the cache or from the reader.
///
/// It exists because the omission was reported three times independently: the tool used the export
/// cache and said nothing about it, so a hit and a fresh export produced identical answers and the
/// only way to tell them apart was to watch the cache directory from outside the tool. Every other
/// cache in this server reports its own state; this one now does too.
///
/// A cache HIT is not reachable from here: <see cref="AixmlExportStore"/> only caches VIs under a
/// real LabVIEW installation, and a synthetic VI under the temp tree is by design never cacheable.
/// The hit path is verified live instead - measured on
/// `vi.lib\measure\masignal.llb\Basic Function Generator.vi`, which answered
/// "Export served from the cache, taken …" with no LabVIEW round trip. The reader is the test's
/// stand-in (PyLabviewStandIn) since NI's service was removed (2026-12-21).
///
/// No collection attribute: the whole suite runs one class at a time via xunit.runner.json, because
/// per-class attributes were measured NOT to be enough - see the note in the csproj.
/// </summary>
public sealed class InspectToolsTests : IDisposable
{
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    private readonly string _dir = Directory.CreateTempSubdirectory("lvai-terminals").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>A plain VI: two controls and one indicator, which is all the parser needs.</summary>
    private const string Aixml = """
        <VI _name="Widget.vi" description="x">
          <Control _name="in one" conIdx="11" connection="required" type="string" uid="10" uid_parent="root" value=""/>
          <Control _name="error in (no error)" conIdx="8" connection="optional" type="cluster{bool.status,int32.code,string.source}" uid="11" uid_parent="root" value="[false,0,]"/>
          <Indicator _name="out one" conIdx="3" connection="recommended" type="double" uid="20" uid_parent="root" value="0"/>
        </VI>
        """;

    private string WriteVi(string name = "Widget.vi")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "not really a VI, but a real file");
        return path;
    }

    public InspectToolsTests() => _lv.ReadXml = Aixml;

    private static InspectTools Tool() => new();

    [Fact]
    public async Task CodeOutsideTheInstallationIsReportedAsNotCached()
    {
        var result = await Tool().ViTerminalsAsync(WriteVi());

        Assert.Contains("Not cached: this VI is outside the LabVIEW installation", result);
    }

    [Fact]
    public async Task TheTerminalsThemselvesStillComeBack()
    {
        var result = await Tool().ViTerminalsAsync(WriteVi());

        Assert.Contains("in one", result);
        Assert.Contains("out one", result);
        Assert.Contains("conIdx 11", result);
        // the ready-to-paste Call, which is the point of the tool
        Assert.Contains(@"inputs=""in one:,error in (no error):""", result);
        Assert.Equal(1, _lv.Reads);
    }

    /// <summary>
    /// The provenance goes after the Call, so it never pushes the Call out of a truncated view -
    /// and only the backend line follows it.
    /// </summary>
    [Fact]
    public async Task TheProvenanceFollowsTheCallAndOnlyTheBackendLineFollowsIt()
    {
        var result = await Tool().ViTerminalsAsync(WriteVi());

        var lines = result.TrimEnd().Split(Environment.NewLine);
        Assert.StartsWith("backend: pylabview", lines[^1]);
        Assert.Contains("Read by vi2aixml.py", lines[^3]);
        Assert.True(result.IndexOf("<Call ", StringComparison.Ordinal) <
                    result.IndexOf("Read by vi2aixml.py", StringComparison.Ordinal));
    }

    /// <summary>A JSON refusal out of this text tool carries the backend as FIELDS, not as a line.</summary>
    [Fact]
    public async Task AJsonAnswerNamesTheBackendAsFields()
    {
        var result = await Tool().ViTerminalsAsync(Path.Combine(_dir, "absent.vi"));

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal("pylabview", Res.Str(result, "backend"));
        Assert.True(Res.Has(result, "backendSource"));
    }

    [Fact]
    public async Task AMissingViIsReportedRatherThanRead()
    {
        var result = await Tool().ViTerminalsAsync(Path.Combine(_dir, "absent.vi"));

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal(0, _lv.Reads);
    }

    /// <summary>
    /// A path THROUGH an .llb container FILE reaches the reader as it is (2026-10-15). It used to
    /// stop at the server's own existence check with FileNotFoundException, which is why no DAQmx
    /// VI's terminals could be read.
    /// </summary>
    [Fact]
    public async Task APathThroughAnLlbFileReachesTheReaderUnchanged()
    {
        var container = Path.Combine(_dir, "widgets.llb");
        File.WriteAllText(container, "a container file, not a folder");
        var member = Path.Combine(container, "Widget.vi");

        var result = await Tool().ViTerminalsAsync(member);

        Assert.Contains("in one", result);
        Assert.Equal([member], _lv.ReadVis);
    }

    /// <summary>
    /// A NAME as the palette index prints it is enough (2027-01-01): a test agent had the name, no path, and
    /// grepped vi.lib for two minutes while the build waited for it.
    /// </summary>
    [Theory]
    [InlineData("Widget.vi", "Widget.vi")]
    [InlineData(@"Gadgets.lvlib\3AWidget.vi", "Gadgets.lvlib:Widget.vi")]
    [InlineData("IMAQ Create", "IMAQ Create")]
    public async Task ANameIsResolvedToItsFileAndRead(string asked, string resolvedAs)
    {
        var tool = Tool();
        var file = WriteVi();
        var names = new List<string>();
        _lv.OnFind = name =>
        {
            names.Add(name);
            return new System.Text.Json.Nodes.JsonObject
            {
                ["path"] = file, ["target"] = "Gadgets.lvlib:Widget.vi",
                ["others"] = new System.Text.Json.Nodes.JsonArray(@"C:\other\Widget.vi"),
            }.ToJsonString();
        };

        var result = await tool.ViTerminalsAsync(asked);

        Assert.Equal([resolvedAs], names);
        Assert.Equal([file], _lv.ReadVis);
        Assert.StartsWith($"File: {file}", result);
        Assert.Contains("Call target: Gadgets.lvlib:Widget.vi", result);
        Assert.Contains(@"NOT this target: C:\other\Widget.vi", result);
        Assert.Contains("in one", result);
    }

    [Fact]
    public async Task ANameNobodyHasAnswersTheNamesLikeIt()
    {
        var tool = Tool();
        _lv.OnFind = _ => """{"error": "'Search' is not in the installation", "similar": ["Search and Replace Pattern.vi"]}""";

        var result = await tool.ViTerminalsAsync("Search");

        Assert.Equal("viNameNotFound", Res.Str(result, "errorKind"));
        Assert.Contains("Search and Replace Pattern.vi", result);
        Assert.Equal(0, _lv.Reads);
    }

    /// <summary>A path is never looked up as a name, and neither is a file that is there.</summary>
    [Fact]
    public async Task APathIsNotANameToLookUp()
    {
        var tool = Tool();
        _lv.OnFind = _ => throw new InvalidOperationException("a path was looked up as a name");

        Assert.Contains("in one", await tool.ViTerminalsAsync(WriteVi()));
        Assert.False(Res.Bool(await tool.ViTerminalsAsync(Path.Combine(_dir, "absent.vi")), "ok"));
        Assert.Null(InspectTools.InstalledName("sub/absent.vi"));
    }

    /// <summary>An .llb that is a FOLDER holds ordinary files: a missing one is still missing.</summary>
    [Fact]
    public async Task AMissingViInAnLlbFolderIsStillReportedMissing()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "folder.llb")).FullName;

        var result = await Tool().ViTerminalsAsync(Path.Combine(folder, "absent.vi"));

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal(0, _lv.Reads);
    }

    /// <summary>
    /// A childless VI element is the documented silent export failure - the diagram was withheld,
    /// not absent. "0 terminals" would be the empty answer this tool exists to prevent.
    /// </summary>
    [Fact]
    public async Task AWithheldDiagramIsAnErrorNotZeroTerminals()
    {
        _lv.ReadXml = """<VI _name="Locked.vi" description="x"/>""";

        var result = await Tool().ViTerminalsAsync(WriteVi());

        Assert.Equal("noTerminalsFound", Res.Str(result, "errorKind"));
    }

    [Fact]
    public async Task AFailedReadSaysSoAndRemovesItsScratchFile()
    {
        _lv.OnRead = (_, target) =>
        {
            File.WriteAllText(target, "<VI-partial");
            return PyLabviewStandIn.Failed("the reader stopped half way");
        };

        var result = await Tool().ViTerminalsAsync(WriteVi());

        Assert.Equal("exportFailed", Res.Str(result, "errorKind"));
        Assert.False(File.Exists(Assert.Single(_lv.ReadTargets)));
    }

    [Fact]
    public async Task ASuccessfulReadWithoutAnExportDoesNotReusePreviousTerminals()
    {
        var tool = Tool();
        var vi = WriteVi();

        Assert.Contains("in one", await tool.ViTerminalsAsync(vi, refresh: true));
        _lv.OnRead = (_, _) => PyLabviewStandIn.Written();   // success, and no file
        var result = await tool.ViTerminalsAsync(vi, refresh: true);

        Assert.StartsWith("{", result);
        Assert.Equal("exportUnreadable", Res.Str(result, "errorKind"));
    }

    [Fact]
    public async Task OverlappingReadsOfDifferentSameNamedVIsKeepTheirOwnTerminals()
    {
        var firstReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new ManualResetEventSlim();
        var otherFolder = Directory.CreateDirectory(Path.Combine(_dir, "other")).FullName;
        var otherVi = WriteVi(Path.Combine(otherFolder, "Widget.vi"));
        var firstVi = WriteVi();
        _lv.OnRead = (vi, target) =>
        {
            if (vi == firstVi)
            {
                File.WriteAllText(target, Aixml);
                firstReadStarted.SetResult();
                releaseFirst.Wait(TimeSpan.FromSeconds(10));
            }
            else File.WriteAllText(target, Aixml.Replace("in one", "other input"));
            return PyLabviewStandIn.Written();
        };

        var first = Task.Run(() => Tool().ViTerminalsAsync(firstVi, refresh: true));
        try
        {
            await firstReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var other = await Tool().ViTerminalsAsync(otherVi, refresh: true);
            Assert.Contains("other input", other);
        }
        finally
        {
            releaseFirst.Set();
        }

        Assert.Contains("in one", await first);
    }

    /// <summary>The scratch export lives under the cache root for the duration of its read.</summary>
    [Fact]
    public async Task TheScratchExportLivesUnderTheCacheRootAndIsRemoved()
    {
        var result = await Tool().ViTerminalsAsync(WriteVi());
        var target = Assert.Single(_lv.ReadTargets);

        Assert.Contains("in one", result);
        Assert.Equal(CacheDirectory.Scratch, Path.GetDirectoryName(target));
        Assert.False(File.Exists(target));
    }
}
