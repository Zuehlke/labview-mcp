using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_vi_terminals, at the tool level. The parser has its own tests; what is pinned here is the
/// PROVENANCE line - whether the export came from the cache or from LabVIEW.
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
/// "Export served from the cache, taken …" with no LabVIEW round trip.
///
/// No collection attribute: the whole suite runs one class at a time via xunit.runner.json, because
/// per-class attributes were measured NOT to be enough - see the note in the csproj.
/// </summary>
public sealed class InspectToolsTests : IDisposable
{
    public InspectToolsTests() => FakeGrpcBackend.Use();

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

    private static async Task<LvaiTestServer> ServerWith(string? xml = Aixml)
    {
        var server = await LvaiTestServer.StartAsync();
        server.Service.XmlFileContent = xml;
        return server;
    }

    [Fact]
    public async Task ItReportsWhereTheExportCameFrom()
    {
        await using var server = await ServerWith();

        var result = await new InspectTools(server.Connection).ViTerminalsAsync(WriteVi());

        Assert.Contains("Exported from LabVIEW", result);
    }

    /// <summary>
    /// Own code is never cached - an export depends on subVIs the per-VI key cannot see - and the
    /// difference between "next read is free" and "next read costs this again" is worth saying.
    /// </summary>
    [Fact]
    public async Task CodeOutsideTheInstallationIsReportedAsNotCached()
    {
        await using var server = await ServerWith();

        var result = await new InspectTools(server.Connection).ViTerminalsAsync(WriteVi());

        Assert.Contains("NOT cached", result);
        Assert.Contains("only VIs inside the LabVIEW installation", result);
    }

    [Fact]
    public async Task TheTerminalsThemselvesStillComeBack()
    {
        await using var server = await ServerWith();

        var result = await new InspectTools(server.Connection).ViTerminalsAsync(WriteVi());

        Assert.Contains("in one", result);
        Assert.Contains("out one", result);
        Assert.Contains("conIdx 11", result);
        // the ready-to-paste Call, which is the point of the tool
        Assert.Contains(@"inputs=""in one:,error in (no error):""", result);
    }

