// RepresentationFileRouteTests.cs - lvai_set_representation's FILE route (2026-12-06): a numeric's
// representation written into the VI with no LabVIEW. The reference is LabVIEW's own VI Server
// write of the same edit on the same VI (Fixtures/representation, saved by LabVIEW 2026 that day):
// main catalogue, front-panel heap and diagram heap must be identical but for what LabVIEW
// randomises or hashes (Signature, Guid, Field50Hash/Field78Hash) and the section name. SKIPS where
// the bundled interpreter is missing.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class RepresentationFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "repfile-" + Guid.NewGuid().ToString("n")[..8]);

    public RepresentationFileRouteTests()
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
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "representation", name);

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    private static readonly string[] Ignored = ["Signature=", "Field50Hash", "<Guid>", "Section Index=\"0\" Name=", "<!--"];

    /// <summary>The three XML files of a VI's extract, minus what LabVIEW randomises or hashes.</summary>
    private async Task<List<string>> Normalised(string vi)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(vi, dir, annotate: false, 120, default))!;
        var main = answer["mainXml"]!.GetValue<string>();
        var stem = Path.Combine(dir, Path.GetFileNameWithoutExtension(main));
        var name = Path.GetFileNameWithoutExtension(main);   // sidecar files are named after the VI
        return [.. new[] { main, stem + "_FPHb.xml", stem + "_BDHb.xml" }
            .SelectMany(File.ReadAllLines)
            .Where(l => !Ignored.Any(l.Contains))
            .Select(l => l.Replace(name + "_", "VI_"))];
    }

    private string Copy(string fixture, string name)
    {
        var vi = Path.Combine(_dir, name);
        File.Copy(Fixture(fixture), vi);
        if (!File.Exists(Path.Combine(_dir, "Sub2.vi"))) File.Copy(Fixture("Sub2.vi"), Path.Combine(_dir, "Sub2.vi"));
        return vi;
    }

    /// <summary>
    /// Four of the 16 edits measured byte for byte that day: a control into a U16 indicator (dot
    /// set), a constant made DBL (format, colour, value, dot), an indicator matched to its source
    /// (dot cleared, the pane's in-place hint as LabVIEW's load computed it), and a subVI caller's
    /// indicator whose type it SHARED with the callee's terminal - LabVIEW splits the type and
    /// renumbers the table, and the BDPW salt follows.
    /// </summary>
    [Theory]
    [InlineData("Rep Base.vi", """{"a":"I32"}""", null, "Rep A.vi")]
    [InlineData("Rep Base.vi", null, """{"k":"DBL"}""", "Rep KD.vi")]
    [InlineData("Rep A.vi", """{"r":"I32"}""", null, "Rep AR.vi")]
    [InlineData("Caller Base.vi", """{"y":"I32"}""", null, "Caller Y.vi")]
    public async Task The_file_route_writes_what_LabVIEWs_own_write_saves(string from, string? controls, string? constants,
                                                                          string labview)
    {
        if (!Ready()) return;
        var vi = Copy(from, "Edited.vi");
        var version = SaveVersions.Of(vi);
        var answer = JsonNode.Parse(await new InPlaceEditTools(null!).SetRepresentationAsync(
            vi, controls, constants))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
        Assert.Equal(await Normalised(Fixture(labview)), await Normalised(vi));
    }

    /// <summary>A control feeding Add: LabVIEW derives Add's output type from it, so the file route
    /// refuses by name and leaves the file as it was.</summary>
    [Fact]
    public async Task A_wire_into_a_primitive_is_refused_on_the_file_route_and_nothing_is_written()
    {
        if (!Ready()) return;
        var vi = Copy("Rep Base.vi", "Edited.vi");
        var before = await File.ReadAllBytesAsync(vi);
        var answer = JsonNode.Parse(await new InPlaceEditTools(null!).SetRepresentationAsync(
            vi, """{"p":"DBL"}""", route: "file"))!;
        Assert.Equal("fileRouteRefused", answer["errorKind"]!.GetValue<string>());
        Assert.Contains("typePropagates", answer.ToJsonString());
        Assert.Equal(before, await File.ReadAllBytesAsync(vi));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(" Auto ", false)]
    [InlineData("labview", false)]
    [InlineData("FILE", true)]
    public void The_route_argument_names_one_of_three_routes(string? route, bool fileOnly)
    {
        Assert.Equal(fileOnly, InPlaceEditTools.RepresentationRoute(route, out var refusal));
        Assert.Null(refusal);
        Assert.Null(InPlaceEditTools.RepresentationRoute("files", out refusal));
        Assert.Contains("badArguments", refusal);
        Assert.True(InPlaceEditTools.LabViewOnly(" LabVIEW "));
    }

    [Fact]
    public void What_the_file_route_never_takes_is_named_before_anything_is_read()
    {
        var i32 = new RepresentationRequest("x", NumericRepresentation.Parse("I32")!);
        var ext = new RepresentationRequest("y", NumericRepresentation.Parse("EXT")!);
        Assert.Equal("typedefFile", InPlaceEditTools.RepresentationFileUnfit(@"C:\p\T.ctl", true, [i32], [])!.Value.Kind);
        Assert.Equal("fileKind", InPlaceEditTools.RepresentationFileUnfit(@"C:\p\M.vim", false, [i32], [])!.Value.Kind);
        Assert.Equal("representationNotSupported",
                     InPlaceEditTools.RepresentationFileUnfit(@"C:\p\A.vi", false, [], [ext])!.Value.Kind);
        Assert.Null(InPlaceEditTools.RepresentationFileUnfit(@"C:\p\A.vi", false, [i32], [i32]));
    }

    [Fact]
    public void The_scripts_refusal_line_becomes_a_kind_and_a_detail()
    {
        var (answer, kind, detail) = InPlaceEditTools.ScriptRefusal(
            "a warning\nCANNOT SET (typePropagates): the wire feeds a prim\n");
        Assert.Null(answer);
        Assert.Equal("typePropagates", kind);
        Assert.Equal("the wire feeds a prim", detail);
        Assert.Equal("scriptFailed", InPlaceEditTools.ScriptRefusal("Traceback ...").Kind);
    }
}
