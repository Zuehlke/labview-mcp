// GenerateVisRequestTests.cs - an entry of lvai_generate_vis: `icon` is taken, an unknown key or a
// value of the wrong kind is refused by name (2026-12-24: an "icon" was dropped in silence).
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

public sealed class GenerateVisRequestTests
{
    [Fact]
    public void The_four_keys_are_read()
    {
        var r = Assert.Single(BulkTools.GenerationRequest.ParseAll(
            """[{"aixml":"C:\\t\\a.xml","vi":"C:\\t\\a.vi","panePattern":"4815","icon":"READ|CFG"}]"""));
        Assert.Equal((4815, "READ|CFG"), (r.PanePattern, r.Icon));
    }

    [Theory]
    [InlineData("""{"aixml":"C:\\a.xml","vi":"C:\\a.vi","icons":"A"}""", "icons")]
    [InlineData("""{"aixml":"C:\\a.xml","vi":"C:\\a.vi","openVI":true}""", "openVI")]
    [InlineData("""{"aixml":"C:\\a.xml","vi":"C:\\a.vi","icon":["A","B"]}""", "icon")]
    [InlineData("""{"aixml":"C:\\a.xml","vi":"C:\\a.vi","panePattern":"class"}""", "panePattern")]
    public void Anything_else_is_refused_by_name(string entry, string named) =>
        Assert.Contains(named, Assert.Throws<ArgumentException>(
            () => BulkTools.GenerationRequest.ParseAll($"[{entry}]")).Message);
}
