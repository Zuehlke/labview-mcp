using System.Text.Json.Nodes;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The closing step of three measured builds (docs/cold-build-three-apps-1.md): what it lists, what it
/// leaves out, and that its new runner does not wait for LabVIEW.
/// </summary>
public sealed class ClosingStepTests
{
    [Fact]
    public void Items_added_in_the_file_stand_before_those_LabVIEW_added()
    {
        var routed = JsonNode.Parse("""{"itemsAdded":[{"name":"A.lvclass"}],"projectEntriesToRemove":["A.lvclass"]}""")!.AsObject();
        LibraryTools.AddFiledItems(routed, JsonNode.Parse(
            """{"itemsAdded":["One.vi","Two.vi"],"projectEntriesToRemove":["One.vi"]}""")!.AsObject());

        Assert.Equal(["One.vi", "Two.vi", "A.lvclass"], routed["itemsAdded"]!.AsArray().Select(n => (string)n!["name"]!));
        Assert.Equal(["One.vi", "A.lvclass"], routed["projectEntriesToRemove"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(2, (int)routed["addedInFile"]!);
    }

    [Fact]
    public void A_broken_caller_in_Scratch_is_counted_and_any_other_is_named()
    {
        var entry = new JsonObject
        {
            ["callersLeftBroken"] = new JsonArray(@"C:\b\Scratch\Harness.vi", @"C:\b\Main.vi", @"C:\b\Scratchy\X.vi"),
        };
        FinishBuildTools.ByProductsApart(entry, @"C:\b");
        Assert.Equal([@"C:\b\Main.vi", @"C:\b\Scratchy\X.vi"], entry["callersLeftBroken"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(1, (int)entry["scratchLeftBroken"]!);
    }

    [Fact]
    public void Only_by_products_left_broken_leave_no_list()
    {
        var entry = new JsonObject { ["callersLeftBroken"] = new JsonArray(@"C:\b\Scratch\Harness.vi") };
        FinishBuildTools.ByProductsApart(entry, @"C:\b");
        Assert.False(entry.ContainsKey("callersLeftBroken"));
    }

    [Fact]
    public void A_generated_runners_composer_report_is_left_out_and_the_other_steps_are_kept()
    {
        var steps = JsonNode.Parse("""
            [{"step":"project","ok":true},
             {"step":"generate","answer":{"ok":true,"steps":[{"step":"convert","answer":{"composerReport":["a line"]}}]}}]
            """)!.AsArray();
        var slim = TestTools.WithoutTheGeneration(steps);
        Assert.Equal(2, slim.Count);
        Assert.True((bool)slim[0]!["ok"]!);
        Assert.DoesNotContain("composerReport", slim.ToJsonString());
        Assert.True((bool)slim[1]!["answer"]!["ok"]!);
    }
}
