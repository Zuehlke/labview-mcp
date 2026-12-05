// ViDescriptionFileRouteTests.cs - lvai_set_vi_descriptions route "file": the description written
// into a real VI's STRG resource with no LabVIEW, the version and icon kept, and a VI LabVIEW holds
// in memory left alone. SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Infra;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class ViDescriptionFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "descfile-" + Guid.NewGuid().ToString("n")[..8]);

    public ViDescriptionFileRouteTests()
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

    private string Copy(string fixture)
    {
        var target = Path.Combine(_dir, Path.GetFileName(fixture));
        File.Copy(OwnerHousekeepingTests.Fixture(fixture), target);
        return target;
    }

    private static string Entries(string path, string text) =>
        new JsonArray(new JsonObject { ["viPath"] = path, ["description"] = text }).ToJsonString();

    [Fact]
    public async Task The_description_is_written_into_the_file_with_its_version_and_icon_kept()
    {
        if (PyLabview.Locate() is null || StatusTools.ScriptsDirectory() is null) return;
        var vi = Copy("Get Cost.vi");
        var version = SaveVersions.Of(vi);
        Assert.NotNull(version);
        var iconBefore = ViFile.IconHash(vi);
        const string text = "Größe in °C – first line\nSecond line, with comma: and colon.";

        var answer = JsonNode.Parse(await new ViDescriptionTools(null!)
            .SetViDescriptionsAsync(Entries(vi, text)))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal("Größe in °C – first line\r\nSecond line, with comma: and colon.", ViFile.Description(vi));
        Assert.Equal(iconBefore, ViFile.IconHash(vi));
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
    }

    [Fact]
    public async Task A_VI_LabVIEW_holds_in_memory_is_not_written()
    {
        if (PyLabview.Locate() is null || StatusTools.ScriptsDirectory() is null) return;
        var vi = Copy("Get Cost.vi");
        var before = File.ReadAllBytes(vi);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase) { [vi] = ("main", false) });

        var answer = JsonNode.Parse(await new ViDescriptionTools(null!)
            .SetViDescriptionsAsync(Entries(vi, "Never written.")))!;

        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal("viInMemory", answer["results"]![0]!["errorKind"]!.GetValue<string>());
        Assert.Equal(before, File.ReadAllBytes(vi));
    }

    [Fact]
    public async Task An_unknown_route_is_refused()
    {
        var answer = JsonNode.Parse(await new ViDescriptionTools(null!)
            .SetViDescriptionsAsync(Entries(OwnerHousekeepingTests.Fixture("Get Cost.vi"), "x"), route: "disk"))!;
        Assert.Equal("badArguments", answer["errorKind"]!.GetValue<string>());
    }
}
