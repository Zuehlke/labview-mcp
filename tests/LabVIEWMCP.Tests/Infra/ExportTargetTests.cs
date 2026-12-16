using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The two tools that run without a prompt and still take an output path replace nothing but their
/// own earlier export. Until 2026-12-16 `lvai_convert_vi_to_aixml` deleted any file the path named -
/// before the VI was read, so a `viPath` that does not exist deleted it as well.
/// </summary>
public sealed class ExportTargetTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("exporttarget-").FullName;

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ } }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Theory]
    [InlineData("""<VI _name="A.vi"></VI>""")]
    [InlineData("<?xml version=\"1.0\"?>\r\n<!-- note -->\r\n<VI _name=\"A.vi\">")]   // truncated, still an export
    [InlineData("")]
    public void An_earlier_export_may_be_replaced(string content) =>
        Assert.Null(ExportTarget.AixmlRefusal(Write("a.xml", content)));

    [Fact]
    public void A_free_path_may_be_written() => Assert.Null(ExportTarget.AixmlRefusal(Path.Combine(_dir, "new.XML")));

    [Theory]
    [InlineData("build.xml", "<project/>", "exportTargetNotAnExport")]
    [InlineData("vision.xml", "<VISION/>", "exportTargetNotAnExport")]
    [InlineData("notes.xml", "text", "exportTargetNotAnExport")]
    [InlineData("Main.vi", "RSRC", "exportTargetNotXml")]
    [InlineData("run.bat", "", "exportTargetNotXml")]
    public void Any_other_file_is_refused(string name, string content, string kind) =>
        Assert.Equal(kind, Res.Str(ExportTarget.AixmlRefusal(Write(name, content))!, "errorKind"));

    [Theory]
    [InlineData(@"\\server.invalid\share\a.xml")]
    [InlineData("//server.invalid/share/a.xml")]
    [InlineData(@"\\?\UNC\server.invalid\share\a.xml")]
    public void Another_machine_is_refused_without_being_asked(string path)
    {
        Assert.Equal("exportTargetNotLocal", Res.Str(ExportTarget.AixmlRefusal(path)!, "errorKind"));
        Assert.Equal("exportTargetNotLocal", Res.Str(ExportTarget.NewFileRefusal(path, "outputPath")!, "errorKind"));
    }

    [Theory]
    [InlineData("grpc")]
    [InlineData("pylabview")]
    public async Task The_export_tool_keeps_a_file_that_is_no_export(string backend)
    {
        if (backend == "pylabview" && AixmlComposer.Locate(out _) is null) return;
        FakeGrpcBackend.Use();
        await using var server = await LvaiTestServer.StartAsync();
        var kept = Write("settings.xml", "<settings/>");

        var answer = await new AixmlTools(server.Connection).ConvertViToAixmlAsync(
            Path.Combine(_dir, "No Such.vi"), kept, backend: backend);

        Assert.Equal("exportTargetNotAnExport", Res.Str(answer, "errorKind"));
        Assert.Equal("<settings/>", File.ReadAllText(kept));
        Assert.Equal(0, server.Service.CountOf("ConvertVIToAIXML"));
    }

    [Fact]
    public async Task The_schema_dump_keeps_an_existing_file()
    {
        await using var server = await LvaiTestServer.StartAsync();
        var kept = Write("notes.txt", "mine");

        var answer = await new StatusTools(server.Connection).DumpSchemaAsync("summary", kept);

        Assert.Equal("outputExists", Res.Str(answer, "errorKind"));
        Assert.Equal("mine", File.ReadAllText(kept));
    }
}
