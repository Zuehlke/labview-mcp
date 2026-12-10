// =============================================================================
// FrameImagesTests.cs - issue 195: which frame each image of lvai_render_diagrams shows.
// =============================================================================
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// Measured 2026-12-10 with Fixtures\frame-images: an outer Case structure A (shown frame True)
/// holding Case B in its True frame and Case C in its False frame, each frame with its own
/// comment. LabVIEW's print wrote d1 = A False, d2 = C False (inside A False), d3 = B False
/// (inside the shown A True) - depth first over the heap, whose frames are kept False before
/// True, the shown frames getting no image. Composed.vi is the composer's file (structures
/// written into the nodeList), Saved.vi the same VI saved by LabVIEW (the nodeList holds only
/// uid references to the zPlaneList's definitions); both must read alike.
/// </summary>
public sealed class FrameImagesTests
{
    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "frame-images", name);

    [Theory]
    [InlineData("Composed.vi")]
    [InlineData("Saved.vi")]
    public async Task TheScriptNamesTheFramesInLabviewsImageOrder(string vi)
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var path = Fixture(vi);
        var run = await PyLabview.RunAsync(bundle,
            RepoTree.Path("scripts", "aixml-pylabview", RenderTools.FrameScript), [path], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var answer = JsonNode.Parse(run.StdOut)![path]!;
        var images = answer["images"]!.AsArray();
        Assert.Equal(4, images.Count);
        Assert.Equal(["4300", "4500", "4400"],
            images.Skip(1).Select(i => i!["structureUid"]!.GetValue<string>()));
        Assert.All(images.Skip(1), i => Assert.Equal("False", i!["selector"]!.GetValue<string>()));
        Assert.Equal("Case Structure False", images[2]!["path"]![0]!.GetValue<string>());
        Assert.Equal("Case Structure True", images[3]!["path"]![0]!.GetValue<string>());

        var shown = answer["shown"]!.AsArray();
        Assert.Equal(3, shown.Count);
        // C's shown frame is inside A's hidden False frame, so it is drawn in image 1
        Assert.Equal(1, shown.Single(s => s!["structureUid"]!.GetValue<string>() == "4500")!["drawnInImage"]!.GetValue<int>());
        Assert.Equal(0, shown.Single(s => s!["structureUid"]!.GetValue<string>() == "4400")!["drawnInImage"]!.GetValue<int>());
    }

    private static JsonNode Prediction() => JsonNode.Parse("""
        {"images": [{"image": 0, "path": []},
                    {"image": 1, "structure": "Event Structure", "frameIndex": 3, "selector": "\"Exit\": Value Change", "path": ["While Loop"]},
                    {"image": 2, "structure": "Case Structure", "frameIndex": 0, "selector": "False",
                     "path": ["While Loop", "Event Structure \"Exit\": Value Change"]}],
         "shown": [{"structure": "Event Structure", "frameIndex": 4, "selector": "\"Go\": Value Change",
                    "path": ["While Loop"], "drawnInImage": 0}]}
        """)!;

    [Fact]
    public void EachImageIsNamedAndTheShownFrameSaysWhereItIsDrawn()
    {
        var entry = new JsonObject();
        RenderTools.AttachFrames(entry, ["d.png", "d1.png", "d2.png"], Prediction());
        var frames = entry["frames"]!.AsArray();
        Assert.Equal("the top-level diagram", frames[0]!["shows"]!.GetValue<string>());
        Assert.Equal("Event Structure [3] \"Exit\": Value Change", frames[1]!["shows"]!.GetValue<string>());
        Assert.Equal("While Loop", frames[1]!["in"]!.GetValue<string>());
        Assert.Equal("d2.png", frames[2]!["file"]!.GetValue<string>());
        Assert.Equal("While Loop > Event Structure \"Exit\": Value Change", frames[2]!["in"]!.GetValue<string>());
        var shown = Assert.Single(entry["shownFrames"]!.AsArray());
        Assert.Equal("Event Structure [4] \"Go\": Value Change", shown!["shows"]!.GetValue<string>());
        Assert.Equal("d.png", shown["drawnInFile"]!.GetValue<string>());
        Assert.Null(entry["framesNotLabelled"]);
    }

    [Fact]
    public void ACountThatDiffersFromLabviewsLeavesTheImagesUnlabelled()
    {
        var entry = new JsonObject();
        RenderTools.AttachFrames(entry, ["d.png", "d1.png"], Prediction());
        Assert.Null(entry["frames"]);
        Assert.Contains("LabVIEW wrote 2 diagram images and the file accounts for 3",
                        entry["framesNotLabelled"]!.GetValue<string>());
    }

    /// <summary>OpenG's Dictionary Example.vi, a LabVIEW 9.0 file: dIdx 32 on a two-frame Case.</summary>
    [Fact]
    public void AFileThatRecordsNoShownFrameIsSaidSoNotGuessed()
    {
        var entry = new JsonObject();
        RenderTools.AttachFrames(entry, ["d.png", "d1.png"],
            JsonNode.Parse("""{"shownFrameUnknown": "Case Structure 270: dIdx 32 with 2 frames"}"""));
        Assert.Null(entry["frames"]);
        Assert.Contains("dIdx 32", entry["framesNotLabelled"]!.GetValue<string>());
    }
}
