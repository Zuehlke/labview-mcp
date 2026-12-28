using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_edit_vi (2026-12-27): an edited AIXML export written into the ORIGINAL file, and a regeneration only where that is
/// refused. What the patch itself does is in PatchEditTests; here the tool's sequence. SKIPS without the bundled interpreter.
/// </summary>
[Collection("StaleInMemoryGuard")]
public sealed class EditViToolTests : IDisposable
{
    private const string Probe = """
        <VI _name="Probe.vi" description="Probe.">
          <Control _name="x" type="double" uid="4201" uid_parent="root" value="0" outputs="value:4201.v"/>
          <Constant type="double" uid="4203" uid_parent="root" value="2" outputs="value:4203.v"/>
          <Node _name="Multiply" uid="4240" uid_parent="root" inputs="x:4201.v,y:4203.v" outputs="x*y:4240.p"/>
          <Indicator _name="out" type="double" uid="4241" uid_parent="root" value="0" inputs="value:4240.p"/>
          <Indicator _name="spare" type="double" uid="4242" uid_parent="root" value="0" inputs="value:4201.v"/>
          <FreeLabel comment="Twice x" uid="4250" uid_parent="root"/>
        </VI>
        """;

    private readonly TempTree _tree = new("edit-vi");
    private readonly Dictionary<string, (string, bool)> _held = new(StringComparer.OrdinalIgnoreCase);

    public EditViToolTests()
    {
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(_held);
        DiagramEditTools.ReadExecState = _ => Task.FromResult<ExecStateReading?>(null);
        DiagramEditTools.LabViewPids = () => [];
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        DiagramEditTools.ReadExecState = null;
        DiagramEditTools.LabViewPids = null;
        _tree.Dispose();
    }

    private string Vi => _tree.PathOf("Probe.vi");

    /// <summary>The probe composed and exported, the export edited; null without the interpreter.</summary>
    private async Task<string?> EditedAsync(Action<XElement> edit)
    {
        if (AixmlComposer.Locate(out _) is not { } setup || StatusTools.ScriptsDirectory() is null) return null;
        Assert.True((await AixmlComposer.ComposeAsync(setup, _tree.Write("probe.xml", Probe), Vi, [], 120, default)).Written);
        var doc = await ExportAsync();
        edit(doc.Root!);
        var xml = _tree.PathOf("want.xml");
        doc.Save(xml, SaveOptions.DisableFormatting);
        return xml;
    }

    private async Task<XDocument> ExportAsync()
    {
        var xml = _tree.PathOf("export.xml");
        Assert.True((await AixmlComposer.ReadAsync(AixmlComposer.Locate(out _)!, Vi, xml, 120, default)).Written);
        return XDocument.Load(xml, LoadOptions.PreserveWhitespace);
    }

    private static XElement Named(XElement vi, string name) => vi.Descendants().Single(e => e.Attribute("_name")?.Value == name);

    private static void AddRoot(XElement vi) => vi.Add(
        XElement.Parse("<Node _name=\"Square Root\" uid=\"root_node\" uid_parent=\"root\" inputs=\"x:"
                       + Named(vi, "Multiply").Attribute("outputs")!.Value.Split(':')[1] + "\" outputs=\"sqrt(x):root_node.r\"/>"),
        XElement.Parse("<Indicator _name=\"root\" type=\"double\" uid=\"root_out\" uid_parent=\"root\" value=\"0\" inputs=\"value:root_node.r\"/>"));

    [Fact]
    public async Task An_edit_with_its_comment_and_description_goes_into_the_original()
    {
        // symbolic uids for the new elements, as lvai_generate_vi takes them
        if (await EditedAsync(vi =>
            {
                AddRoot(vi);
                vi.Elements("FreeLabel").Single().SetAttributeValue("comment", "Twice x and its root");
                vi.SetAttributeValue("description", "Doubles x\nand takes the root.");
                Named(vi, "x").SetAttributeValue("description", "The input.");
            }) is not { } xml) return;
        var version = SaveVersions.Of(Vi);

        var answer = Res.Obj(await new DiagramEditTools().EditViAsync(Vi, xml));

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("patched", answer["route"]!.GetValue<string>());
        Assert.True(answer["verified"]!.GetValue<bool>());
        Assert.True(File.Exists(answer["backupPath"]!.GetValue<string>()));
        Assert.Equal(version, SaveVersions.Of(Vi));
        var after = (await ExportAsync()).Root!;
        Assert.Equal("4240", Named(after, "Multiply").Attribute("uid")!.Value);
        Assert.Contains("4240.", Named(after, "Square Root").Attribute("inputs")!.Value);
        Assert.Equal("The input.", Named(after, "x").Attribute("description")!.Value);
        Assert.Equal("Twice x and its root", after.Elements("FreeLabel").Single().Attribute("comment")!.Value);
        Assert.StartsWith("Doubles x", after.Attribute("description")!.Value);
        Assert.EndsWith("and takes the root.", after.Attribute("description")!.Value);
    }

