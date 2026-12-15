// CtlKindFileRouteTests.cs - lvai_set_ctl_kind (2026-12-14): a .ctl changed between Control, Type
// Def and Strict Type Def in the file, with no LabVIEW. The reference is LabVIEW 2026's OWN kind
// change of the same files that day (VI Server Control VI Type, then Save.Instrument in place):
// Fixtures/typedef-file holds the Type Defs, Fixtures/ctl-kind LabVIEW's Control and Strict saves
// of them, and of a library member (docs/typedef-disconnect.md §15). Compared: the two kind flags
// and the whole type table, flat order included; a Strict stamp is LabVIEW's time of the change,
// so only its being a time is compared. Not compared: what every save rewrites (signature, hashes,
// history). SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class CtlKindFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ctlkind-" + Guid.NewGuid().ToString("n")[..8]);
    private Dictionary<string, (string, bool)> _held = new(StringComparer.OrdinalIgnoreCase);

    public CtlKindFileRouteTests()
    {
        Directory.CreateDirectory(_dir);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(_held);
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Fixtures(params string[] parts) =>
        Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", .. parts]);

    /// <summary>Where LabVIEW's save of a kind lies: the Type Defs are lvai_create_typedef's fixtures.</summary>
    private static string Saved(string kind, string name, bool library = false) =>
        library ? Fixtures("ctl-kind", "library", kind, name)
        : kind == "typedef" ? Fixtures("typedef-file", name) : Fixtures("ctl-kind", kind, name);

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    private string Copy(string source)
    {
        var folder = Path.Combine(_dir, Guid.NewGuid().ToString("n")[..6]);
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Path.GetFileName(source));
        File.Copy(source, target);
        return target;
    }

    /// <summary>The kind flags and the whole type table, a Strict stamp reduced to "a time".</summary>
    private async Task<List<string>> KindFacts(string ctl)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(ctl, dir, annotate: false, 120, default))!;
        var main = XElement.Load(answer["mainXml"]!.GetValue<string>());
        var execution = main.Element("LVSR")!.Element("Section")!.Element("Execution")!;
        var vctp = new XElement(main.Element("VCTP")!.Element("Section")!);
        foreach (var t in vctp.Descendants("TypeDesc"))
            if (t.Attribute("Flag1") is { } f && f.Value != "0x0")
                f.Value = IsRecentLabviewTime(f.Value) ? "a time" : "not a time: " + f.Value;
        return
        [
            $"TypeDefVI={(string?)execution.Attribute("TypeDefVI")} StrictTypeDefVI={(string?)execution.Attribute("StrictTypeDefVI")}",
            .. vctp.Elements().Select(e => e.ToString(SaveOptions.DisableFormatting)),
        ];
    }

    /// <summary>Seconds since 1904 UTC within the years a fixture or a test run can carry.</summary>
    private static bool IsRecentLabviewTime(string hex)
    {
        var seconds = Convert.ToUInt32(hex, 16);
        var when = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds);
        return when.Year >= 2026 && when <= DateTime.UtcNow.AddDays(1);
    }

    private static async Task<JsonObject> SetKind(string ctl, string kind) =>
        JsonNode.Parse(await new CtlKindTools(null!).SetCtlKindAsync(ctl, kind))!.AsObject();

    /// <summary>Every direction, on each of LabVIEW's saves: the file LabVIEW's own change wrote.</summary>
    [Theory]
    [InlineData("Gain.ctl", "typedef", "control")]
    [InlineData("Gain.ctl", "typedef", "strict")]
    [InlineData("Gain.ctl", "control", "typedef")]
    [InlineData("Gain.ctl", "control", "strict")]
    [InlineData("Gain.ctl", "strict", "typedef")]
    [InlineData("Gain.ctl", "strict", "control")]
    [InlineData("Mode.ctl", "typedef", "control")]
    [InlineData("Mode.ctl", "control", "strict")]
    [InlineData("Mode.ctl", "strict", "typedef")]
    [InlineData("Limits.ctl", "typedef", "control")]
    [InlineData("Limits.ctl", "control", "typedef")]
    [InlineData("Limits.ctl", "typedef", "strict")]
    [InlineData("Limits.ctl", "strict", "control")]
    public async Task The_file_route_writes_what_LabVIEWs_own_kind_change_writes(string name, string from, string to)
    {
        if (!Ready()) return;
        var ctl = Copy(Saved(from, name));
        var answer = await SetKind(ctl, to);
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal(from, answer["from"]!.GetValue<string>());
        Assert.True(answer["verifiedFromFile"]!.GetValue<bool>());
        Assert.Equal(await KindFacts(Saved(to, name)), await KindFacts(ctl));
    }

    /// <summary>A library member: the wrapper names the library, then the file (LIBN, outermost first).</summary>
    [Theory]
    [InlineData("typedef", "control")]
    [InlineData("control", "typedef")]
    [InlineData("typedef", "strict")]
    [InlineData("strict", "control")]
    public async Task A_library_members_wrapper_names_its_library(string from, string to)
    {
        if (!Ready()) return;
        var ctl = Copy(Saved(from, "Mode.ctl", library: true));
        var answer = await SetKind(ctl, to);
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal(await KindFacts(Saved(to, "Mode.ctl", library: true)), await KindFacts(ctl));
    }

    /// <summary>Around the circle and back: the Type Def LabVIEW saved, content for content.</summary>
    [Fact]
    public async Task A_round_trip_gives_the_original_back()
    {
        if (!Ready()) return;
        var ctl = Copy(Saved("typedef", "Limits.ctl"));
        foreach (var kind in new[] { "strict", "control", "typedef", "control", "strict", "typedef" })
            Assert.True((await SetKind(ctl, kind))["ok"]!.GetValue<bool>(), kind);
        Assert.Equal(await KindFacts(Saved("typedef", "Limits.ctl")), await KindFacts(ctl));
    }

    [Fact]
    public async Task The_same_kind_writes_nothing()
    {
        if (!Ready()) return;
        var ctl = Copy(Saved("strict", "Gain.ctl"));
        var bytes = await File.ReadAllBytesAsync(ctl);
        var answer = await SetKind(ctl, "strict");
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.False(answer["written"]!.GetValue<bool>());
        Assert.Equal(bytes, await File.ReadAllBytesAsync(ctl));
        Assert.Equal("'Gain.ctl' is a strict type def already; nothing was written.", answer["note"]!.GetValue<string>());
    }

    /// <summary>Measured 2026-12-15: a user RUN while its .ctl was a Control no longer follows the .ctl
    /// once it is a type def again - every change to or from Control says so, the rest do not.</summary>
    [Theory]
    [InlineData("typedef", "control", "One-way")]
    [InlineData("strict", "control", "One-way")]
    [InlineData("control", "typedef", "lvai_bind_pane_typedef")]
    [InlineData("control", "strict", "lvai_bind_pane_typedef")]
    [InlineData("typedef", "strict", null)]
    [InlineData("strict", "typedef", null)]
    public async Task A_change_to_or_from_Control_warns_about_users_that_ran(string from, string to, string? fragment)
    {
        if (!Ready()) return;
        var ctl = Copy(Saved(from, "Gain.ctl"));
        var answer = await SetKind(ctl, to);
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        if (fragment is null) Assert.Null(answer["usersRunWhileControl"]);
        else Assert.Contains(fragment, answer["usersRunWhileControl"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_ctl_LabVIEW_holds_is_refused_and_nothing_is_written()
    {
        if (!Ready()) return;
        var ctl = Copy(Saved("typedef", "Gain.ctl"));
        _held = new(StringComparer.OrdinalIgnoreCase) { [ctl] = ("main", false) };
        var bytes = await File.ReadAllBytesAsync(ctl);
        var answer = await SetKind(ctl, "control");
        Assert.Equal("ctlInMemory", answer["errorKind"]!.GetValue<string>());
        Assert.Equal(bytes, await File.ReadAllBytesAsync(ctl));
    }

    [Theory]
    [InlineData(@"C:\p\Gain.ctl", "typed", "badArguments")]
    [InlineData(@"C:\p\Main.vi", "control", "badArguments")]
    [InlineData(@"Gain.ctl", "control", "badArguments")]
    public async Task Arguments_are_refused_before_anything_is_read(string path, string kind, string error)
    {
        var answer = await SetKind(path, kind);
        Assert.Equal(error, answer["errorKind"]!.GetValue<string>());
    }
}
