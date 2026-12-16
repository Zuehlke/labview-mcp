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
            // an int32 into a PLAIN double is a real conversion: no typedef to bind (issue #232;
            // this test asserted the constant repair for it until 2026-12-13)
            Assert.Null(x["repair"]);
            Assert.NotNull(x["conversion"]);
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

    private static async Task<int[]> DotSlots(AixmlComposer.Setup setup, string vi, string dir)
    {
        var json = Path.Combine(dir, Path.GetFileNameWithoutExtension(vi) + ".dots.json");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
            [vi, Path.Combine(dir, "out.xml"), "--coercion-dots", json], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var dots = JsonNode.Parse(await File.ReadAllTextAsync(json))!;
        return [.. dots["calls"]!.AsArray().SelectMany(c => c!["terminals"]!.AsArray())
                    .Where(t => (bool)t!["coercionDot"]!).Select(t => (int)t!["paneSlot"]!).Order()];
    }

    private static string Ctl(string path) => path.Replace("\\", "\\5C");

    /// <summary>
    /// Issue #230: a constant composed BOUND to the typedef its callee terminal expects carries no
    /// dot - the composer marked it as if it were plain. LabVIEW's column of the issue, on the
    /// bind-typedef fixture's Sub.vi (Config in at slot 0, Gain at 5): plain 0 and 5, Config bound
    /// 5, Gain bound 0, both bound none.
    /// </summary>
    [Fact]
    public async Task A_constant_bound_to_the_callee_typedef_carries_no_dot()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var source = RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "bind-typedef");
        var dir = Directory.CreateTempSubdirectory("dots230").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "Types"));
            foreach (var f in new[] { "Sub.vi", "Caller plain LV.vi", @"Types\Config.ctl", @"Types\Gain.ctl" })
                File.Copy(Path.Combine(source, f), Path.Combine(dir, f));
            var exported = Path.Combine(dir, "plain.xml");
            var read = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
                [Path.Combine(dir, "Caller plain LV.vi"), exported], 120, default);
            Assert.True(read.ExitCode == 0, read.StdErr);
            var plain = await File.ReadAllTextAsync(exported);
            plain = plain[..(plain.IndexOf("</VI>", StringComparison.Ordinal) + 5)];
            var config = $"_name=\"Config in\" ctl=\"{Ctl(Path.Combine(dir, "Types", "Config.ctl"))}\" ";
            var gain = $"_name=\"Gain\" ctl=\"{Ctl(Path.Combine(dir, "Types", "Gain.ctl"))}\" ";

            foreach (var (name, text, slots) in new (string, string, int[])[]
                     {
                         ("Neither", plain, [0, 5]),
                         ("ConfigOnly", plain.Replace("_name=\"Config in\" ", config), [5]),
                         ("GainOnly", plain.Replace("_name=\"Gain\" ", gain), [0]),
                         ("Both", plain.Replace("_name=\"Config in\" ", config).Replace("_name=\"Gain\" ", gain), []),
                     })
            {
                await Compose(setup, dir, name, text);
                Assert.Equal(slots, await DotSlots(setup, Path.Combine(dir, name + ".vi"), dir));
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>
    /// Issue #231: the dot compares typedef IDENTITY, not only typedef-ness. A Gain.ctl constant
    /// into a Bias.ctl input is coerced, into a Gain.ctl input it is not, into a plain double it is.
    /// Fixtures/coercion-typedefs holds Gain.ctl (LabVIEW's save, from bind-typedef) and Bias.ctl,
    /// a plain DBL typedef composed by lvai_create_typedef's file route (pylv-compose-ctl.py).
    /// </summary>
    [Theory]
    [InlineData("Bias.ctl", true)]
    [InlineData("Gain.ctl", false)]
    [InlineData(null, true)]
    public async Task A_typedef_wire_into_another_typedef_or_a_plain_input_carries_a_dot(string? sinkCtl, bool dot)
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var source = RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "coercion-typedefs");
        var dir = Directory.CreateTempSubdirectory("dots231").FullName;
        try
        {
            File.Copy(Path.Combine(source, "Gain.ctl"), Path.Combine(dir, "Gain.ctl"));
            File.Copy(Path.Combine(source, "Bias.ctl"), Path.Combine(dir, "Bias.ctl"));
            const string err = "cluster{bool.status,int32.code,string.source}";
            var sink = sinkCtl is null ? "" : $" ctl=\"{Ctl(Path.Combine(dir, sinkCtl))}\"";
            await Compose(setup, dir, "Add", $"""
                <VI _name="Add.vi" description="Probe callee.">
                  <Control _name="Factor" type="double"{sink} uid="4201" uid_parent="root" value="0" conIdx="9" connection="recommended" outputs="value:4201.value" />
                  <Control _name="error in" type="{err}" uid="4203" uid_parent="root" value="[false,0,]" conIdx="8" connection="required" outputs="value:4203.value" />
                  <Indicator _name="y" type="double" uid="4204" uid_parent="root" value="0" conIdx="3" connection="recommended" inputs="value:4201.value" />
                  <Indicator _name="error out" type="{err}" uid="4205" uid_parent="root" value="[false,0,]" conIdx="0" connection="recommended" inputs="value:4203.value" />
                </VI>
                """);
            await Compose(setup, dir, "Caller", $"""
                <VI _name="Caller.vi" description="Probe caller.">
                  <Constant _name="Factor" type="double" ctl="{Ctl(Path.Combine(dir, "Gain.ctl"))}" uid="4201" uid_parent="root" value="2" outputs="value:4201.value" />
                  <Control _name="error in" type="{err}" uid="4203" uid_parent="root" value="[false,0,]" conIdx="8" connection="required" outputs="value:4203.value" />
                  <Call _name="Add.vi" target="Add.vi" uid="4210" uid_parent="root" inputs="Factor:4201.value,error in:4203.value" outputs="error out:4210.err" />
                  <Indicator _name="error out" type="{err}" uid="4207" uid_parent="root" value="[false,0,]" conIdx="0" connection="recommended" inputs="value:4210.err" />
                </VI>
                """);
            Assert.Equal(dot ? [9] : [], await DotSlots(setup, Path.Combine(dir, "Caller.vi"), dir));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>
    /// A bound constant stays bound through what passes it on: a shift register, a case tunnel and
    /// the cluster through Bundle By Name. The composer kept the binding on the first wire only and
    /// wrote a dot LabVIEW does not draw (two producer/consumer builds, 2026-12-15). Unbound, the
    /// same diagram keeps its dot.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_binding_survives_a_shift_register_a_case_tunnel_and_a_bundle(bool bound)
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var dir = Directory.CreateTempSubdirectory("dotspass").FullName;
        try
        {
            var ctl = Path.Combine(dir, "Message.ctl");
            File.Copy(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "coercion-typedefs", "Message.ctl"), ctl);
            const string err = "cluster{bool.status,int32.code,string.source}";
            const string msg = "cluster{string.Command,string.Data}";
            await Compose(setup, dir, "Use", $"""
                <VI _name="Use.vi" description="Probe callee.">
                  <Control _name="Msg" type="{msg}" ctl="{Ctl(ctl)}" uid="4201" uid_parent="root" value="[,]" conIdx="9" connection="recommended" outputs="value:4201.value" />
                  <Control _name="error in" type="{err}" uid="4203" uid_parent="root" value="[false,0,]" conIdx="8" connection="required" outputs="value:4203.value" />
                  <Indicator _name="error out" type="{err}" uid="4205" uid_parent="root" value="[false,0,]" conIdx="0" connection="recommended" inputs="value:4203.value" />
                </VI>
                """);
            await Compose(setup, dir, "Pass", $"""
                <VI _name="Pass.vi" description="Probe caller.">
                  <Constant _name="Msg" type="{msg}"{(bound ? $" ctl=\"{Ctl(ctl)}\"" : "")} uid="4201" uid_parent="root" value="[a,b]" outputs="value:4201.value" />
                  <Constant _name="N" type="int32" uid="4202" uid_parent="root" value="1" outputs="value:4202.value" />
                  <Control _name="error in" type="{err}" uid="4203" uid_parent="root" value="[false,0,]" conIdx="8" connection="required" outputs="value:4203.value" />
                  <Structure _name="For Loop" uid="4210" uid_parent="root" maxin="4202.value" maxout="" iter="">
                    <ShiftReg uid="4211" uid_parent="4210"><Left inputs="value:4201.value" outputs="value:4212.value" uid="4212" uid_parent="4211"/><Right inputs="value:4212.value" outputs="value:" uid="4213" uid_parent="4211"/></ShiftReg>
                    <ShiftReg uid="4214" uid_parent="4210"><Left inputs="value:4203.value" outputs="value:4215.value" uid="4215" uid_parent="4214"/><Right inputs="value:4236.value" outputs="value:4216.value" uid="4216" uid_parent="4214"/></ShiftReg>
                    <Structure _name="Case Structure" selectin="4215.value" uid="4220" uid_parent="4210">
                      <Tunnel _id="In1" inputs="value:4215.value" uid="4221" uid_parent="4220"/>
                      <Tunnel _id="In2" inputs="value:4212.value" uid="4222" uid_parent="4220"/>
                      <CaseFrame selector="No Error" selectout="" uid="4230" uid_parent="4220">
                        <Tunnel _id="In1" outputs="value:4231.value" uid="4231" uid_parent="4230"/>
                        <Tunnel _id="In2" outputs="value:4232.value" uid="4232" uid_parent="4230"/>
                        <Constant _name="Data" type="string" uid="4233" uid_parent="4230" value="c" outputs="value:4233.value"/>
                        <Node _name="Bundle By Name" fields="Data" inputs="input cluster:4232.value,Data:4233.value" outputs="output cluster:4234.out" uid="4234" uid_parent="4230"/>
                        <Call target="Use.vi" inputs="Msg:4234.out,error in:4231.value" outputs="error out:4235.err" uid="4235" uid_parent="4230"/>
                        <Tunnel _id="Out1" inputs="value:4235.err" uid="4237" uid_parent="4230"/>
                      </CaseFrame>
                      <CaseFrame selector="Error" selectout="" uid="4240" uid_parent="4220">
                        <Tunnel _id="In1" outputs="value:4241.value" uid="4241" uid_parent="4240"/>
                        <Tunnel _id="In2" outputs="value:" uid="4242" uid_parent="4240"/>
                        <Tunnel _id="Out1" inputs="value:4241.value" uid="4243" uid_parent="4240"/>
                      </CaseFrame>
                      <Tunnel _id="Out1" outputs="value:4236.value" uid="4236" uid_parent="4220"/>
                    </Structure>
                  </Structure>
                  <Indicator _name="error out" type="{err}" uid="4207" uid_parent="root" value="[false,0,]" conIdx="0" connection="recommended" inputs="value:4216.value" />
                </VI>
                """);
            Assert.Equal(bound ? [] : [9], await DotSlots(setup, Path.Combine(dir, "Pass.vi"), dir));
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
                 "sinkTypedef": "Config.ctl", "source": {"kind": "Control", "name": "cfg"}},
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

    /// <summary>Issue #232: a typedef repair only where the terminal IS a typedef and the source is
    /// not bound to it already - a plain DBL sink keeps its dot and source and names no repair.</summary>
    [Fact]
    public void Only_a_typedef_terminal_names_a_binding_repair()
    {
        var dots = (JsonObject)JsonNode.Parse("""
            {"calls": [
              {"uid": "5", "subVi": "Product.vi", "terminals": [
                {"terminal": "Value", "paneSlot": 11, "output": false, "coercionDot": true,
                 "source": {"kind": "Control", "name": "X"}},
                {"terminal": "Factor", "paneSlot": 9, "output": false, "coercionDot": true,
                 "sinkTypedef": "Gain.ctl", "source": {"kind": "Constant", "name": "Factor"}},
                {"terminal": "Bias", "paneSlot": 10, "output": false, "coercionDot": true,
                 "sinkTypedef": "Lib.lvlib:Bias.ctl",
                 "source": {"kind": "Constant", "name": "Bias", "ctl": "C:\\T\\Bias.ctl"}}]}]}
            """)!;
        var terminals = JsonNode.Parse(TypedefTools.DescribeFileDots(dots, @"C:\P\A.vi", null))!["calls"]![0]!["terminals"]!.AsArray();
        var value = terminals.Single(t => (string?)t!["terminal"] == "Value")!;
        Assert.True((bool)value["coercionDot"]!);
        Assert.Equal("X", (string?)value["source"]!["name"]);
        Assert.Null(value["repair"]);
        Assert.Equal("lvai_bind_typedef_constants",
            (string?)terminals.Single(t => (string?)t!["terminal"] == "Factor")!["repair"]);
        Assert.Null(terminals.Single(t => (string?)t!["terminal"] == "Bias")!["repair"]);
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