    [Fact]
    public async Task What_cannot_be_written_in_is_regenerated_with_the_reason_and_a_backup()
    {
        if (await EditedAsync(vi => Named(vi, "spare").SetAttributeValue("type", "int32")) is not { } xml) return;
        var before = await File.ReadAllBytesAsync(Vi);

        var answer = Res.Obj(await new DiagramEditTools().EditViAsync(Vi, xml));

        Assert.Equal("regenerated", answer["route"]!.GetValue<string>());
        Assert.Equal("elementChanged", answer["notPatched"]!["kind"]!.GetValue<string>());
        Assert.Equal(before, await File.ReadAllBytesAsync(answer["backupPath"]!.GetValue<string>()));
        Assert.Equal("int32", Named((await ExportAsync()).Root!, "spare").Attribute("type")!.Value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Nothing_is_regenerated_unasked_or_in_a_dry_run(bool regenerate, bool dryRun)
    {
        if (await EditedAsync(vi => Named(vi, "spare").SetAttributeValue("type", "int32")) is not { } xml) return;
        var before = await File.ReadAllBytesAsync(Vi);

        var answer = Res.Obj(await new DiagramEditTools().EditViAsync(Vi, xml, regenerate, dryRun: dryRun));

        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal("elementChanged", answer["notPatched"]!["kind"]!.GetValue<string>());
        Assert.Equal(before, await File.ReadAllBytesAsync(Vi));
    }

    [Fact]
    public async Task A_dry_run_a_held_VI_and_an_unchanged_document_write_nothing()
    {
        if (await EditedAsync(AddRoot) is not { } xml) return;
        var before = await File.ReadAllBytesAsync(Vi);
        var tools = new DiagramEditTools();

        var plan = Res.Obj(await tools.EditViAsync(Vi, xml, dryRun: true));
        Assert.True(plan["ok"]!.GetValue<bool>(), plan.ToJsonString());
        Assert.Equal(2, plan["added"]!.GetValue<int>());

        await ExportAsync();
        Assert.Equal("nothingChanged", Res.Obj(await tools.EditViAsync(Vi, _tree.PathOf("export.xml")))["errorKind"]!.GetValue<string>());

        _held[Vi] = ("main", false);
        Assert.Equal("viInMemory", Res.Obj(await tools.EditViAsync(Vi, xml))["errorKind"]!.GetValue<string>());
        Assert.Equal(before, await File.ReadAllBytesAsync(Vi));
    }

    [Fact]
    public async Task A_fault_LabVIEW_would_accept_in_silence_is_named_before_anything_is_written()
    {
        if (await EditedAsync(vi => vi.Add(XElement.Parse(
                "<Constant type=\"double\" uid=\"90001\" uid_parent=\"77777\" value=\"1\" outputs=\"value:90001.v\"/>"))) is not { } xml) return;
        var before = await File.ReadAllBytesAsync(Vi);
        var answer = Res.Obj(await new DiagramEditTools().EditViAsync(Vi, xml));
        Assert.Equal("check", answer["errorKind"]!.GetValue<string>());
        Assert.Contains("77777", answer["detail"]!.ToJsonString());
        Assert.Equal(before, await File.ReadAllBytesAsync(Vi));
    }

    /// <summary>A patched file LabVIEW finds broken is a result, no reason to regenerate over it.</summary>
    [Fact]
    public async Task A_broken_result_is_reported_and_not_regenerated()
    {
        if (await EditedAsync(AddRoot) is not { } xml) return;
        DiagramEditTools.ReadExecState = _ => Task.FromResult<ExecStateReading?>(new ExecStateReading(0, "", 0, ""));
        var answer = Res.Obj(await new DiagramEditTools().EditViAsync(Vi, xml));
        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal("patched", answer["route"]!.GetValue<string>());
        Assert.False(answer.ContainsKey("notPatched"));
    }

    /// <summary>The verdict's own control: the ORIGINAL file does not pass as the edited one.</summary>
    [Fact]
    public async Task The_check_finds_a_file_that_does_not_hold_the_edit()
    {
        if (await EditedAsync(AddRoot) is not { } xml) return;
        var setup = AixmlComposer.Locate(out _)!;
        var now = SymbolicUids.Prepare(xml).PathForLabview;
        await ExportAsync();
        _tree.Write("spec.json", new JsonObject { ["was"] = _tree.PathOf("export.xml"), ["now"] = now }.ToJsonString());
        var answer = _tree.Write("answer.json", """{"fresh": []}""");
        var extract = Res.Obj(await new PyLabviewTools().ExtractAsync(Vi, _tree.PathOf("bundle"), annotate: false, 120, default));

        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(StatusTools.ScriptsDirectory()!, DiagramEditTools.EditScript),
            ["--check", extract["mainXml"]!.GetValue<string>(), answer, Vi], 120, default);

        Assert.True(run.ExitCode == 0, run.StdErr);
        var verdict = Res.Obj(run.StdOut);
        Assert.False(verdict["verified"]!.GetValue<bool>());
        Assert.Contains("Square Root", verdict["missing"]!.ToJsonString());
    }

    /// <summary>An edit that carries only the VI element back: what the lines after it say stays as it is.</summary>
    [Fact]
    public async Task Lines_missing_after_the_VI_change_nothing_and_are_named()
    {
        if (await EditedAsync(AddRoot) is not { } xml) return;
        var text = await File.ReadAllTextAsync(xml);
        await File.WriteAllTextAsync(xml, text[..(text.IndexOf("</VI>", StringComparison.Ordinal) + 5)]);
        var answer = Res.Obj(await new DiagramEditTools().EditViAsync(Vi, xml));
        Assert.Equal("patched", answer["route"]!.GetValue<string>());
        Assert.Contains("lines after </VI>", answer["warnings"]!.AsArray().Single()!.GetValue<string>());
    }
}
