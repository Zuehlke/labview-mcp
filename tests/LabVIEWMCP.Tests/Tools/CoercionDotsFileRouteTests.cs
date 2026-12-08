using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_coercion_dots reads the FILE by default (2026-12-05). The dot is the bit LabVIEW saves on a
/// call's term - objFlags 0x40000, dsw 1024/2048 on its dco - and the composer writes it as LabVIEW
/// does. MEASURED that day on LabVIEW 2026: an int32 constant into a subVI's double and variant
/// inputs, a plain cluster constant into a typedef input and a bound one - the file route and
/// LabVIEW's sweep answered the same terminals, slots and dots, on a VI LabVIEW had saved and on one
/// only the composer wrote. A callee changed after its caller was saved stepped aside to LabVIEW,
/// which no longer drew the dot the file still held.
/// </summary>
public sealed class CoercionDotsFileRouteTests
{
    private const string Callee = """
        <VI _name="Sub2.vi" description="Coercion probe callee.">
          <Control _name="x" type="double" uid="4201" uid_parent="root" value="0" conIdx="0" connection="recommended" outputs="value:4201.value" />
          <Control _name="v" type="variant" uid="4202" uid_parent="root" value="" conIdx="1" connection="recommended" outputs="value:4202.value" />
          <Control _name="error in" type="cluster{bool.status,int32.code,string.source}" uid="4203" uid_parent="root" value="[false,0,]" conIdx="8" connection="required" outputs="value:4203.value" />
          <Indicator _name="y" type="double" uid="4204" uid_parent="root" value="0" conIdx="3" connection="recommended" inputs="value:4201.value" />
          <Indicator _name="error out" type="cluster{bool.status,int32.code,string.source}" uid="4205" uid_parent="root" value="[false,0,]" conIdx="11" connection="recommended" inputs="value:4203.value" />
        </VI>
        """;

    private const string Caller = """
        <VI _name="Caller2.vi" description="Coercion probe caller.">
          <Constant _name="x" type="int32" uid="4201" uid_parent="root" value="3" outputs="value:4201.value" />
          <Constant _name="v" type="int32" uid="4202" uid_parent="root" value="4" outputs="value:4202.value" />
          <Constant _name="d" type="double" uid="4209" uid_parent="root" value="1" outputs="value:4209.value" />
          <Control _name="error in" type="cluster{bool.status,int32.code,string.source}" uid="4203" uid_parent="root" value="[false,0,]" conIdx="8" connection="required" outputs="value:4203.value" />
          <Call _name="Sub2.vi" target="Sub2.vi" uid="4204" uid_parent="root" inputs="x:4201.value,v:4202.value,error in:4203.value" outputs="y:4204.y,error out:4204.err" />
          <Call _name="Sub2.vi" target="Sub2.vi" uid="4210" uid_parent="root" inputs="x:4209.value,error in:4203.value" outputs="" />
          <Indicator _name="y" type="double" uid="4205" uid_parent="root" value="0" conIdx="3" connection="recommended" inputs="value:4204.y" />
          <Indicator _name="error out" type="cluster{bool.status,int32.code,string.source}" uid="4207" uid_parent="root" value="[false,0,]" conIdx="11" connection="recommended" inputs="value:4204.err" />
        </VI>
        """;

