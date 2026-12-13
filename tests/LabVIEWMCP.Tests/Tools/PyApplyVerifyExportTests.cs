using System.Text.Json.Nodes;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>Exercises the verification export through the fake LVAI service, with no LabVIEW.</summary>
public sealed class PyApplyVerifyExportTests : IDisposable
{
    private readonly List<string> _exports = [];

    public PyApplyVerifyExportTests() => FakeGrpcBackend.Use();

    [Fact]
    public async Task ASecondViOfTheSameNameCannotReuseTheFirstVisTargets()
    {
        await using var server = await LvaiTestServer.StartAsync();
        var name = $"Caller-{Guid.NewGuid():N}.vi";
        const string xml = """
            <VI>
              <!-- <Call target="Comment.vi"/> -->
              <Call target="Z.vi"/><Call target="A.vi"/><Call target="Z.vi"/>
            </VI>
            <?lvmcp pane="4815"?>
            """;
        server.Service.XmlFileContent = xml;

        var first = await ExportAsync(server, server.TempPath(name));
        Assert.True(first["ran"]!.GetValue<bool>());
        Assert.Equal(["A.vi", "Z.vi"], first["callTargets"]!.AsArray()
            .Select(target => target!.GetValue<string>()));
        var firstPath = ExportedTo(server);
        // a verified export leaves no folder behind
        Assert.Null(first["exportPath"]);
        Assert.False(Directory.Exists(Path.GetDirectoryName(firstPath)));

        server.Service.XmlFileContent = null;
        server.Service.ErrorCode = 7;

        var second = await ExportAsync(server, server.TempPath(name));
        var secondPath = ExportedTo(server);
        Assert.NotEqual(firstPath, secondPath);
        Assert.False(second["ran"]!.GetValue<bool>());
        Assert.Equal(7, second["errorCode"]!.GetValue<int>());
        Assert.Empty(second["callTargets"]!.AsArray());
        // nothing was written, so nothing is kept to inspect
        Assert.Null(second["exportPath"]);
        Assert.False(Directory.Exists(Path.GetDirectoryName(secondPath)));
    }

    /// <summary>Kept exports of failed checks go after a day; younger ones stay.</summary>
    [Fact]
    public void OldKeptExportsAreSwept()
    {
        var root = Path.Combine(Path.GetTempPath(), "verify-sweep-" + Guid.NewGuid().ToString("N")[..8]);
        var old = Directory.CreateDirectory(Path.Combine(root, "old")).FullName;
        var young = Directory.CreateDirectory(Path.Combine(root, "young")).FullName;
        File.WriteAllText(Path.Combine(old, "x-verify.xml"), "<VI/>");
        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
        try
        {
            BulkTools.SweepVerifyFolders(root, TimeSpan.FromDays(1));
            Assert.False(Directory.Exists(old));
            Assert.True(Directory.Exists(young));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string ExportedTo(LvaiTestServer server) =>
        server.Service.Last<LabVIEWMcp.Lvai.ConvertVIToAIXMLRequest>("ConvertVIToAIXML").AiXMLFilePath;

    [Theory]
    [InlineData(0, null)]
    [InlineData(0, "")]
    [InlineData(0, "<VI><Call target=\"Truncated.vi\"/>")]
    [InlineData(0, "<Other><Call target=\"Wrong Root.vi\"/></Other>")]
    [InlineData(7, "<VI><Call target=\"Partial.vi\"/>")]
    public async Task MissingEmptyOrFailedExportsDoNotVerifyCallTargets(int code, string? content)
    {
        await using var server = await LvaiTestServer.StartAsync();
        server.Service.ErrorCode = code;
        server.Service.XmlFileContent = content;

        var step = await ExportAsync(server, server.TempPath($"Caller-{Guid.NewGuid():N}.vi"));

        Assert.False(step["ran"]!.GetValue<bool>());
        Assert.Equal(code, step["errorCode"]!.GetValue<int>());
        Assert.Empty(step["callTargets"]!.AsArray());
        if (content is not null)
            Assert.Equal(content, await File.ReadAllTextAsync(step["exportPath"]!.GetValue<string>()));
    }

    [Fact]
    public async Task AnExportThatDisappearsBeforeItIsReadDoesNotVerifyCallTargets()
    {
        await using var server = await LvaiTestServer.StartAsync();
        server.Service.XmlFileContent = """<VI><Call target="Fresh.vi"/></VI>""";

        var step = await ExportAsync(server, server.TempPath("Caller.vi"), openRead: path =>
        {
            Assert.True(File.Exists(path));
            File.Delete(path);
            return File.OpenRead(path);
        });

        Assert.False(step["ran"]!.GetValue<bool>());
        Assert.Equal(0, step["errorCode"]!.GetValue<int>());
        Assert.Empty(step["callTargets"]!.AsArray());
        // the file is gone, so nothing is kept; the note still names where it was
        Assert.Null(step["exportPath"]);
        Assert.Contains(ExportedTo(server), step["note"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
    }

    private async Task<JsonObject> ExportAsync(LvaiTestServer server, string viPath,
                                               Func<string, Stream>? openRead = null)
    {
        var step = await new BulkTools(server.Connection).VerifyExportAsync(
            viPath, timeoutSeconds: 10, openRead: openRead);
        if (step["exportPath"]?.GetValue<string>() is { } kept) _exports.Add(kept);
        return step;
    }

    public void Dispose()
    {
        var verificationRoot = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "verify");
        foreach (var export in _exports.Distinct())
        {
            var directory = Path.GetDirectoryName(export)!;
            File.Delete(export);
            if (Path.GetDirectoryName(directory) == verificationRoot)
                Directory.Delete(directory);
        }
    }
}
