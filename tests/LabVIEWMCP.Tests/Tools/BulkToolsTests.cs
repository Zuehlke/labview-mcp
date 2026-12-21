using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The composed generate sequence on the pylabview route, with the composer and LabVIEW answered by
/// the test (PyLabviewStandIn). What is worth testing without LabVIEW is the CONTROL FLOW: a
/// composite tool must not carry on past a failed step. The steps after a composition are in
/// <see cref="GenerateViOnPylabviewTests"/>; NI's route (validate, loaded subVIs, the RPC order) went
/// with NI's service on 2026-12-21 (docs/grpc-removal-plan.md).
/// </summary>
public class BulkGenerateViTests
{
    private static string CallerAixml(TempTree tree) => tree.Write("in.xml",
        """<VI _name="Caller.vi" description="Calls project code."><FreeLabel comment="c" uid="4200" uid_parent="root"/></VI>""");

    [Fact]
    public async Task A_refused_composition_is_reported_against_the_convert_step()
    {
        var lv = PyLabviewStandIn.Use();
        lv.OnCompose = (_, _) => PyLabviewStandIn.Refused("UNSUPPORTED: Node 'Frobnicate'");
        using var tree = new TempTree("lvai-bulk-generate");
        var vi = tree.PathOf("Out.vi");

        var result = await new BulkTools().GenerateViAsync(CallerAixml(tree), vi, measurePane: false);

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal("convert", Res.Str(result, "failedAtStep"));
        Assert.Contains("REFUSED", Res.Str(result, "note"));
        Assert.Equal(1, lv.Composes);
        Assert.False(File.Exists(vi));
    }
}

