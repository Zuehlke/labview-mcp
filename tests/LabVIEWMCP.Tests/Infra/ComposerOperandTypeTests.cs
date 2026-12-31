using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The type a Select, an arithmetic and a comparison primitive answer when an ENUM or a TYPEDEF is
/// among their operands (ATM run 40, 2026-12-25): a typedef beside its plain type answered the
/// donor part's U8, and the Case Structure behind it was refused with `string selectors on a
/// NumUInt8 wire`. Every expectation here was read from the same VI after LabVIEW 2026 had saved it
/// (docs/typedef-constants.md, "What a Select answers"). Read from the FILE, no LabVIEW; skips
/// where the bundled interpreter or the composer is missing.
/// </summary>
public sealed class ComposerOperandTypeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("operands-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private const string M = "uint16{Idle,Account,Main}";
    private static readonly string Fixtures = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "bind-typedef");
    private static readonly string ModeCtl = Path.Combine(Fixtures, "composed", "Types", "Mode.ctl");

    private static string Escape(string path) => path.Replace(@"\", @"\5C").Replace(":", @"\3A");

    private static string Operand(int uid, string name, string type, string? ctl = null) =>
        $"""<Control _name="{name}" type="{type}" uid="{uid}" value="{(type.StartsWith("array") ? "[]" : type.StartsWith("cluster") ? "[0,]" : type == "string" ? "" : type == "bool" ? "false" : "0")}" outputs="value:{uid}.value"{(ctl is null ? "" : $" ctl=\"{Escape(ctl)}\"")}/>""";

    private static readonly Dictionary<string, string> Out = new()
    {
        ["Select"] = @"s? t\3Af", ["Add"] = "x+y", ["Equal?"] = "x = y?", ["Not Equal?"] = "x != y?", ["Divide"] = "x/y",
    };

    private static string Node(string name, string extra = "") =>
        $"""<Node _name="{name}" inputs="{(name == "Select" ? "t:4201.value,s:4200.value,f:4202.value" : "x:4201.value,y:4202.value")}" outputs="{Out[name]}:4203.{Out[name]}" uid="4203"{extra}/>""";

    private async Task<(int Exit, string Error, string Vi)> ComposeAsync(AixmlComposer.Setup setup, string body, string name = "probe")
    {
        var xml = Path.Combine(_dir, name + ".xml");
        var vi = Path.Combine(_dir, name + ".vi");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"{name}.vi\" description=\"probe\">{body}</VI>");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            ["--parts", setup.PartsDirectory, "--lv-version", "26", xml, vi], 300, default);
        return (run.ExitCode, run.StdErr, vi);
    }

    /// <summary>Per terminal of the one primitive (parmIndex, the output as "out"): its type in
    /// short, and whether it wears a coercion dot.</summary>
    private async Task<Dictionary<string, (string Type, bool Dot)>> TerminalsAsync(AixmlComposer.Setup setup, string vi)
    {
        var back = Path.Combine(_dir, "x", "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(back)!);
        var extract = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", back], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var main = XDocument.Load(back).Root!;
        var vctp = main.Element("VCTP")!.Element("Section")!;
        var flat = vctp.Elements("TypeDesc").ToList();
        var top = vctp.Element("TopLevel")!.Elements()
            .ToDictionary(t => (int)t.Attribute("Index")!, t => (int)t.Attribute("FlatTypeID")!);
        var shift = (int?)main.Element("DTHP")?.Element("Section")?.Element("TypeDescSlice")?.Attribute("IndexShift") ?? 0;

        string Short(XElement t)
        {
            if ((int?)t.Attribute("TypeID") is { } id) t = flat[id];
            var kind = (string)t.Attribute("Type")!;
            var inner = t.Elements("TypeDesc").Select(Short).ToList();
            return kind switch
            {
                "TypeDef" => inner[0],
                "Array" => new string('[', t.Elements("Dimension").Count()) + inner[0],
                "Cluster" => "{" + string.Join(",", inner) + "}",
                _ => kind + (t.Elements("EnumLabel").Any() ? "(" + string.Join("|", t.Elements("EnumLabel").Select(e => e.Value.Trim())) + ")" : ""),
            };
        }

        var heap = XDocument.Load(Path.Combine(_dir, "x", "a_BDHb.xml")).Root!;
        return heap.Descendants().Where(e => (string?)e.Attribute("class") == "term" && e.Element("dco")?.Element("primIndex") is not null)
            .ToDictionary(e => e.Element("dco")!.Element("parmIndex")?.Value.Trim() ?? "out", e =>
            {
                var tid = int.Parse(Regex.Match(e.Element("dco")!.Element("typeDesc")!.Value, @"\d+").Value, CultureInfo.InvariantCulture);
                return (Short(flat[top[shift + tid - 1]]), (((long?)e.Element("objFlags") ?? 0) & 0x40000) != 0);
            });
    }

    /// <summary>What the wired inputs settle and the part's donor used to answer (issue #296): integers
    /// divide to a double, an enum among them too, and at equal width the UNSIGNED type wins.</summary>
    [Theory]
    [InlineData("Divide", "int32", "int32", "NumFloat64")]
    [InlineData("Divide", M, "int32", "NumFloat64")]
    [InlineData("Divide", "single", "int32", "NumFloat32")]
    [InlineData("Divide", "array{int32}", "int32", "[NumFloat64")]
    [InlineData("Add", "int32", "uint32", "NumUInt32")]
    [InlineData("Add", "uint8", "int8", "NumUInt8")]
    [InlineData("Add", "array{int32}", "double", "[NumFloat64")]
    public async Task The_result_follows_the_wired_inputs(string node, string x, string y, string expected)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var (exit, error, vi) = await ComposeAsync(setup, Operand(4201, "x", x) + Operand(4202, "y", y) + Node(node));
        Assert.True(exit == 0, error);
        Assert.Equal(expected, (await TerminalsAsync(setup, vi))["out"].Type);
    }

    /// <summary>An error cluster goes straight into `Not` and answers ONE boolean, not a cluster.</summary>
    [Fact]
    public async Task Not_of_an_error_cluster_answers_a_boolean()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var (exit, error, vi) = await ComposeAsync(setup,
            """<Control _name="error in" type="cluster{bool.status,int32.code,string.source}" uid="4201" value="[false,0,]" outputs="value:4201.value"/>""" +
            """<Node _name="Not" inputs="x:4201.value" outputs=".not. x?:4203.r" uid="4203"/>""");
        Assert.True(exit == 0, error);
        Assert.Equal("Boolean", (await TerminalsAsync(setup, vi))["out"].Type);
    }

    /// <summary>parmIndex 3/1 is Select's t/f; a two-operand primitive has x and y at 2 and 1.</summary>
    [Theory]
    // items that agree as far as the shorter list goes: the longer list, then the wider number
    [InlineData("Select", M, M, "UnitUInt16(Idle|Account|Main)", false, false)]
    [InlineData("Select", M, "uint16{Idle,Account}", "UnitUInt16(Idle|Account|Main)", false, true)]
    [InlineData("Select", M, "uint8{Idle,Account}", "UnitUInt16(Idle|Account|Main)", false, true)]
    [InlineData("Select", M, "uint8{Idle,Account,Main}", "UnitUInt16(Idle|Account|Main)", false, true)]
    // other items, and a number beside an enum: a plain number
    [InlineData("Select", M, "uint16{X,Y,Z}", "NumUInt16", true, true)]
    [InlineData("Select", M, "uint8{X,Y}", "NumUInt16", true, true)]
    [InlineData("Select", M, "double", "NumFloat64", true, false)]
    [InlineData("Select", "int8", M, "NumUInt16", true, true)]
    [InlineData("Select", "uint16", M, "NumUInt16", false, true)]
    // arithmetic makes a number of every enum
    [InlineData("Add", M, M, "NumUInt16", true, true)]
    [InlineData("Add", M, "int32", "NumInt32", true, false)]
    [InlineData("Add", M, "uint8", "NumUInt16", true, true)]
    // a comparison answers a boolean as deep as its deepest operand; a cluster field by field
    [InlineData("Equal?", "int32", "int32", "Boolean", false, false)]
    [InlineData("Equal?", "string", "string", "Boolean", false, false)]
    [InlineData("Equal?", M, M, "Boolean", false, false)]
    [InlineData("Equal?", M, "uint16{X,Y,Z}", "Boolean", true, true)]
    [InlineData("Equal?", M, "int32", "Boolean", true, false)]
    [InlineData("Equal?", M, "uint8{Idle,Account}", "Boolean", false, true)]
    [InlineData("Equal?", "array{int32}", "array{int32}", "[Boolean", false, false)]
    [InlineData("Not Equal?", "array{int32}", "int32", "[Boolean", false, false)]
    [InlineData("Equal?", "cluster{int32.A,string.B}", "cluster{int32.A,string.B}", "{Boolean,Boolean}", false, false)]
    public async Task The_result_is_LabVIEWs(string node, string first, string second, string result, bool firstDot, bool secondDot)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var select = node == "Select" ? Operand(4200, "Pick", "bool") : "";
        var (exit, error, vi) = await ComposeAsync(setup, select + Operand(4201, "T", first) + Operand(4202, "F", second) + Node(node));
        Assert.True(exit == 0, error);
        var terms = await TerminalsAsync(setup, vi);
        Assert.Equal(result, terms["out"].Type);
        Assert.False(terms["out"].Dot);
        Assert.Equal(firstDot, terms[node == "Select" ? "3" : "2"].Dot);
        Assert.Equal(secondDot, terms["1"].Dot);
    }

    [Fact]
    public async Task Comparing_aggregates_answers_one_boolean()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var (exit, error, vi) = await ComposeAsync(setup, Operand(4201, "T", "array{int32}") + Operand(4202, "F", "array{int32}") +
                                                          Node("Equal?", " aggregate=\"true\""));
        Assert.True(exit == 0, error);
        Assert.Equal("Boolean", (await TerminalsAsync(setup, vi))["out"].Type);
    }

    /// <summary>The failure itself: a Select of a class field (a TypeDef wire) and a plain constant,
    /// feeding a Case Structure whose frames are the item names.</summary>
    [Fact]
    public async Task A_typedef_beside_its_plain_type_keeps_the_items_for_the_case_behind_it()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var items = ModeItems;
        // the typedef reaches the wire through a subVI's pane, as a class field's does
        var (made, failed, _) = await ComposeAsync(setup,
            $"""<Control _name="In" conIdx="0" type="{items}" ctl="{Escape(ModeCtl)}" uid="4200" value="0" outputs="value:4200.value"/>""" +
            $"""<Indicator _name="Mode" conIdx="1" connection="recommended" type="{items}" ctl="{Escape(ModeCtl)}" uid="4201" value="0" inputs="value:4200.value"/>""", "Get Mode");
        Assert.True(made == 0, failed);
        var names = items[(items.IndexOf('{') + 1)..^1].Split(',');
        foreach (var typedefFirst in new[] { true, false })
        {
            var (t, f) = typedefFirst ? ("4205.Mode", "4202.value") : ("4202.value", "4205.Mode");
            var (exit, error, _) = await ComposeAsync(setup,
                Operand(4200, "Pick", "bool") + Operand(4202, "Plain", items) +
                """<Call target="Get Mode.vi" inputs="In:4202.value" outputs="Mode:4205.Mode" uid="4205"/>""" +
                $"""<Node _name="Select" inputs="t:{t},s:4200.value,f:{f}" outputs="s? t\3Af:4203.s? t\3Af" uid="4203"/>""" +
                $"""<Structure _name="Case Structure" selectin="4203.s? t\3Af" uid="4210"><CaseFrame selector="{names[0]}" selectout="" uid="4211"/><CaseFrame selector="{names[1]},Default" selectout="" uid="4212"/></Structure>""");
            Assert.True(exit == 0, error);
        }
    }

    private static string ModeItems => "uint16{Off,Voltage,Current}";

    /// <summary>Two typedef constants chosen by a Select go into a terminal of that typedef with no
    /// coercion dot: the result carries the typedef on.</summary>
    [Fact]
    public async Task A_Select_of_two_typedef_values_carries_the_typedef_into_the_call()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var ctl = $" ctl=\"{Escape(ModeCtl)}\"";
        await ComposeAsync(setup, $"""<Control _name="In" conIdx="0" type="{ModeItems}"{ctl} uid="4200" value="0" outputs="value:4200.value"/>""", "Sink");
        string Body(string second) => Operand(4200, "Pick", "bool") +
            $"""<Constant _name="a" type="{ModeItems}"{ctl} uid="4201" value="0" outputs="value:4201.value"/>""" +
            $"""<Constant _name="b" type="{ModeItems}"{second} uid="4202" value="1" outputs="value:4202.value"/>""" +
            Node("Select") + """<Call target="Sink.vi" inputs="In:4203.s? t\3Af" outputs="" uid="4205"/>""";
        foreach (var second in new[] { ctl, "" })
        {
            var (exit, error, vi) = await ComposeAsync(setup, Body(second));
            Assert.True(exit == 0, error);
            if (Directory.Exists(Path.Combine(_dir, "x"))) Directory.Delete(Path.Combine(_dir, "x"), true);
            var terms = await TerminalsAsync(setup, vi);
            Assert.Equal(second == "", terms["1"].Dot);         // the plain one beside a typedef wears it
            var call = XDocument.Load(Path.Combine(_dir, "x", "a_BDHb.xml")).Descendants()
                .Where(e => (string?)e.Attribute("class") == "iUse").SelectMany(u => u.Element("termList")!.Elements()).ToList();
            Assert.NotEmpty(call);
            Assert.All(call, c => Assert.Equal(0, ((long?)c.Element("objFlags") ?? 0) & 0x40000));
        }
    }

    /// <summary>A callee another agent is writing right now is read again, also when the writer pauses
    /// or is slow; one that stays broken is refused.</summary>
    [Theory]
    [InlineData(20, 60, 0)]
    [InlineData(10, 60, 500)]       // a pause half way
    [InlineData(12, 250, 0)]        // about 3 s in all
    public async Task A_callee_half_written_is_read_once_it_is_whole(int steps, int everyMs, int pauseMs)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var (made, failed, callee) = await ComposeAsync(setup, Operand(4200, "In", "int32").Replace("_name=", "conIdx=\"0\" _name="), "Callee");
        Assert.True(made == 0, failed);
        var whole = File.ReadAllBytes(callee);
        const string body = """<Constant _name="n" type="int32" uid="4201" value="1" outputs="value:4201.value"/><Call target="Callee.vi" inputs="In:4201.value" outputs="" uid="4205"/>""";
        int exit; string error;
        for (var attempt = 1; ; attempt++)
        {
            System.IO.File.WriteAllBytes(callee, []);
            var compose = ComposeAsync(setup, body, "Caller");
            // a thread of its own: after an `await Task.Delay` the next write waits for a free pool thread,
            // and on a busy GitHub runner the callee stayed empty past CALLEE_QUIET (the v4.3.0 release)
            var longest = TimeSpan.Zero;
            var writer = new Thread(() => longest = WriteSlowly(callee, whole, steps, everyMs, pauseMs));
            writer.Start();
            (exit, error, _) = await compose;
            writer.Join();
            // refused rightly when the machine itself stood still that long: the case is not this one then
            if (exit == 0 || longest < TimeSpan.FromSeconds(1) || attempt == 4) break;
        }
        Assert.True(exit == 0, error);

        System.IO.File.WriteAllBytes(callee, whole[..100]);
        (exit, error, _) = await ComposeAsync(setup, body, "Caller");
        Assert.Equal(2, exit);
        Assert.Contains("Callee.vi cannot be read", error);
    }

    /// <summary>Writes the file in steps, whole at the end; answers the longest time its bytes stayed the same.</summary>
    private static TimeSpan WriteSlowly(string file, byte[] whole, int steps, int everyMs, int pauseMs)
    {
        var (longest, since) = (TimeSpan.Zero, Stopwatch.StartNew());
        for (int step = 0, size = 0; size < whole.Length; step++)
        {
            Thread.Sleep(everyMs + (step == steps / 2 ? pauseMs : 0));
            size = Math.Min(whole.Length, size + whole.Length / steps + 1);
            // the reader may hold the file for a moment; the last step has to get through
            for (var tries = 0; ; tries++)
            {
                try { System.IO.File.WriteAllBytes(file, whole[..size]); break; }
                catch (IOException) when (tries < 100) { Thread.Sleep(20); }
            }
            if (since.Elapsed > longest) longest = since.Elapsed;
            since.Restart();
        }
        return longest;
    }
}
