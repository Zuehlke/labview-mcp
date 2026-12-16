using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_add_event_frame (gap report 2026-12-14, item 3.2). The LabVIEW step was measured end to
/// end on 2026-12-15 - a copy of Caraya's Test Properties Report (Events).vi took a frame for two
/// of its cluster's unhandled events with both pass-throughs and stayed executable - and is not
/// repeated here: these cases cover the file side (Python\test_event_frame_plan.py) and how the
/// tool reads its arguments and the helper's answer.
/// </summary>
public sealed class EventFrameToolTests
{
    [Fact]
    public async Task The_plan_resolves_events_tunnels_and_refusals_from_the_file()
    {
        var bundle = PyLabview.Locate();
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_event_frame_plan.py");
        if (bundle is null) return;

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 180, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }

    [Theory]
    [InlineData("""["A.B","C"]""", "A.B|C")]
    [InlineData("Account Manager Request Events.Stop Module", "Account Manager Request Events.Stop Module")]
    [InlineData("  <A.B>: User Event ", "<A.B>: User Event")]
    public void Events_are_a_json_array_or_one_name(string events, string expected) =>
        Assert.Equal(expected, string.Join("|", EventFrameTools.EventNames(events)!));

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("[1,")]
    public void No_name_is_no_events(string events) =>
        Assert.True(EventFrameTools.EventNames(events) is null or { Count: 0 });

    [Fact]
    public void A_selector_with_a_comma_crosses_as_labview_xml()
    {
        var xml = EventFrameTools.ArrayXml("Selectors", "String", [" \"A\", \"B\": Value Change ", " <X.Y>: User Event "]);

        Assert.Equal("<Array><Name>Selectors</Name><Dimsize>2</Dimsize>"
                     + "<String><Name></Name><Val> &quot;A&quot;, &quot;B&quot;: Value Change </Val></String>"
                     + "<String><Name></Name><Val> &lt;X.Y&gt;: User Event </Val></String></Array>", xml);
    }

    [Fact]
    public void An_empty_array_keeps_a_template_element() =>
        Assert.Equal("<Array><Name>Pass From</Name><Dimsize>0</Dimsize><I32><Name></Name><Val>0</Val></I32></Array>",
                     EventFrameTools.ArrayXml("Pass From", "I32", []));

    private static JsonObject Values(int matches, (bool, int)? set = null, (bool, int)? save = null)
    {
        static JsonObject Err((bool S, int C) e) => new() { ["value"] = new JsonObject { ["status"] = e.S, ["code"] = e.C, ["source"] = "x" } };
        return new JsonObject
        {
            ["matches"] = new JsonObject { ["value"] = matches },
            ["structures"] = new JsonObject { ["value"] = 2 },
            ["new frame"] = new JsonObject { ["value"] = 5 },
            ["selectors after"] = new JsonObject { ["value"] = new JsonArray(" Timeout ") },
            ["set error"] = Err(set ?? (false, 0)),
            ["wire error"] = Err((false, 0)),
            ["save error"] = Err(save ?? (false, 0)),
            ["error out"] = Err((false, 0)),
        };
    }

    [Fact]
    public void The_helper_outcome_names_the_step_that_stopped_it()
    {
        Assert.Equal((null, true, 5), Shape(EventFrameTools.HelperOutcome(Values(1))));
        Assert.Equal(("structureNotFound", false, null), Shape(EventFrameTools.HelperOutcome(Values(0))));
        Assert.Equal(("structureNotFound", false, null), Shape(EventFrameTools.HelperOutcome(Values(2))));
        Assert.Equal(("setHandledEventsFailed", false, null), Shape(EventFrameTools.HelperOutcome(Values(1, set: (true, 1)))));
        Assert.Equal(("notSaved", false, null), Shape(EventFrameTools.HelperOutcome(Values(1, save: (true, 1)))));
        Assert.Equal(("helperDidNotAnswer", false, null), Shape(EventFrameTools.HelperOutcome(null)));

        static (string?, bool, int?) Shape(EventFrameTools.Outcome o) => (o.Kind, o.Saved, o.NewFrame);
    }

    /// <summary>A front-panel event whose control LabVIEW does not have edits nothing.</summary>
    [Fact]
    public void An_event_the_panel_does_not_have_edits_nothing()
    {
        var values = Values(1);
        values["events found"] = new JsonObject { ["value"] = false };
        Assert.Equal("eventNotFound", EventFrameTools.HelperOutcome(values).Kind);
        values["events found"] = new JsonObject { ["value"] = true };
        Assert.Null(EventFrameTools.HelperOutcome(values).Kind);
        Assert.Equal(["A", "B"], EventFrameTools.Field(JsonNode.Parse("""[{"control":"A"},{"control":"B"}]"""), "control"));
    }

    [Fact]
    public void The_plan_line_is_the_last_json_line()
    {
        var plan = EventFrameTools.ParsePlan("note: a typedef\n{\"ok\": true, \"after\": 3}\n");

        Assert.Equal(3, plan!["after"]!.GetValue<int>());
        Assert.Null(EventFrameTools.ParsePlan("Traceback ..."));
    }

    /// <summary>The helper ships, and the planner is the script the tool names.</summary>
    [Fact]
    public void The_helper_and_the_planner_are_where_the_tool_looks()
    {
        Assert.True(File.Exists(Path.Combine(RepoTree.Root, "scripts", EventFrameTools.HelperAixmlFileName)));
        Assert.True(File.Exists(Path.Combine(RepoTree.Root, "scripts", EventFrameTools.PlanScript)));
    }
}
