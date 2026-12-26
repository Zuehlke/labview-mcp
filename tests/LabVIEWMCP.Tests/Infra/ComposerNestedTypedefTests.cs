using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A typedef that holds another typedef, and an ARRAY of a typedef, bound in the file (ATM run 41,
/// 2026-12-25: both went to LabVIEW's Replace, and an array constant was refused). Job.ctl was
/// written by LabVIEW 2026 with its `Mode` bound to Mode.ctl. The format - the element holder, the
/// blank label, link flags 2048 on a link that is only nested - was read off VIs LabVIEW saved, and a
/// VI composed this way loaded executable and ran (docs/typedef-constants.md §3e). SKIPS without the
/// composer or the bundled interpreter.
/// </summary>
public sealed class ComposerNestedTypedefTests : IDisposable
{
    private const string Mode = "uint16{Off,Run,Pause}";
    private const string Job = "cluster{uint16{Off,Run,Pause}.Mode,string.Name,int32.Count}";
    private static readonly string Fixtures =
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "nested-typedef");

    private readonly string _dir = Directory.CreateTempSubdirectory("nestedtd").FullName;

    public ComposerNestedTypedefTests()
    {
        foreach (var name in new[] { "Mode.ctl", "Job.ctl" })
            File.Copy(Path.Combine(Fixtures, name), Path.Combine(_dir, name));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Ctl(string name) => Path.Combine(_dir, name).Replace("\\", "\\5C", StringComparison.Ordinal);

    private async Task<AixmlComposer.Result?> ComposeAsync(string body)
    {
        if (AixmlComposer.Locate(out _) is not { } setup || PyLabview.Locate() is null) return null;
        var xml = Path.Combine(_dir, "probe.xml");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"x\">{body}</VI>");
        return await AixmlComposer.ComposeAsync(setup, xml, Path.Combine(_dir, "Probe.vi"), [], 300, default);
    }

    /// <summary>Wired straight through: the constant, the control and the two indicators.</summary>
    private string Probe(string type, string ctl, string value) => $"""
        <Control _name="In" type="{type}" ctl="{ctl}" uid="4200" uid_parent="root" value="" outputs="value:4200.value"/>
        <Indicator _name="Out" type="{type}" ctl="{ctl}" uid="4201" uid_parent="root" value="" inputs="value:4200.value"/>
        <Constant _name="Const" type="{type}" ctl="{ctl}" uid="4202" uid_parent="root" value="{value}" outputs="value:4202.value"/>
        <Indicator _name="Const Out" type="{type}" ctl="{ctl}" uid="4203" uid_parent="root" value="" inputs="value:4202.value"/>
        """;

    /// <summary>
    /// Three constants of ONE label, as a state machine writes them (ATM run 44, 2026-12-25): each is bound
    /// on its own element, and the export names the typedef of each - until that day it named none of them,
    /// so an edit de-linked them in silence.
    /// </summary>
    [Fact]
    public async Task Constants_sharing_a_label_are_each_bound_and_each_read_back()
    {
        var body = string.Concat(Enumerable.Range(0, 3).Select(i => $"""
            <Constant _name="Mode" type="{Mode}" ctl="{Ctl("Mode.ctl")}" uid="{4200 + i}" uid_parent="root" value="{i}" outputs="value:{4200 + i}.value"/>
            <Indicator _name="Out {i}" type="{Mode}" ctl="{Ctl("Mode.ctl")}" uid="{4210 + i}" uid_parent="root" value="0" inputs="value:{4200 + i}.value"/>
            """));
        if (await ComposeAsync(body) is not { } result) return;
        Assert.True(result.Written, result.Message);
        Assert.Equal(3, result.Report.Count(r => r.StartsWith("typedefBound constant|Mode|", StringComparison.Ordinal)));

        var back = Path.Combine(_dir, "back.xml");
        Assert.True((await AixmlComposer.ReadAsync(AixmlComposer.Locate(out _)!, Path.Combine(_dir, "Probe.vi"), back, 120, default)).Written);
        var constants = XElement.Load(back).Elements("Constant").ToList();
        Assert.Equal(["0", "1", "2"], constants.Select(c => (string?)c.Attribute("value")).Order());
        Assert.All(constants, c => Assert.EndsWith("Mode.ctl", (string?)c.Attribute("ctl"), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Job, "Job.ctl", "[1,abc,7]")]
    [InlineData("array{" + Mode + "}", "Mode.ctl", "[1,2]")]
    [InlineData("array{" + Job + "}", "Job.ctl", "[[1,abc,7]]")]
    public async Task A_nested_or_array_typedef_is_bound_and_reads_back(string type, string ctl, string value)
    {
        if (await ComposeAsync(Probe(type, Ctl(ctl), value)) is not { } result) return;
        Assert.True(result.Written, result.Message);
        Assert.DoesNotContain(result.Report, r => r.StartsWith("typedefNotBound", StringComparison.Ordinal));

        var back = Path.Combine(_dir, "back.xml");
        Assert.True((await AixmlComposer.ReadAsync(AixmlComposer.Locate(out _)!, Path.Combine(_dir, "Probe.vi"), back, 120, default)).Written);
        var read = XElement.Load(back).Elements().Where(e => e.Attribute("_name") is not null).ToList();
        Assert.Equal(4, read.Count);
        Assert.All(read, e =>
        {
            Assert.EndsWith(ctl, (string?)e.Attribute("ctl"), StringComparison.Ordinal);
            Assert.Equal(type, ((string)e.Attribute("type")!).Replace(" ", "", StringComparison.Ordinal));
        });
    }

    /// <summary>LabVIEW marks a link that only another typedef holds with 2048 and a direct one with 0.</summary>
    [Fact]
    public async Task The_nested_typedefs_link_is_marked_as_nested()
    {
        if (await ComposeAsync(Probe(Job, Ctl("Job.ctl"), "[1,abc,7]")) is not { } result) return;
        Assert.True(result.Written, result.Message);
        var bundle = PyLabview.Locate()!;
        var xml = Path.Combine(_dir, "x", "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(xml)!);
        var run = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", Path.Combine(_dir, "Probe.vi"), "-m", xml], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);

        var flags = XDocument.Load(xml).Descendants().Where(e => e.Attribute("TypedLinkFlags") is not null)
            .Select(e => (Link: e.ToString() + e.Parent, Flags: (string)e.Attribute("TypedLinkFlags")!)).ToList();
        Assert.Contains(flags, f => f.Flags == "2048" && f.Link.Contains("Mode.ctl", StringComparison.Ordinal));
        Assert.Contains(flags, f => f.Flags == "0" && f.Link.Contains("Job.ctl", StringComparison.Ordinal));
    }

    /// <summary>A .ctl whose nested typedef is gone would be bound to nothing: left plain and named.</summary>
    [Fact]
    public async Task A_missing_nested_typedef_is_refused_by_name()
    {
        File.Delete(Path.Combine(_dir, "Mode.ctl"));
        if (await ComposeAsync(Probe(Job, Ctl("Job.ctl"), "[1,abc,7]")) is not { } result) return;
        Assert.True(result.Written, result.Message);
        Assert.Contains(result.Report, r => Regex.IsMatch(r, @"^typedefNotBound control\|In\|.*Mode\.ctl"));
    }

    // ---- ControlLook: what is left for LabVIEW, and the message for an unescaped path

    private string Constant(string type, string ctl) =>
        $"<VI _name=\"t.vi\" description=\"x\"><Constant _name=\"c\" type=\"{type}\" ctl=\"{ctl}\" value=\"\" uid=\"4200\" uid_parent=\"root\" outputs=\"value:\"/></VI>";

    [Fact]
    public void An_array_constant_keeps_its_ctl_for_the_composer()
    {
        var plan = ControlLook.Rewrite(Constant("array{" + Mode + "}", Ctl("Mode.ctl")), null, null, keepTypedefCtl: true);
        Assert.Null(plan.Refusal);
        Assert.True(Assert.Single(plan.Replacements).ArrayElement);
    }

    /// <summary>`\Ca` of a folder `Cafe` reads as the character CA, so the raw path names nothing.</summary>
    [Fact]
    public void A_path_with_raw_backslashes_is_answered_with_the_escaped_one()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Cafe"));
        var ctl = Path.Combine(_dir, "Cafe", "Mode.ctl");
        File.Copy(Path.Combine(_dir, "Mode.ctl"), ctl);
        var plan = ControlLook.Rewrite(Constant(Mode, ctl), null, null);
        Assert.NotNull(plan.Refusal);
        Assert.Contains($"ctl=\"{ctl.Replace("\\", "\\5C", StringComparison.Ordinal)}\"", plan.Refusal, StringComparison.Ordinal);
    }
}