    /// <summary>
    /// The provenance goes after the Call, so it never pushes the Call out of a truncated view -
    /// and only the backend line follows it (since 2026-10-12, when the tool learned `backend`).
    /// </summary>
    [Fact]
    public async Task TheProvenanceFollowsTheCallAndOnlyTheBackendLineFollowsIt()
    {
        await using var server = await ServerWith();

        var result = await new InspectTools(server.Connection).ViTerminalsAsync(WriteVi());

        var lines = result.TrimEnd().Split(Environment.NewLine);
        Assert.StartsWith("backend: grpc - backendSource: test: fake gRPC service", lines[^1]);
        Assert.EndsWith("cannot see.", lines[^3]);
        Assert.True(result.IndexOf("<Call ", StringComparison.Ordinal) <
                    result.IndexOf("Exported from LabVIEW", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheBackendTheCallNamedIsTheOneTheAnswerNames()
    {
        await using var server = await ServerWith();

        var result = await new InspectTools(server.Connection).ViTerminalsAsync(WriteVi(), backend: "grpc");

        Assert.EndsWith("backend: grpc - backendSource: call", result.TrimEnd());
        Assert.Single(server.Service.Received, r => r.Method == "ConvertVIToAIXML");
    }

    [Fact]
    public async Task AnUnknownBackendIsRefusedBeforeAnyExport()
    {
        await using var server = await ServerWith();

        var result = await new InspectTools(server.Connection).ViTerminalsAsync(WriteVi(), backend: "nigel");

        Assert.Equal("unknownBackend", Res.Str(result, "errorKind"));
        Assert.DoesNotContain(server.Service.Received, r => r.Method == "ConvertVIToAIXML");
    }

    /// <summary>A JSON refusal out of this text tool carries the backend as FIELDS, not as a line.</summary>
    [Fact]
    public async Task AJsonAnswerNamesTheBackendAsFields()
    {
        await using var server = await ServerWith();

        var result = await new InspectTools(server.Connection)
            .ViTerminalsAsync(Path.Combine(_dir, "absent.vi"), backend: "grpc");

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal("grpc", Res.Str(result, "backend"));
        Assert.Equal("call", Res.Str(result, "backendSource"));
    }

    [Fact]
    public async Task RefreshStillExportsAndStillReports()
    {
        await using var server = await ServerWith();

        var result = await new InspectTools(server.Connection)
            .ViTerminalsAsync(WriteVi(), refresh: true);

        Assert.Contains("Exported from LabVIEW", result);
        Assert.Single(server.Service.Received, r => r.Method == "ConvertVIToAIXML");
    }

    [Fact]
    public async Task AMissingViIsReportedRatherThanExported()
    {
        await using var server = await ServerWith();

        var result = await new InspectTools(server.Connection)
            .ViTerminalsAsync(Path.Combine(_dir, "absent.vi"));

        Assert.False(Res.Bool(result, "ok"));
        Assert.DoesNotContain(server.Service.Received, r => r.Method == "ConvertVIToAIXML");
    }

    /// <summary>
    /// A path THROUGH an .llb container FILE reaches NI's converter as it is (2026-10-15). It used
    /// to stop at the server's own existence check with FileNotFoundException, which is why no
    /// DAQmx VI's terminals could be read; NI was measured taking the path unchanged.
    /// </summary>
    [Fact]
    public async Task APathThroughAnLlbFileReachesNIsConverterUnchanged()
    {
        await using var server = await ServerWith();
        var container = Path.Combine(_dir, "widgets.llb");
        File.WriteAllText(container, "a container file, not a folder");
        var member = Path.Combine(container, "Widget.vi");

        var result = await new InspectTools(server.Connection).ViTerminalsAsync(member, backend: "grpc");

        Assert.Contains("in one", result);
        var (_, request) = Assert.Single(server.Service.Received, r => r.Method == "ConvertVIToAIXML");
        Assert.Equal(member, ((LabVIEWMcp.Lvai.ConvertVIToAIXMLRequest)request).ViPath);
    }

    /// <summary>An .llb that is a FOLDER holds ordinary files: a missing one is still missing.</summary>
    [Fact]
    public async Task AMissingViInAnLlbFolderIsStillReportedMissing()
    {
        await using var server = await ServerWith();
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "folder.llb")).FullName;

        var result = await new InspectTools(server.Connection)
            .ViTerminalsAsync(Path.Combine(folder, "absent.vi"), backend: "grpc");

        Assert.False(Res.Bool(result, "ok"));
        Assert.DoesNotContain(server.Service.Received, r => r.Method == "ConvertVIToAIXML");
    }

    /// <summary>
    /// A childless VI element is the documented silent export failure - the diagram was withheld,
    /// not absent. "0 terminals" would be the empty answer this tool exists to prevent.
    /// </summary>
    [Fact]
    public async Task AWithheldDiagramIsAnErrorNotZeroTerminals()
    {
        await using var server = await ServerWith("""<VI _name="Locked.vi" description="x"/>""");

        var result = await new InspectTools(server.Connection).ViTerminalsAsync(WriteVi());

        Assert.Equal("noTerminalsFound", Res.Str(result, "errorKind"));
    }

    /// <summary>
    /// The global ErrorCode, not ErrorCodeByMethod: the fake honours the per-RPC override for
    /// ValidateAIXML, ConvertAIXMLToVI and RunVIAsTopLevel only, which its own remarks say.
    /// </summary>
    [Fact]
    public async Task AFailedExportSaysSoAndRemovesItsScratchFile()
    {
        await using var server = await ServerWith();
        server.Service.ErrorCode = 7;

        var result = await new InspectTools(server.Connection).ViTerminalsAsync(WriteVi());
        var request = server.Service.Last<LabVIEWMcp.Lvai.ConvertVIToAIXMLRequest>("ConvertVIToAIXML");

        Assert.Equal("exportFailed", Res.Str(result, "errorKind"));
        Assert.False(File.Exists(request.AiXMLFilePath));
    }

    [Fact]
    public async Task ASuccessfulReplyWithoutAnExportDoesNotReusePreviousTerminals()
    {
        await using var server = await ServerWith();
        var tool = new InspectTools(server.Connection);
        var vi = WriteVi();

        Assert.Contains("in one", await tool.ViTerminalsAsync(vi, backend: "grpc", refresh: true));
        server.Service.XmlFileContent = null;
        var result = await tool.ViTerminalsAsync(vi, backend: "grpc", refresh: true);

        Assert.StartsWith("{", result);
        Assert.Equal("exportUnreadable", Res.Str(result, "errorKind"));
    }

    [Fact]
    public async Task OverlappingReadsOfDifferentSameNamedVIsKeepTheirOwnTerminals()
    {
        await using var firstServer = await ServerWith();
        await using var secondServer = await ServerWith(Aixml.Replace("in one", "other input"));
        var firstExportWritten = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        firstServer.Service.BeforeXmlExportReply = (_, ct) =>
        {
            firstExportWritten.SetResult();
            return releaseFirst.Task.WaitAsync(ct);
        };
        var otherFolder = Directory.CreateDirectory(Path.Combine(_dir, "other")).FullName;
        var otherVi = WriteVi(Path.Combine(otherFolder, "Widget.vi"));

        var first = new InspectTools(firstServer.Connection)
            .ViTerminalsAsync(WriteVi(), backend: "grpc", refresh: true);
        try
        {
            await firstExportWritten.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var other = await new InspectTools(secondServer.Connection)
                .ViTerminalsAsync(otherVi, backend: "grpc", refresh: true);
            Assert.Contains("other input", other);
        }
        finally
        {
            releaseFirst.TrySetResult();
        }

        Assert.Contains("in one", await first);
    }

    /// <summary>The scratch export lives under the cache root for the duration of its read.</summary>
    [Fact]
    public async Task TheScratchExportLivesUnderTheCacheRootAndIsRemoved()
    {
        await using var server = await ServerWith();

        var result = await new InspectTools(server.Connection).ViTerminalsAsync(WriteVi());
        var request = server.Service.Last<LabVIEWMcp.Lvai.ConvertVIToAIXMLRequest>("ConvertVIToAIXML");

        Assert.Contains("in one", result);
        Assert.Equal(CacheDirectory.Scratch, Path.GetDirectoryName(request.AiXMLFilePath));
        Assert.False(File.Exists(request.AiXMLFilePath));
    }
}