/// <summary>
/// The operations array of pylv_apply. Parsed into records BEFORE the extract runs, so that a
/// misspelling costs an error message rather than a half-applied bundle - which is why these tests
/// exist at all: the parse is the only part of that tool that can be wrong without a filesystem.
/// </summary>
public class BulkOperationParsingTests
{
    private const string Main = @"C:\b\Main.xml";
    private const string Heap = @"C:\b\Main_BDHb.xml";
    private const string Dir = @"C:\b";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("[]")]
    public void No_operations_means_inspect_only(string? json) =>
        Assert.Empty(BulkTools.Operation.ParseAll(json));

    [Fact]
    public void A_conpane_operation_drives_the_bundle_not_the_heap() =>
        Assert.Equal([Dir, "--pattern", "4815"],
            BulkTools.Operation.ParseAll("""[{"op":"conpane","pattern":4815}]""")[0]
                .Arguments(Main, Heap, Dir));

    [Fact]
    public void A_move_operation_passes_every_move_to_one_script_run() =>
        Assert.Equal([Dir, "--move=7=A", "--move=11=B"],
            BulkTools.Operation.ParseAll("""[{"op":"move","moves":{"A":7,"B":11}}]""")[0]
                .Arguments(Main, Heap, Dir));

    [Theory]
    [InlineData("""[{"op":"move"}]""")]
    [InlineData("""[{"op":"move","moves":{}}]""")]
    [InlineData("""[{"op":"move","moves":{"A":"seven"}}]""")]
    [InlineData("""[{"op":"move","moves":{"A":-1}}]""")]
    public void A_move_without_whole_slot_numbers_is_refused(string json) =>
        Assert.Throws<ArgumentException>(() => BulkTools.Operation.ParseAll(json));

    [Fact]
    public void A_retarget_takes_both_xml_files_and_an_optional_path() =>
        Assert.Equal([Main, Heap, "Old.vi", "New.vi", "--path", @"C:\d\New.vi"],
            BulkTools.Operation.ParseAll(
                """[{"op":"retarget","from":"Old.vi","to":"New.vi","path":"C:\\d\\New.vi"}]""")[0]
                .Arguments(Main, Heap, Dir));

    [Fact]
    public void A_retarget_without_a_path_rewrites_only_the_last_segment() =>
        Assert.Equal([Main, Heap, "Old.vi", "New.vi"],
            BulkTools.Operation.ParseAll(
                """[{"op":"retarget","from":"Old.vi","to":"New.vi"}]""")[0]
                .Arguments(Main, Heap, Dir));

    [Fact]
    public void Place_labels_carries_side_and_gap_only_when_they_are_given()
    {
        Assert.Equal([Heap, "--place", "9001:130"],
            BulkTools.Operation.ParseAll("""[{"op":"placeLabels","place":"9001:130"}]""")[0]
                .Arguments(Main, Heap, Dir));

        Assert.Equal([Heap, "--place", "9001:130", "--side", "below", "--gap", "30"],
            BulkTools.Operation.ParseAll(
                """[{"op":"placeLabels","place":"9001:130","side":"below","gap":30}]""")[0]
                .Arguments(Main, Heap, Dir));
    }

    [Fact]
    public void The_order_written_is_the_order_applied() =>
        Assert.Equal(["retarget", "placeLabels", "conpane"],
            BulkTools.Operation.ParseAll("""
                [{"op":"retarget","from":"A.vi","to":"B.vi"},
                 {"op":"placeLabels","place":"1:2"},
                 {"op":"conpane","pattern":4815}]
                """).Select(o => o.Op));

    /// <summary>
    /// Only the two diagram edits need a heap. conpane rewrites the connector pane, which lives in
    /// the main resource - so a VI with no block diagram can still have its pattern repaired.
    /// </summary>
    [Fact]
    public void Only_the_diagram_edits_need_a_diagram_heap()
    {
        Assert.False(BulkTools.Operation.ParseAll(
            """[{"op":"conpane","pattern":4815}]""")[0].NeedsSingleHeap);
        Assert.True(BulkTools.Operation.ParseAll(
            """[{"op":"retarget","from":"A.vi","to":"B.vi"}]""")[0].NeedsSingleHeap);
        Assert.True(BulkTools.Operation.ParseAll(
            """[{"op":"placeLabels","place":"1:2"}]""")[0].NeedsSingleHeap);
    }

    [Theory]
    // Not JSON at all, and not an array - both easy to send and both silent if waved through.
    [InlineData("not json", "not valid JSON")]
    [InlineData("""{"op":"conpane","pattern":4815}""", "must be a JSON ARRAY")]
    [InlineData("[3]", "is not an object")]
    [InlineData("""[{"pattern":4815}]""", "has no \"op\"")]
    // A near miss on the op name, which is what a typo actually looks like.
    [InlineData("""[{"op":"conpain","pattern":4815}]""", "which this build does not know")]
    // Each operation's own required field, named rather than defaulted.
    [InlineData("""[{"op":"conpane"}]""", "needs \"pattern\"")]
    [InlineData("""[{"op":"retarget","from":"A.vi"}]""", "needs \"to\"")]
    [InlineData("""[{"op":"placeLabels"}]""", "needs \"place\"")]
    [InlineData("""[{"op":"placeLabels","place":"1:2","side":"left"}]""", "auto, above or below")]
    public void A_bad_operation_is_named_before_anything_is_touched(string json, string expected) =>
        Assert.Contains(expected,
            Assert.Throws<ArgumentException>(() => BulkTools.Operation.ParseAll(json)).Message);
}

/// <summary>
/// The pane verdict as NUMBERS beside the prose. <see cref="BulkTools"/> gates on these, so a
/// count that disagrees with the text it ships with would turn a defective pane into a pass.
/// </summary>
public class PaneVerdictTests
{
    // Pattern 4833's slot geometry - the shape this station's DefaultConPane produces.
    private static string Bounds4833 =>
        ConnectorPaneGeometryTests.BoundsXml(ConnectorPaneGeometryTests.Pattern4833);

    /// <summary>The 4815 index set on a 4833 pane: two inputs on the output edge.</summary>
    private static readonly ConnectorPane.Terminal[] AsShipped =
    [
        new("TDMS File Path", false, 11),
        new("Waveforms", false, 10),
        new("error in (no error)", false, 8),
        new("CSV File Path", true, 3),
        new("error out", true, 0),
    ];

    private static readonly ConnectorPane.Terminal[] Corrected =
    [
        new("TDMS File Path", false, 0),
        new("Waveforms", false, 5),
        new("error in (no error)", false, 11),
        new("CSV File Path", true, 4),
        new("error out", true, 15),
    ];

