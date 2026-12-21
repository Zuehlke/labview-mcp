using System.Text.Json.Nodes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>Exercises the verification export with the reader answered by the test (PyLabviewStandIn).</summary>
public sealed class PyApplyVerifyExportTests : IDisposable
{
    private readonly List<string> _exports = [];
    private readonly TempTree _dir = new("lvai-verify-export");
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    [Fact]
    public async Task ASecondViOfTheSameNameCannotReuseTheFirstVisTargets()
    {
        var name = $"Caller-{Guid.NewGuid():N}.vi";
        const string xml = """
            <VI>
              <!-- <Call target="Comment.vi"/> -->
              <Call target="Z.vi"/><Call target="A.vi"/><Call target="Z.vi"/>
            </VI>
            <?lvmcp pane="4815"?>
            """;
        _lv.ReadXml = xml;

        var first = await ExportAsync(_dir.PathOf(name));
        Assert.True(first["ran"]!.GetValue<bool>());
        Assert.Equal(["A.vi", "Z.vi"], first["callTargets"]!.AsArray()
            .Select(target => target!.GetValue<string>()));
        var firstPath = ExportedTo();
        // a verified export leaves no folder behind
        Assert.Null(first["exportPath"]);
        Assert.False(Directory.Exists(Path.GetDirectoryName(firstPath)));

        _lv.ReadXml = null;

        var second = await ExportAsync(_dir.PathOf(name));
        var secondPath = ExportedTo();
        Assert.NotEqual(firstPath, secondPath);
        Assert.False(second["ran"]!.GetValue<bool>());
        Assert.NotEqual(0, second["errorCode"]!.GetValue<int>());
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

    private string ExportedTo() => _lv.ReadTargets[^1];

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, "")]
    [InlineData(false, "<VI><Call target=\"Truncated.vi\"/>")]
    [InlineData(false, "<Other><Call target=\"Wrong Root.vi\"/></Other>")]
    [InlineData(true, "<VI><Call target=\"Partial.vi\"/>")]
    public async Task MissingEmptyOrFailedExportsDoNotVerifyCallTargets(bool failed, string? content)
    {
        _lv.OnRead = (_, target) =>
        {
            if (content is not null) File.WriteAllText(target, content);
            return failed ? PyLabviewStandIn.Failed() : PyLabviewStandIn.Written();
        };

        var step = await ExportAsync(_dir.PathOf($"Caller-{Guid.NewGuid():N}.vi"));

        Assert.False(step["ran"]!.GetValue<bool>());
        Assert.Equal(failed, step["errorCode"]!.GetValue<int>() != 0);
        Assert.Empty(step["callTargets"]!.AsArray());
        if (content is not null)
            Assert.Equal(content, await File.ReadAllTextAsync(step["exportPath"]!.GetValue<string>()));
    }

    [Fact]
    public async Task AnExportThatDisappearsBeforeItIsReadDoesNotVerifyCallTargets()
    {
        _lv.ReadXml = """<VI><Call target="Fresh.vi"/></VI>""";

        var step = await ExportAsync(_dir.PathOf("Caller.vi"), openRead: path =>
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
        Assert.Contains(ExportedTo(), step["note"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
    }

    private async Task<JsonObject> ExportAsync(string viPath, Func<string, Stream>? openRead = null)
    {
        var step = await new BulkTools(PyLabviewStandIn.NoService()).VerifyExportAsync(
            viPath, timeoutSeconds: 10, openRead: openRead);
        if (step["exportPath"]?.GetValue<string>() is { } kept) _exports.Add(kept);
        return step;
    }

    public void Dispose()
    {
        _dir.Dispose();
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