    private static async Task Compose(AixmlComposer.Setup setup, string dir, string name, string aixml)
    {
        var xml = Path.Combine(dir, name + ".xml");
        await File.WriteAllTextAsync(xml, aixml);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, Path.Combine(dir, name + ".vi")], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
    }

    private static async Task<JsonObject> ReadDots(AixmlComposer.Setup setup, string dir)
    {
        var json = Path.Combine(dir, "dots.json");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
            [Path.Combine(dir, "Caller2.vi"), Path.Combine(dir, "out.xml"), "--coercion-dots", json], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return (JsonObject)JsonNode.Parse(await File.ReadAllTextAsync(json))!;
    }

    /// <summary>The composer writes the dot LabVIEW draws - a number into another representation and
    /// anything into a variant (it wrote neither until 2026-12-05) - and the reader reads it back
    /// with what feeds the terminal. The second call, a double into the double, carries no dot.</summary>
    [Fact]
    public async Task The_composer_writes_the_dots_and_the_reader_finds_them_with_their_source()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var dir = Directory.CreateTempSubdirectory("dotsf").FullName;
        try
        {
            await Compose(setup, dir, "Sub2", Callee);
            await Compose(setup, dir, "Caller2", Caller);
            var dots = await ReadDots(setup, dir);
            Assert.Null(TypedefTools.DotsFileUnfit(dots));

            var answer = JsonNode.Parse(TypedefTools.DescribeFileDots(dots, Path.Combine(dir, "Caller2.vi"), null))!;
            Assert.Equal("file", (string?)answer["route"]);
            Assert.Equal(2, (int)answer["subViCalls"]!);
            Assert.Equal(1, (int)answer["coerced"]!);
            Assert.Equal(1, (int)answer["coercedIntoVariant"]!);
            var first = answer["calls"]!.AsArray().Single(c => (string?)c!["uid"] == "4204")!["terminals"]!.AsArray();
            var x = first.Single(t => (string?)t!["terminal"] == "x")!;
            Assert.True((bool)x["coercionDot"]!);
            Assert.Equal(0, (int)x["paneSlot"]!);
            Assert.Equal("Constant", (string?)x["source"]!["kind"]);
            Assert.Equal("lvai_bind_typedef_constants", (string?)x["repair"]);
            var v = first.Single(t => (string?)t!["terminal"] == "v")!;
            Assert.True((bool)v["intoVariant"]!);
            Assert.Null(v["repair"]);
            var second = answer["calls"]!.AsArray().Single(c => (string?)c!["uid"] == "4210")!;
            Assert.Equal(0, (int)second["coerced"]!);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>
    /// A callee terminal BOUND to a typedef after its caller was saved makes the file unfit too,
    /// though the type underneath is the same. Fixtures/stub-typedef holds the artefacts of the
    /// contract-stub measurement of 2026-12-07: `SP Caller.vi` saved against a stub whose `factor`
    /// was a plain double, `SP Scale.vi` regenerated over it with `factor` bound to `Gain.ctl`.
    /// LabVIEW then drew a coercion dot on `factor` that the caller's file did not hold, and the
    /// file route answered `clean` - the pane check compared only `double` with `double`.
    /// </summary>
    [Fact]
    public async Task A_callee_terminal_bound_to_a_typedef_since_the_save_makes_the_file_unfit()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var source = RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "stub-typedef");
        var dir = Directory.CreateTempSubdirectory("dotst").FullName;
        try
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(dir, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            // the reader skips a callee written before its caller (a checkout's times say nothing):
            // the callee was regenerated AFTER the caller's save, as in the measurement
            File.SetLastWriteTimeUtc(Path.Combine(dir, "Main", "SP Caller.vi"), DateTime.UtcNow.AddMinutes(-2));
            File.SetLastWriteTimeUtc(Path.Combine(dir, "Sub", "SP Scale.vi"), DateTime.UtcNow.AddMinutes(-1));
            var json = Path.Combine(dir, "dots.json");
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
                [Path.Combine(dir, "Main", "SP Caller.vi"), Path.Combine(dir, "out.xml"), "--coercion-dots", json], 120, default);
            Assert.True(run.ExitCode == 0, run.StdErr);

            var unfit = TypedefTools.DotsFileUnfit((JsonObject)JsonNode.Parse(await File.ReadAllTextAsync(json))!);
            Assert.NotNull(unfit);
            Assert.Contains("SP Scale.vi", unfit);
            Assert.Contains("Gain.ctl", unfit);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>A callee whose pane changed after its caller was saved makes the file unfit: LabVIEW
    /// loads the caller against the callee as it is now.</summary>
    [Fact]
    public async Task A_callee_changed_since_the_save_makes_the_file_unfit()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var dir = Directory.CreateTempSubdirectory("dotsu").FullName;
        try
        {
            await Compose(setup, dir, "Sub2", Callee);
            await Compose(setup, dir, "Caller2", Caller);
            await Compose(setup, dir, "Sub2", Callee.Replace("_name=\"x\" type=\"double\"", "_name=\"x\" type=\"int32\""));
            File.SetLastWriteTimeUtc(Path.Combine(dir, "Sub2.vi"), DateTime.UtcNow.AddMinutes(1));
            var unfit = TypedefTools.DotsFileUnfit(await ReadDots(setup, dir));
            Assert.NotNull(unfit);
            Assert.Contains("Sub2.vi", unfit);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_control_source_names_the_pane_repair_and_a_filter_matches_bare_names()
    {
        var dots = (JsonObject)JsonNode.Parse("""
            {"calls": [
              {"uid": "5", "subVi": "Channel.lvclass:Write.vi", "terminals": [
                {"terminal": "cfg", "paneSlot": 0, "output": false, "coercionDot": true,
                 "source": {"kind": "Control", "name": "cfg"}},
                {"terminal": "out", "paneSlot": 3, "output": true, "coercionDot": false}]},
              {"uid": "6", "subVi": "Other.vi", "terminals": []}]}
            """)!;
        var answer = JsonNode.Parse(TypedefTools.DescribeFileDots(dots, @"C:\P\A.vi", "Write.vi"))!;
        Assert.Equal(1, (int)answer["subViCalls"]!);
        Assert.False((bool)answer["clean"]!);
        Assert.Equal("lvai_bind_pane_typedef", (string?)answer["calls"]![0]!["terminals"]![0]!["repair"]);
        Assert.NotNull(answer["repairs"]);

        var none = JsonNode.Parse(TypedefTools.DescribeFileDots(dots, @"C:\P\A.vi", "Nope.vi"))!;
        Assert.Equal("subViNotOnDiagram", (string?)none["errorKind"]);
    }

    /// <summary>A diagram with no call is no clean bill of health, on this route either.</summary>
    [Fact]
    public void No_call_is_not_clean()
    {
        var answer = JsonNode.Parse(TypedefTools.DescribeFileDots(new JsonObject { ["calls"] = new JsonArray() }, @"C:\P\A.vi", null))!;
        Assert.True((bool)answer["ok"]!);
        Assert.False((bool)answer["clean"]!);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(" Auto ", false)]
    [InlineData("labview", false)]
    [InlineData("FILE", true)]
    public void The_route_argument_names_one_of_three_routes(string? route, bool fileOnly)
    {
        Assert.Equal(fileOnly, TypedefTools.DotsRoute(route, out var refusal));
        Assert.Null(refusal);
        Assert.Null(TypedefTools.DotsRoute("files", out refusal));
        Assert.Contains("badArguments", refusal);
    }
}