    [Fact]
    public void A_clean_pane_counts_zero_and_says_so()
    {
        var verdict = PaneTools.RenderVerdict(@"C:\p\Ok.vi", 4833, Bounds4833,
            Corrected);

        Assert.True(verdict.Measured);
        Assert.True(verdict.Clean);
        Assert.Equal(0, verdict.Violations);
        Assert.Contains("Nothing to change", verdict.Text);
    }

    [Fact]
    public void A_breached_pane_counts_what_its_own_text_reports()
    {
        var verdict = PaneTools.RenderVerdict(@"C:\p\Bad.vi", 4833, Bounds4833,
            AsShipped);

        Assert.True(verdict.Measured);
        Assert.False(verdict.Clean);
        Assert.Contains($"VERDICT: {verdict.Violations} violation(s), " +
                        $"{verdict.Warnings} warning(s).", verdict.Text);
    }

    /// <summary>
    /// An unmeasurable pane is neither pass nor fail, and must not be read as either. A caller
    /// that treated -1 as "no violations" would report a VI clean that nothing ever looked at.
    /// </summary>
    [Fact]
    public void An_unreadable_pane_is_not_a_pass()
    {
        var verdict = PaneTools.RenderVerdict(@"C:\p\Bad.vi", 4833, "not xml",
            Corrected);

        Assert.False(verdict.Measured);
        Assert.False(verdict.Clean);
        Assert.Equal(-1, verdict.Violations);
    }

    [Fact]
    public void Render_still_answers_with_exactly_the_verdict_text() =>
        Assert.Equal(
            PaneTools.RenderVerdict(@"C:\p\Ok.vi", 4833, Bounds4833, Corrected).Text,
            PaneTools.Render(@"C:\p\Ok.vi", 4833, Bounds4833, Corrected));
}

/// <summary>
/// The batch generator's per-entry verdict. It has exactly one job: never call an entry generated
/// when this run did not generate it.
/// </summary>
public class BulkGenerateVisVerdictTests
{
    private static System.Text.Json.Nodes.JsonObject Answer(string json) =>
        (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(json)!;

    [Fact]
    public void A_stale_file_from_an_earlier_run_does_not_count()
    {
        // The defect this pins: LabVIEW went down mid-batch, nothing was validated, and every
        // target happened to exist from a previous run - so `viExistsNow` was true for all six and
        // the summary read `generated: 6, failed: 0`.
        var dead = Answer("""
            {"ok":false,"failedAtStep":"validate","viExistsNow":true,"viBytes":4939}
            """);

        Assert.False(BulkTools.CountsAsGenerated(dead));
    }

    [Fact]
    public void A_clean_generation_counts()
    {
        Assert.True(BulkTools.CountsAsGenerated(
            Answer("""{"ok":true,"failedAtStep":null,"viExistsNow":true}""")));
    }

    [Fact]
    public void A_pane_violation_counts_because_the_file_was_written()
    {
        // lvai_generate_vi says so in those words: ok false with failedAtStep connectorPane still
        // means the .vi was written and it is the pane that needs another pass.
        Assert.True(BulkTools.CountsAsGenerated(Answer("""
            {"ok":false,"failedAtStep":"connectorPane","viExistsNow":true,"paneViolations":2}
            """)));
    }

    [Fact]
    public void A_pane_violation_is_written_but_not_ok()
    {
        // the branch test of 2026-12-15: the batch answered ok true over this entry's ok false
        var pane = Answer("""{"ok":false,"failedAtStep":"connectorPane","viExistsNow":true,"paneViolations":1}""");
        Assert.True(BulkTools.CountsAsGenerated(pane));
        Assert.False(BulkTools.EntryOk(pane));
        Assert.True(BulkTools.EntryOk(Answer("""{"ok":true,"failedAtStep":null,"viExistsNow":true}""")));
    }

    [Fact]
    public void A_pane_step_that_wrote_nothing_does_not_count()
    {
        Assert.False(BulkTools.CountsAsGenerated(Answer("""
            {"ok":false,"failedAtStep":"connectorPane","viExistsNow":false}
            """)));
    }

    [Fact]
    public void An_unparseable_answer_does_not_count()
    {
        Assert.False(BulkTools.CountsAsGenerated(null));
    }
}
