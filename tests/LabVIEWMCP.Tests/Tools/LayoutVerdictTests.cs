using System.Text.Json.Nodes;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// `laidOut` / `notLaidOut` at the top of a generate or client convert answer (2026-12-08). A
/// user's generated diagram had the composer's constant tidy and none of our layout - and no
/// answer said so above a step's note: a failed layout kept `ok` true, cleanUpDiagram false and a
/// client's own lvai_convert_aixml_to_vi skipped it in silence.
/// </summary>
public sealed class LayoutVerdictTests
{
    private static JsonObject Answer(params JsonObject[] steps) => new()
    {
        ["ok"] = true,
        ["viExistsNow"] = true,
        ["steps"] = new JsonArray([.. steps.Select(s => (JsonNode)s)]),
    };

    private static JsonObject Verdict(JsonObject answer, bool asked = true, bool openVI = false) =>
        (JsonObject)JsonNode.Parse(BulkTools.WithLayoutVerdict(answer.ToJsonString(), asked, openVI))!;

    [Fact]
    public void A_laid_out_VI_says_so_and_nothing_else()
    {
        var o = Verdict(Answer(new JsonObject { ["step"] = "cleanUpDiagram", ["ok"] = true }));
        Assert.True(o["laidOut"]!.GetValue<bool>());
        Assert.Null(o["notLaidOut"]);
    }

    /// <summary>Issue #290: which of several same-named VIs a bare Call links is said at the top.</summary>
    [Fact]
    public void An_ambiguous_call_is_named_at_the_top()
    {
        var o = Verdict(Answer(
            new JsonObject { ["step"] = "convert", ["answer"] = new JsonObject { ["composerReport"] =
                new JsonArray("Control 'x' <- y", "WARNING: ambiguous call: 'Twin.vi' is the name of 2 VIs") } },
            new JsonObject { ["step"] = "cleanUpDiagram", ["ok"] = true }));
        Assert.Equal("'Twin.vi' is the name of 2 VIs", Assert.Single(o["ambiguousCalls"]!.AsArray())!.GetValue<string>());
        Assert.Null(Verdict(Answer())["ambiguousCalls"]);
    }

    [Fact]
    public void A_structure_moved_whole_is_named_at_the_top()
    {
        var o = Verdict(Answer(new JsonObject
        {
            ["step"] = "cleanUpDiagram", ["ok"] = true,
            ["structuresKeptAsTheyAre"] = new JsonArray("InPlaceElementStructure 3:1"),
        }));
        Assert.True(o["laidOut"]!.GetValue<bool>());
        Assert.Equal("InPlaceElementStructure 3:1", o["contentsNotLaidOut"]!["structures"]![0]!.GetValue<string>());

        o = Verdict(Answer(new JsonObject { ["step"] = "cleanUpDiagram", ["ok"] = true, ["structuresKeptAsTheyAre"] = new JsonArray() }));
        Assert.Null(o["contentsNotLaidOut"]);
    }

    [Fact]
    public void A_failed_layout_is_named_at_the_top_and_ok_stays()
    {
        var o = Verdict(Answer(new JsonObject
        {
            ["step"] = "cleanUpDiagram", ["ok"] = false, ["note"] = "Our layout did not finish (x).",
        }));
        Assert.False(o["laidOut"]!.GetValue<bool>());
        Assert.Equal("layoutFailed", o["notLaidOut"]!["reason"]!.GetValue<string>());
        Assert.Contains("lvai_layout_diagram", o["notLaidOut"]!["note"]!.GetValue<string>());
        Assert.True(o["ok"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(false, false, "notAsked")]
    [InlineData(true, true, "openVI")]
    [InlineData(true, false, "skipped")]
    public void A_layout_that_never_ran_names_why(bool asked, bool openVI, string reason)
    {
        var o = Verdict(Answer(new JsonObject { ["step"] = "convert" }), asked, openVI);
        Assert.False(o["laidOut"]!.GetValue<bool>());
        Assert.Equal(reason, o["notLaidOut"]!["reason"]!.GetValue<string>());
    }

    [Fact]
    public void A_DQMH_main_left_alone_is_named_as_such()
    {
        var o = Verdict(Answer(new JsonObject { ["step"] = "cleanUpDiagram", ["ok"] = true, ["skipped"] = true }));
        Assert.Equal("dqmhMain", o["notLaidOut"]!["reason"]!.GetValue<string>());
    }

    [Fact]
    public void Nothing_is_added_when_no_VI_was_written()
    {
        var answer = new JsonObject { ["ok"] = false, ["viExistsNow"] = false }.ToJsonString();
        Assert.Equal(answer, BulkTools.WithLayoutVerdict(answer, true, false));
    }

    [Fact]
    public void A_client_convert_says_the_diagram_is_not_laid_out()
    {
        var o = (JsonObject)JsonNode.Parse(AixmlTools.WithNotLaidOut(
            new JsonObject { ["ok"] = true, ["viExistsNow"] = true }.ToJsonString()))!;
        Assert.False(o["laidOut"]!.GetValue<bool>());
        Assert.Equal("convertOnly", o["notLaidOut"]!["reason"]!.GetValue<string>());

        var refused = new JsonObject { ["ok"] = false, ["viExistsNow"] = false }.ToJsonString();
        Assert.Equal(refused, AixmlTools.WithNotLaidOut(refused));
    }
}
