// ClassRouteTests.cs - the file routes of 2026-12-24 at the tools: lvai_create_override,
// lvai_set_class_interfaces, lvai_swap_subvis and lvai_graft_diagram with no LabVIEW. References on
// Fixtures/class-routes: override/labview is what NI's provider and `Write Parent Interfaces` made of
// override/before that day, labview/ what LabVIEW's Replace made of base/. The heap edits themselves
// are checked in Python\test_class_routes.py. SKIPS where the bundled interpreter is missing.
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class ClassRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "clsroute-" + Guid.NewGuid().ToString("n")[..8]);
    private readonly Dictionary<string, (string, bool)> _held = new(StringComparer.OrdinalIgnoreCase);

    public ClassRouteTests()
    {
        Directory.CreateDirectory(_dir);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(_held);
        DiagramEditTools.ReadExecState = _ => Task.FromResult<ExecStateReading?>(null);
        DiagramEditTools.LabViewPids = () => [];
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        DiagramEditTools.ReadExecState = null;
        DiagramEditTools.LabViewPids = null;
        GraftFileRoute.StandIn = null;
        SwapFileRoute.StandIn = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Fixture(params string[] parts) =>
        Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "class-routes", .. parts]);

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null &&
                                   AixmlComposer.Locate(out _) is not null;

    private static string Raw(string path) => Encoding.UTF8.GetString(File.ReadAllBytes(path)).TrimStart('\uFEFF');
    private static JsonObject Parse(string answer) => JsonNode.Parse(answer)!.AsObject();
    private static bool Ok(JsonObject answer) => answer["ok"]?.GetValue<bool>() == true;

    private void CopyTree(string from)
    {
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_dir, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to, overwrite: true);
        }
    }

    // ================================================================== the edits of the heap

    [Fact]
    public async Task The_heap_edits_wire_what_LabVIEW_wires()
    {
        if (PyLabview.Locate() is not { } bundle) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_class_routes.py");
        var classes = Regex.Matches(File.ReadAllText(script), @"(?m)^class (\w+)\((?:Swap|Graft)Base\)").Select(m => m.Groups[1].Value).ToList();
        Assert.True(classes.Count >= 6, string.Join(", ", classes));
        using var three = new SemaphoreSlim(3);
        await Task.WhenAll(classes.Select(async name =>
        {
            await three.WaitAsync();
            try
            {
                var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root, name], 600, CancellationToken.None);
                Assert.True(run.ExitCode == 0, name + ": " + run.StdErr + run.StdOut);
                Assert.DoesNotContain("Ran 0 tests", run.StdErr);
            }
            finally { three.Release(); }
        }));
    }

    // ================================================================== a class's interfaces

    private static string Parents(string xml) =>
        Regex.Match(xml, "[ \\t]*<Item Name=\"Parent Libraries\".*?\\n\\t</Item>", RegexOptions.Singleline).Value.Replace("\r", "");

    [Theory]
    [InlineData("Plain", "Knob.lvclass=../../Knob/Knob.lvclass")]
    [InlineData("Both", "Lever.lvclass=../../Lever/Lever.lvclass")]
    [InlineData("Knob", "Lever.lvclass=../../Lever/Lever.lvclass")]
    [InlineData("Impl", "Knob.lvclass=../../Knob/Knob.lvclass")]
    public void The_parents_item_is_written_as_LabVIEWs_save_writes_it(string name, string add)
    {
        var before = Raw(Fixture("override", "before", name + ".lvclass"));
        var after = OwnerXmlEdit.ChangeParents(before, [(add.Split('=')[0], add.Split('=')[1])], []);
        Assert.Equal(Parents(Raw(Fixture("override", "labview", name + ".lvclass"))), Parents(after));
        // nothing else moved: taken out again, the class is as it was
        Assert.Equal(before, OwnerXmlEdit.ChangeParents(after, [], [add.Split('=')[0]]));
    }

    // ================================================================== an override

    private AfOverrideTools.CreatePlan OverridePlan(string method)
    {
        CopyTree(Fixture("base"));
        foreach (var f in Directory.GetFiles(Path.Combine(_dir, "Mid"))) File.Delete(f);
        File.Copy(Fixture("override", "before", "Mid.lvclass"), Path.Combine(_dir, "Mid", "Mid.lvclass"));
        var (plan, refusal) = AfOverrideTools.PlanCreate(Path.Combine(_dir, "Mid", "Mid.lvclass"), method, null);
        Assert.True(refusal is null, refusal);
        return plan!;
    }

    /// <summary>The terminals of an export: name, type, slot, wire rule - what a caller sees.</summary>
    private static List<string> Pane(XElement export) =>
        [.. export.Descendants().Where(e => e.Name.LocalName is "Control" or "Indicator" && e.Attribute("conIdx") is not null)
            .Select(e => string.Join('|', new[] { "_name", "type", "conIdx", "connection", "description" }
                .Select(a => (string?)e.Attribute(a)).Prepend(e.Name.LocalName))).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("Compute.vi")]
    [InlineData("Typed.vi")]
    [InlineData("Prot.vi")]
    [InlineData("InOnly.vi")]
    [InlineData("NoErr.vi")]
    [InlineData("Look.vi")]
    public async Task An_override_has_the_pane_of_NIs_provider_and_calls_the_parent(string method)
    {
        if (!Ready()) return;
        var plan = OverridePlan(method);
        var before = LvClass.Read(plan.ClassPath);
        var (step, kind, detail) = await OverrideFileRoute.CreateAsync(plan, null, 180, CancellationToken.None);
        Assert.True(step is not null, $"{kind}: {detail}");

        var ours = await GraftTools.ExportAsync(plan.NewViPath, Path.Combine(_dir, "ours.xml"), 120, CancellationToken.None);
        var folder = Path.Combine(_dir, "lv", "Mid");
        Directory.CreateDirectory(folder);
        CopyTree(Fixture("base"));
        File.Copy(Fixture("override", "labview", method), Path.Combine(_dir, "Mid", method), overwrite: true);
        var theirs = await GraftTools.ExportAsync(Path.Combine(_dir, "Mid", method), Path.Combine(_dir, "theirs.xml"), 120, CancellationToken.None);
        Assert.Equal(Pane(theirs!), Pane(ours!));
        Assert.Equal(Places(Path.Combine(_dir, "theirs.xml")), Places(Path.Combine(_dir, "ours.xml")));
        Assert.Single(ours!.Descendants(), e => (string?)e.Attribute("_name") == "Call Parent Class Method");
    }

    /// <summary>Where each terminal's body stands on the panel, and its size.</summary>
    private static string Places(string export)
    {
        var doc = XDocument.Load(export);
        var names = doc.Root!.Elements().Where(e => e.Attribute("conIdx") is not null)
            .ToDictionary(e => (string)e.Attribute("uid")!, e => $"{e.Name.LocalName} {(string)e.Attribute("conIdx")!}");
        var line = doc.Nodes().OfType<XProcessingInstruction>().Single(p => p.Data.StartsWith("place at=", StringComparison.Ordinal)).Data;
        return string.Join('\n', Regex.Match(line, "at=\"([^\"]*)\"").Groups[1].Value.Split(' ')
            .Select(p => (Uid: p.Split(':')[0], At: Regex.Match(p, @":(-?\d+,-?\d+(,s\d+x\d+)?)").Groups[1].Value))
            .Where(p => names.ContainsKey(p.Uid)).Select(p => $"{names[p.Uid]} {p.At}").Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Compute.vi")]
    [InlineData("Prot.vi")]
    public void Its_member_entry_is_NIs(string method)
    {
        static string Entry(string xml, string name) => Regex.Replace(
            Regex.Match(xml, $"\\t<Item Name=\"{Regex.Escape(name)}\" Type=\"VI\".*?\\n\\t</Item>", RegexOptions.Singleline).Value.Replace("\r", ""),
            "(NI.ClassItem.State\" Type=\"Int\">)-?[0-9]+", "$1#");      // LabVIEW's compile state, new on each save
        var labview = Entry(Raw(Fixture("override", "labview", "Mid.lvclass")), method);
        Assert.NotEqual("", labview);
        var item = OverrideFileRoute.ItemOf(Raw(Fixture("base", "Dev", "Dev.lvclass")), method);
        int Of(string key) => Regex.Match(labview, $"{Regex.Escape(key)}\" Type=\"\\w+\">(-?[0-9]+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
        var ours = OwnerXmlEdit.AddOverride(Raw(Fixture("override", "before", "Mid.lvclass")), method, "../" + method,
            Of("NI.ClassItem.Flags"), Of("NI.ClassItem.Priority"), item.InvokeUsage, item.Scope);
        Assert.Equal(labview, Entry(ours, method));
    }

    private const string Err = "cluster{bool.status,int32.code,string.source}";
    private static readonly string Parent = $"""
        <VI _name="Dev.lvclass\3AGo.vi" description="Goes.">
          <Control _name="Dev in" type="ref&#123;UDClassInst&#125;" uid="12" value="" conIdx="11" connection="dynamic" outputs="value:12.value"/>
          <Control _name="device in" type="string" uid="14" value="" conIdx="10" connection="required" outputs="value:14.value"/>
          <Control _name="error in" type="{Err}" uid="16" value="[false,0,]" conIdx="8" connection="recommended" outputs="value:16.value"/>
          <Indicator _name="Dev out" type="ref&#123;UDClassInst&#125;" uid="18" value="" conIdx="3" connection="dynamic" inputs="value:12.value"/>
          <Indicator _name="error out" type="{Err}" uid="20" value="[false,0,]" conIdx="0" connection="recommended" inputs="value:16.value"/>
        </VI>
        <?lvmcp pane="4815"?>
        <?lvmcp exec IsReentrant="1" PooledReentrancy="1" Priority="2" InStBit4="0"?>
        """.Replace("&#123;", "{").Replace("&#125;", "}");

    [Fact]
    public void The_dispatch_terminals_take_the_childs_name_and_no_other_does()
    {
        var made = OverrideFileRoute.Derive(Parent, ["Kid.lvclass"], ["Dev.lvclass"], "Go.vi", interfaceMethod: false);
        var vi = XDocument.Parse(made.Aixml).Root!;
        Assert.Equal(["Kid in", "device in", "error in", "Kid out", "error out"],
                     vi.Elements().Where(e => e.Name.LocalName is "Control" or "Indicator").Select(e => (string)e.Attribute("_name")!));
        Assert.Equal(@"Kid.lvclass\3AGo.vi", (string?)vi.Attribute("_name"));
        Assert.Contains("Dev in:4200.value", (string?)vi.Element("Node")!.Attribute("inputs"));
        Assert.Equal((5, 0x1000080, 2), (made.Terminals, made.Reentrant, made.Priority));
        Assert.Contains("classes uid=\"4200\" names=\"Kid.lvclass\"", made.Aixml);
    }

    [Fact]
    public void An_interfaces_override_passes_the_object_and_the_error_through()
    {
        var vi = XDocument.Parse(OverrideFileRoute.Derive(Parent, ["Lib.lvlib", "Kid.lvclass"], ["Dev.lvclass"], "Go.vi", true).Aixml).Root!;
        Assert.Null(vi.Element("Node"));
        Assert.Equal(["value:4200.value", "value:4220.value"], vi.Elements("Indicator").Select(e => (string)e.Attribute("inputs")!));
        Assert.Equal(@"Lib.lvlib\3AKid.lvclass\3AGo.vi", (string?)vi.Attribute("_name"));
    }

    [Theory]
    [InlineData("connection=\"dynamic\"", "connection=\"required\"", "parentMethodIsStatic")]
    [InlineData("<?lvmcp pane=\"4815\"?>", "<?lvmcp strange uid=\"14\"?>", "parentTrailer")]
    [InlineData("<?lvmcp pane=\"4815\"?>", "<?lvmcp typedef name=\"device in\" status=\"missing\"?>", "parentTypedef")]
    public void A_parent_it_cannot_hand_on_whole_is_refused(string from, string to, string kind) =>
        Assert.Equal(kind, Assert.Throws<OverrideFileRoute.Refused>(() =>
            OverrideFileRoute.Derive(Parent.Replace(from, to), ["Kid.lvclass"], ["Dev.lvclass"], "Go.vi", false)).Kind);

    [Fact]
    public void The_written_VI_is_compared_terminal_by_terminal()
    {
        Assert.Empty(OverrideFileRoute.Compare(Parent, Parent));
        Assert.Contains("device in: type reads 'path', not 'string'", OverrideFileRoute.Compare(Parent, Parent.Replace("type=\"string\"", "type=\"path\"")));
        Assert.Contains(OverrideFileRoute.Compare(Parent, Parent.Replace("conIdx=\"10\"", "conIdx=\"9\"")), w => w.Contains("on one side only"));
        Assert.Contains("error out is not wired", OverrideFileRoute.Compare(Parent, Parent.Replace("inputs=\"value:16.value\"", "inputs=\"value:\"")));
        Assert.Contains(OverrideFileRoute.Compare(Parent, Parent.Replace("4815", "4833")), w => w.Contains("4833"));
    }

    [Theory]
    [InlineData("WARNING: x", true)]
    [InlineData("typedefNotBound: Mode", true)]
    [InlineData("a FreeLabel not composed", true)]
    [InlineData("wrote 5 terminals", false)]
    public void A_composer_report_that_lost_something_is_known(string report, bool lossy) =>
        Assert.Equal(lossy, OverrideFileRoute.Lossy(report));

    [Fact]
    public async Task A_class_LabVIEW_holds_is_not_written_on_the_file_route()
    {
        if (!Ready()) return;
        var plan = OverridePlan("Compute.vi");
        _held[plan.NewViPath] = ("Mid.lvclass:Compute.vi", false);
        var was = File.ReadAllBytes(plan.ClassPath);
        var answer = await new AfOverrideTools().CreateOverrideAsync(plan.ClassPath, "Compute.vi", route: "file");
        Assert.Contains("fileRouteRefused", answer);
        Assert.Equal(was, File.ReadAllBytes(plan.ClassPath));
        Assert.False(File.Exists(plan.NewViPath));
    }

    // ================================================================== lvai_swap_subvis

    private string At(params string[] parts) => Path.Combine([_dir, .. parts]);
    private static string Swaps(params (string Socket, string Target)[] swaps) =>
        new JsonArray([.. swaps.Select(s => (JsonNode)new JsonObject { ["socket"] = s.Socket, ["target"] = s.Target })]).ToJsonString();

    [Fact]
    public async Task A_swap_is_written_verified_and_backed_up_in_the_files_own_version()
    {
        if (!Ready()) return;
        CopyTree(Fixture("base"));
        var (vi, version) = (At("C4.vi"), SaveVersions.Of(At("C4.vi")));
        var was = File.ReadAllBytes(vi);
        var answer = Parse(await new SwapTools().SwapSubVisAsync(vi,
            Swaps(("S Write.vi", At("Dev", "Write Gain.vi")), ("S Read.vi", At("Dev", "Read Gain.vi"))),
            new JsonArray(new JsonObject { ["label"] = "Seed1", ["class"] = At("Dev", "Dev.lvclass") }).ToJsonString(), route: "file"));
        Assert.True(Ok(answer), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Contains("Dev.lvclass:Read Gain.vi", answer["callTargets"]!.ToJsonString());
        Assert.Equal(1, answer["constantsSwapped"]!.GetValue<int>());
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.Equal(was, File.ReadAllBytes(answer["backupPath"]!.GetValue<string>()));
    }

    [Fact]
    public async Task What_a_swap_cannot_do_in_the_file_is_refused_and_leaves_the_VI()
    {
        if (!Ready()) return;
        CopyTree(Fixture("base"));
        var vi = At("C1.vi");
        var was = File.ReadAllBytes(vi);
        async Task<JsonObject> Ask(string swaps) => Parse(await new SwapTools().SwapSubVisAsync(vi, swaps, route: "file"));

        var absent = await Ask(Swaps(("Nope.vi", At("Dbl.vi"))));
        Assert.Equal("socketNotOnDiagram", absent["errorKind"]!.GetValue<string>());
        Assert.Contains("SockA.vi", absent["diagramSubVis"]!.ToJsonString());
        Assert.Equal("badArguments", (await Ask(Swaps(("SockA.vi", At("Gone.vi")))))["errorKind"]!.GetValue<string>());
        Assert.Equal("badArguments", (await Ask(Swaps(("SockA.vi", At("Dbl.vi")), ("SockA.vi", At("Inc.vi")))))["errorKind"]!.GetValue<string>());
        Assert.Equal("badArguments", Parse(await new SwapTools().SwapSubVisAsync(vi, Swaps(("SockA.vi", At("Dbl.vi"))), route: "clipboard"))["errorKind"]!.GetValue<string>());
        _held[vi] = ("C1.vi", false);
        var held = await Ask(Swaps(("SockA.vi", At("Dbl.vi"))));
        Assert.Contains("viInMemory", held.ToJsonString());
        Assert.Equal(was, File.ReadAllBytes(vi));
    }

    [Fact]
    public void A_uid_reaches_the_script()
    {
        var spec = SwapFileRoute.Spec(SwapTools.NodeSwap.ParseAll("""[{"socket":"S.vi","target":"C:\\a\\B.vi","uid":"4400"}]"""), []);
        Assert.Equal("4400", spec["swaps"]![0]!["uid"]!.GetValue<string>());
    }

    // ================================================================== lvai_graft_diagram

    private async Task<JsonObject> Graft(string output, string scaffold = "Scaffold.vi", string panel = "Panel.vi", bool overwrite = false,
                                         bool replace = false, string? switches = null, bool allowNew = false) =>
        Parse(await new GraftTools().GraftDiagramAsync(At(panel), At(scaffold), At(output), overwrite: overwrite, replaceDiagram: replace,
                                                       switchActionControls: switches, allowNewControls: allowNew, route: "file"));

    [Fact]
    public async Task A_scaffold_is_grafted_with_no_LabVIEW_and_the_inputs_stay_as_they_are()
    {
        if (!Ready()) return;
        CopyTree(Fixture("graft"));
        var (panel, scaffold) = (File.ReadAllBytes(At("Panel.vi")), File.ReadAllBytes(At("Scaffold.vi")));
        var made = await Graft("Out.vi");
        Assert.True(Ok(made), made.ToJsonString());
        Assert.True(made["wiringMatchesScaffold"]!.GetValue<bool>());
        Assert.True(made["typedefsKept"]!.GetValue<bool>());
        Assert.True(made["panelIdentical"]!.GetValue<bool>());
        Assert.Equal(["Spare"], made["panelControlsUnused"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(SaveVersions.Of(At("Panel.vi")), SaveVersions.Of(At("Out.vi")));
        Assert.Equal(panel, File.ReadAllBytes(At("Panel.vi")));
        Assert.Equal(scaffold, File.ReadAllBytes(At("Scaffold.vi")));

        // a diagram with code is refused, and replaced when asked; an existing output likewise
        Assert.Equal("panelDiagramNotEmpty", (await Graft("Two.vi", panel: "Out.vi"))["errorKind"]!.GetValue<string>());
        Assert.False(Ok(await Graft("Out.vi")));
        Assert.True(Ok(await Graft("Two.vi", panel: "Out.vi", replace: true)));
        var switched = await Graft("Out.vi", overwrite: true, switches: "Go\nStop");
        Assert.True(Ok(switched), switched.ToJsonString());
        Assert.True(File.Exists(switched["backupPath"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_scaffold_that_does_not_fit_the_panel_writes_nothing()
    {
        if (!Ready()) return;
        CopyTree(Fixture("graft"));
        Assert.Contains("ctl=", (await Graft("Out.vi", scaffold: "SPlain.vi")).ToJsonString());
        Assert.False(Ok(await Graft("Out.vi", scaffold: "SType.vi")));
        Assert.Equal("scaffoldControlsNotOnPanel", (await Graft("Out.vi", scaffold: "SNew.vi"))["errorKind"]!.GetValue<string>());
        Assert.False(File.Exists(At("Out.vi")));
        Assert.Equal(["Extra"], (await Graft("Out.vi", scaffold: "SNew.vi", allowNew: true))["newControls"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    private static XElement Vi(string body) => XElement.Parse($"<VI _name=\"a\" description=\"\">{body}</VI>");

    [Fact]
    public void A_call_that_joined_a_library_since_is_the_same_call()
    {
        var scaffold = Vi("<Call target=\"Go.vi\" uid=\"4300\" inputs=\"x:4200.value\"/>");
        Assert.Empty(GraftTools.LostInputs(scaffold, Vi("<Call target=\"A.lvlib:Go.vi\" uid=\"7\" inputs=\"x:4.value\"/>")));
        Assert.Single(GraftTools.LostInputs(scaffold, Vi("<Call target=\"A.lvlib:Stop.vi\" uid=\"7\" inputs=\"x:4.value\"/>")));
        Assert.Single(GraftTools.LostInputs(scaffold, Vi("<Call target=\"A.lvlib:Go.vi\" uid=\"7\" inputs=\"\"/>")));
    }
}
