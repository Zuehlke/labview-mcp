using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// Issue #251: lvai_generate_vi over an existing VI composed it on the station's DefaultConPane, so
/// a subVI on another pattern broke every caller ("Bad linkage to subVI") with no conIdx moved. The
/// AIXML is the issue's own. The pylabview cases skip without the bundled interpreter.
/// </summary>
public sealed class GenerateKeepsPaneTests
{
    private static string PassThrough(int x = 11) => $"""
        <VI _name="Pass Through.vi" description="Passes x and the error cluster through unchanged.">
          <Control _name="x" conIdx="{x}" connection="required" outputs="value:4201.value" type="double" uid="4201" uid_parent="root" value="0"/>
          <Control _name="error in" conIdx="8" connection="recommended" outputs="value:4202.value" type="cluster{"{"}bool.status,int32.code,string.source{"}"}" uid="4202" uid_parent="root" value="[false,0,]"/>
          <Indicator _name="x out" conIdx="3" connection="recommended" inputs="value:4201.value" type="double" uid="4203" uid_parent="root" value="0"/>
          <Indicator _name="error out" conIdx="0" connection="recommended" inputs="value:4202.value" type="cluster{"{"}bool.status,int32.code,string.source{"}"}" uid="4204" uid_parent="root" value="[false,0,]"/>
        </VI>
        """;

    private static async Task<(JsonObject Answer, int? Pattern)> GenerateAsync(
        LvaiTestServer server, string vi, string aixml, int? panePattern = null)
    {
        var xml = server.TempPath("in.xml");
        await File.WriteAllTextAsync(xml, aixml);
        var tools = new BulkTools(server.Connection);
        var answer = Res.Obj(await tools.GenerateViAsync(xml, vi, panePattern: panePattern,
            measureDiagram: false, backend: AixmlBackend.PyLabview));
        Assert.True(File.Exists(vi), answer.ToJsonString());
        return (answer, (await PaneTools.MeasureWithPylabviewAsync(vi, 60, default)).Pattern);
    }

    [Fact]
    public async Task A_regenerated_VI_keeps_its_pattern_and_a_new_one_does_not_claim_to()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await using var server = await LvaiTestServer.StartAsync();
        var vi = server.TempPath("Pass Through.vi");

        var (first, pattern) = await GenerateAsync(server, vi, PassThrough(), 4815);
        Assert.Equal(4815, pattern);
        Assert.False(first.ContainsKey("panePatternKept"));
        Assert.False(first.ContainsKey("panePatternChanged"));

        var (again, kept) = await GenerateAsync(server, vi, PassThrough());
        Assert.Equal(4815, kept);
        Assert.Equal(4815, again["panePatternKept"]!.GetValue<int>());
        Assert.Equal(0, again["paneViolations"]!.GetValue<int>());
        Assert.False(again.ContainsKey("panePatternChanged"));
    }

    [Theory]
    [InlineData(4833, 11)]   // asked for
    [InlineData(null, 15)]   // a conIdx past 4815's slots: the composer picks a larger pattern
    public async Task A_pattern_that_changes_all_the_same_is_reported_with_its_callers(int? asked, int x)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await using var server = await LvaiTestServer.StartAsync();
        var vi = server.TempPath("Pass Through.vi");
        await GenerateAsync(server, vi, PassThrough(), 4815);
        // link info names a callee as a length byte and the name: all the byte search reads
        var caller = Path.Combine(Path.GetDirectoryName(vi)!, "Use Pass Through.vi");
        await File.WriteAllTextAsync(caller, "xx" + (char)Path.GetFileName(vi).Length + Path.GetFileName(vi));

        var (answer, _) = await GenerateAsync(server, vi, PassThrough(x), asked);

        var changed = answer["panePatternChanged"]!.AsObject();
        Assert.Equal(4815, changed["from"]!.GetValue<int>());
        Assert.Equal(4833, changed["to"]!.GetValue<int>());
        Assert.Equal([caller], changed["possibleCallers"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Contains("Bad linkage", changed["warning"]!.GetValue<string>());
        Assert.False(answer.ContainsKey("panePatternKept"));
    }

    /// <summary>Re-indexing is the advice for a NEW VI only: a caller binds by slot.</summary>
    [Fact]
    public async Task An_existing_VI_is_not_told_to_re_index_its_terminals()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await using var server = await LvaiTestServer.StartAsync();
        var vi = server.TempPath("Pass Through.vi");

        var (fresh, _) = await GenerateAsync(server, vi, PassThrough(), 4833);
        Assert.Equal("connectorPane", fresh["failedAtStep"]!.GetValue<string>());
        Assert.Contains("write them into the AIXML", fresh["note"]!.GetValue<string>());

        var (again, _) = await GenerateAsync(server, vi, PassThrough());
        Assert.Equal("connectorPane", again["failedAtStep"]!.GetValue<string>());
        Assert.Contains("do NOT write", again["note"]!.GetValue<string>());
        Assert.Contains("BREAKS every caller", again["paneCallers"]!["warning"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("<conPane class=\"conPane\" uid=\"21\"><conId>4815</conId><cons elements=\"12\"></cons></conPane>", 4815, false)]
    [InlineData("<conPane><conId>4811</conId><permutation>00000003</permutation><cons elements=\"8\"/></conPane>", 4811, true)]
    [InlineData("<conPane><conId>4833</conId></conPane>", null, false)]
    [InlineData("<root/>", null, false)]
    public void The_pattern_is_read_from_the_front_panel_heap(string heap, int? pattern, bool rotated) =>
        Assert.Equal((pattern, rotated), BulkTools.PaneOf(heap));

    /// <summary>A step that failed before anything was written left the old file, and its pane.</summary>
    [Fact]
    public void A_generation_that_wrote_nothing_reports_no_pane()
    {
        var answer = """{"ok":false,"failedAtStep":"check","viExistsNow":true,"steps":[{"step":"check","errorCode":1}]}""";
        Assert.Equal(answer, BulkTools.WithPreviousPane(answer, @"C:\x\A.vi",
            new BulkTools.PreviousVi(Pattern: 4815), 4815));
    }
}
