// ViDescriptionFileRouteTests.cs - lvai_set_vi_descriptions route "file": the description written
// into a real VI's STRG resource with no LabVIEW, the version and icon kept, and a VI LabVIEW holds
// in memory left alone. SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Infra;
using LabVIEWMcp.Tests.Support;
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

        var answer = JsonNode.Parse(await new ViDescriptionTools()
            .SetViDescriptionsAsync(Entries(vi, text)))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal("Größe in °C – first line\r\nSecond line, with comma: and colon.", ViFile.Description(vi));
        Assert.Equal(iconBefore, ViFile.IconHash(vi));
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
    }

    /// <summary>ATM run 45: a typedef's description had no tool, and the audit asked for one.</summary>
    [Fact]
    public async Task A_typedef_takes_a_description_and_stays_a_typedef()
    {
        if (PyLabview.Locate() is null || StatusTools.ScriptsDirectory() is null) return;
        var ctl = Copy("Drink Type.ctl");
        var version = SaveVersions.Of(ctl);
        var answer = JsonNode.Parse(await new ViDescriptionTools().SetViDescriptionsAsync(Entries(ctl, "What is poured.")))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("What is poured.", ViFile.Description(ctl));
        Assert.Equal(version, SaveVersions.Of(ctl));
        var kind = JsonNode.Parse(await new PyLabviewTools().ExtractAsync(ctl, Path.Combine(_dir, "x"), annotate: false, 60, default))!;
        Assert.Contains("Type=\"LVCC\"", File.ReadAllText(kind["mainXml"]!.GetValue<string>()));

        var refused = await new ViDescriptionTools().SetViDescriptionsAsync(Entries(ctl, "x"), route: "labview");
        Assert.Contains("badArguments", refused);
    }

    /// <summary>ATM run 43: a test agent wrote its VIs under the folder, and the call answered ok false.</summary>
    [Fact]
    public async Task Another_agents_files_beside_the_VI_are_reported_and_are_no_failure()
    {
        if (PyLabview.Locate() is null || StatusTools.ScriptsDirectory() is null) return;
        var vi = Copy("Get Cost.vi");
        var writing = new ViDescriptionTools().SetViDescriptionsAsync(Entries(vi, "Reads the cost."));
        for (var i = 0; !writing.IsCompleted; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(_dir, "Test Other.vi"), new string('x', i % 50 + 1));
            await Task.Delay(20);
        }
        var answer = JsonNode.Parse(await writing)!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("Test Other.vi", Path.GetFileName(Assert.Single(answer["otherFilesChanged"]!.AsArray())!.GetValue<string>()));
        Assert.Equal("Reads the cost.", ViFile.Description(vi));
    }

    /// <summary>
    /// A VI that never had a description carries NO STRG block. The cold ATM build of 2026-12-06
    /// set the grafted CLD template's description and got `writeFailed`, "NO STRG: the bundle has
    /// no description section 0"; the script now creates the block where LabVIEW's save puts it.
    /// Pry.vi is such a VI as LabVIEW saved it (no STRG in its block map).
    /// </summary>
    [Fact]
    public async Task A_VI_without_a_description_block_gets_one()
    {
        if (PyLabview.Locate() is null || StatusTools.ScriptsDirectory() is null) return;
        var vi = Path.Combine(_dir, "Pry.vi");
        File.Copy(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "basic-interfaces",
                               "Lever", "Pry.vi"), vi);
        Assert.DoesNotContain("STRG", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(vi)));
        var version = SaveVersions.Of(vi);
        var iconBefore = ViFile.IconHash(vi);

        var answer = JsonNode.Parse(await new ViDescriptionTools()
            .SetViDescriptionsAsync(Entries(vi, "Pries with the lever.\nSecond line.")))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("Pries with the lever.\r\nSecond line.", ViFile.Description(vi));
        Assert.Equal(iconBefore, ViFile.IconHash(vi));
        Assert.Equal(version, SaveVersions.Of(vi));
    }

    /// <summary>
    /// Issue #196: a description WITH a line break is extracted as &lt;Chunk&gt; children, which the
    /// rebuild reads in place of the element's text. The second write set the text beside the old
    /// chunks, and the file kept the two old lines (`verified: false`). Two writes into one file.
    /// </summary>
    [Fact]
    public async Task A_description_with_a_line_break_can_be_replaced()
    {
        if (PyLabview.Locate() is null || StatusTools.ScriptsDirectory() is null) return;
        var vi = Copy("Get Cost.vi");
        var tools = new ViDescriptionTools();

        var first = JsonNode.Parse(await tools.SetViDescriptionsAsync(Entries(vi, "First line.\nSecond line.")))!;
        Assert.True(first["ok"]!.GetValue<bool>(), first.ToJsonString());
        Assert.Equal("First line.\r\nSecond line.", ViFile.Description(vi));

        var second = JsonNode.Parse(await tools.SetViDescriptionsAsync(Entries(vi, "Replaced text.")))!;
        Assert.True(second["ok"]!.GetValue<bool>(), second.ToJsonString());
        Assert.Equal("Replaced text.", ViFile.Description(vi));

        var third = JsonNode.Parse(await tools.SetViDescriptionsAsync(Entries(vi, "Again\ntwo lines.")))!;
        Assert.True(third["ok"]!.GetValue<bool>(), third.ToJsonString());
        Assert.Equal("Again\r\ntwo lines.", ViFile.Description(vi));
    }

    [Fact]
    public async Task A_VI_LabVIEW_holds_in_memory_is_not_written()
    {
        if (PyLabview.Locate() is null || StatusTools.ScriptsDirectory() is null) return;
        var vi = Copy("Get Cost.vi");
        var before = File.ReadAllBytes(vi);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase) { [vi] = ("main", false) });

        var answer = JsonNode.Parse(await new ViDescriptionTools()
            .SetViDescriptionsAsync(Entries(vi, "Never written.")))!;

        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal("viInMemory", answer["results"]![0]!["errorKind"]!.GetValue<string>());
        Assert.Equal(before, File.ReadAllBytes(vi));
    }

    [Fact]
    public async Task An_unknown_route_is_refused()
    {
        var answer = JsonNode.Parse(await new ViDescriptionTools()
            .SetViDescriptionsAsync(Entries(OwnerHousekeepingTests.Fixture("Get Cost.vi"), "x"), route: "disk"))!;
        Assert.Equal("badArguments", answer["errorKind"]!.GetValue<string>());
    }
}
