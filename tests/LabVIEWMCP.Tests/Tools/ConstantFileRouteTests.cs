// ConstantFileRouteTests.cs - lvai_set_constant route "file": seven constants of seven kinds
// written into a real 20.0 VI with no LabVIEW. The reference is LabVIEW's own VI Server Value write
// of the same values on the same VI (Const Probe set-by-labview.vi, 2026-12-05): every constant's
// ConstValue must be byte-identical, and the file must keep its version. SKIPS where the bundled
// interpreter is missing.
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class ConstantFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "constfile-" + Guid.NewGuid().ToString("n")[..8]);

    public ConstantFileRouteTests()
    {
        Directory.CreateDirectory(_dir);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "constants", name);

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    private string Copy()
    {
        var vi = Path.Combine(_dir, "Const Probe.vi");
        File.Copy(Fixture("Const Probe.vi"), vi);
        return vi;
    }

    /// <summary>Every bDConstDCO's ConstValue, in heap order, read through pylabview.</summary>
    private async Task<List<string>> ConstValues(string vi)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools().ExtractAsync(vi, dir, annotate: false, 120, default))!;
        var heap = File.ReadAllText(Path.Combine(dir, Path.GetFileNameWithoutExtension(answer["mainXml"]!.GetValue<string>()) + "_BDHb.xml"));
        return [.. Regex.Matches(heap, @"<dco class=""bDConstDCO""[\s\S]*?<ConstValue>([0-9A-F]*)</ConstValue>")
                        .Select(m => m.Groups[1].Value)];
    }

    [Fact]
    public async Task Seven_kinds_land_as_VI_Servers_write_stores_them_and_the_version_is_kept()
    {
        if (!Ready()) return;
        var vi = Copy();
        var version = SaveVersions.Of(vi);
        var tools = new ConstantTools();
        foreach (var (label, value) in new[]
                 {
                     ("count", "12345"), ("gain", "2.25"), ("flag", "TRUE"), ("name", "longer text here"),
                     ("mode", "Auto"), ("names", "[x,y,z]"), ("rec", "[42,hello]"),
                 })
        {
            var answer = JsonNode.Parse(await tools.SetConstantAsync(vi, label, value))!;
            Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
            Assert.Equal("file", answer["route"]!.GetValue<string>());
        }

        Assert.Equal(await ConstValues(Fixture("Const Probe set-by-labview.vi")), await ConstValues(vi));
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
    }

    [Fact]
    public async Task A_string_keeps_backslashes_and_line_breaks_as_typed()
    {
        if (!Ready()) return;
        var vi = Copy();
        var answer = JsonNode.Parse(await new ConstantTools().SetConstantAsync(vi, "name", "C:\\5C dir\nnext, line"))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
    }

    [Fact]
    public async Task A_fraction_into_an_integer_is_rounded_to_even_as_LabVIEW_coerces()
    {
        if (!Ready()) return;
        var vi = Copy();
        var answer = JsonNode.Parse(await new ConstantTools().SetConstantAsync(vi, "count", "2.5"))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("2", answer["after"]!.GetValue<string>());
        Assert.Equal("2", answer["roundedTo"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_VI_LabVIEW_holds_in_memory_is_not_written()
    {
        if (!Ready()) return;
        var vi = Copy();
        var before = File.ReadAllBytes(vi);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase) { [vi] = ("main", false) });

        var answer = JsonNode.Parse(await new ConstantTools().SetConstantAsync(vi, "count", "9"))!;

        Assert.Equal("viInMemory", answer["errorKind"]!.GetValue<string>());
        Assert.Equal(before, File.ReadAllBytes(vi));
    }

    [Fact]
    public async Task An_unknown_route_is_refused()
    {
        var answer = JsonNode.Parse(await new ConstantTools().SetConstantAsync(
            Fixture("Const Probe.vi"), "count", "1", route: "disk"))!;
        Assert.Equal("badArguments", answer["errorKind"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("int32", "Digital", "2.5", "2")]
    [InlineData("int32", "Digital", "3.5", "4")]
    [InlineData("uint16{Off,On,Auto}", "Digital", "2", null)]
    [InlineData("double", "Digital", "2.5", null)]
    public void FileLiteral_rounds_only_a_fraction_into_an_integer(string type, string kind, string value, string? rounded)
    {
        var literal = ConstantTools.FileLiteral(type, kind, value, value, out var r);
        Assert.Equal(rounded, r);
        Assert.Equal(rounded ?? value, literal);
    }

    [Fact]
    public void An_exported_doubled_backslash_is_one_backslash()
    {
        Assert.Equal(@"C:\5C dir", ConstantTools.Unescape(@"C:\\5C dir", keepSeparators: false));
        Assert.Equal(@"a\b,c", ConstantTools.Unescape(@"a\\b\2Cc", keepSeparators: false));
    }

    [Fact]
    public void FileLiteral_writes_a_boolean_as_the_composer_reads_it() =>
        Assert.Equal("true", ConstantTools.FileLiteral("bool", "Boolean", "TRUE", "TRUE", out _));

    /// <summary>Most constants of an existing VI have no label: the export's uid names one (issue #330).</summary>
    [Fact]
    public async Task A_constant_is_found_by_its_uid()
    {
        if (!Ready()) return;
        var vi = Copy();
        var none = JsonNode.Parse(await new ConstantTools().SetConstantAsync(vi, "", "7", constantUid: "999999"))!;
        Assert.Equal("constantNotFound", none["errorKind"]!.GetValue<string>());
        var uid = none["detail"]!["constants"]!.AsArray().Single(c => c!["label"]!.GetValue<string>() == "count")!["uid"]!.GetValue<string>();

        var answer = JsonNode.Parse(await new ConstantTools().SetConstantAsync(vi, "", "7", constantUid: uid))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("7", answer["after"]!.GetValue<string>());
        foreach (var (label, u, route) in new[] { ("count", uid, null), ("", "", null), ("", uid, "labview") })
            Assert.Equal("badArguments", JsonNode.Parse(await new ConstantTools().SetConstantAsync(vi, label, "1", route: route, constantUid: u))!["errorKind"]!.GetValue<string>());
    }
}
