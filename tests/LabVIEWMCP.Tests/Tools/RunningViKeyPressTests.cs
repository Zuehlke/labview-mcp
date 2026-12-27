// =============================================================================
// RunningViKeyPressTests.cs - lvai_running_vi presses a latched boolean by key,
// and only when the signal asks for TRUE.
// =============================================================================
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// Until 2026-11-27 the tool switched latched booleans to switch actions in memory
/// (`latchedAsSwitch`); run with the VI's project open, LabVIEW went on serving the switched
/// actions for that path. A latch is now pressed by key focus and a posted space bar, which only
/// TRUE can mean - any other value to a latch stays Error 1193.
/// </summary>
public sealed class RunningViKeyPressTests
{
    [Theory]
    [InlineData("TRUE", true)]
    [InlineData("true", true)]
    [InlineData(" True ", true)]
    [InlineData("1", true)]
    [InlineData("FALSE", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData("[true]", false)]
    public void Only_a_signal_of_TRUE_is_a_press(string value, bool press) =>
        Assert.Equal(press, RunningViTools.IsTrue(value));

    /// <summary>
    /// On a locked session (2026-12-27) a press answered ok with `panelInFront: false`, and the VI
    /// never saw it. A window that is not in front gets no key.
    /// </summary>
    [Fact]
    public void A_panel_that_is_not_in_front_gets_no_key()
    {
        var pressed = new List<nint>();
        PanelKeys.InFrontForTest.Value = _ => false;
        Assert.False(PanelKeys.PressInFront([7], pressed.Add));
        Assert.Empty(pressed);

        PanelKeys.InFrontForTest.Value = window => window == 8;
        Assert.True(PanelKeys.PressInFront([7, 8], pressed.Add));
        Assert.Equal([8], pressed);
        Assert.False(PanelKeys.PressInFront([], pressed.Add));
    }

    [Theory]
    [InlineData(null, "LOCKED")]
    [InlineData("LockApp", "LOCKED")]
    [InlineData("LogonUI", "LOCKED")]
    [InlineData("notepad", "window of notepad")]
    public void The_refusal_names_what_is_in_front(string? process, string expected)
    {
        var problem = RunningViTools.NotInFrontProblem("Enter", process);
        Assert.Contains("NO KEY was sent to 'Enter'", problem);
        Assert.Contains(expected, problem);
        Assert.Equal(process == "notepad", !problem.Contains("LOCKED", StringComparison.Ordinal));
    }

    /// <summary>
    /// The whole tool on a running LabVIEW: with the panel reported behind another window the press
    /// fails and the VI counts nothing; the same press in front counts one. SKIPS without LabVIEW.
    /// </summary>
    [Fact]
    [Trait("Category", "Interactive")]
    public async Task A_press_fails_while_the_panel_is_not_in_front()
    {
        if (AixmlComposer.Locate(out _) is not { } setup || LabViewCom.NotReady() is not null) return;
        var dir = Path.Combine(Path.GetTempPath(), "press-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(dir);
        var vi = Path.Combine(dir, "T231 Press In Front.vi");
        async Task<JsonNode> Run(string steps) =>
            JsonNode.Parse(await RunningViTools.RunningViAsync(vi, "steps", stepsJson: steps))!;
        try
        {
            var composed = await AixmlComposer.ComposeAsync(setup,
                RepoTree.Path("experiments", "aixml-without-grpc", "tests", "t231_signal_latched_and_path.xml"),
                vi, [], 300, default);
            Assert.True(File.Exists(vi), composed.Message);

            PanelKeys.InFrontForTest.Value = _ => false;
            var lost = await Run("""[{"start":{}},{"wait":300},{"press":"Load"}]""");
            Assert.False(lost["ok"]!.GetValue<bool>(), lost.ToJsonString());
            var press = lost["steps"]![2]!;
            Assert.False(press["ok"]!.GetValue<bool>());
            Assert.False(press["panelInFront"]!.GetValue<bool>());
            Assert.Null(press["pressedByKey"]);
            Assert.Contains("NO KEY was sent", press["note"]!.GetValue<string>());

            PanelKeys.InFrontForTest.Value = null;
            var made = await Run("""[{"expect":{"Loads":"0"}},{"press":"Load"},{"wait":300},{"expect":{"Loads":"1"}},{"stop":"Stop"}]""");
            Assert.True(made["ok"]!.GetValue<bool>(), made.ToJsonString());
        }
        finally
        {
            PanelKeys.InFrontForTest.Value = null;
            await RunningViTools.RunningViAsync(vi, "stop");
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void The_switch_helper_is_gone_and_the_focus_helper_ships()
    {
        var scripts = Path.GetDirectoryName(Res.FindRepoFile("scripts/lvai_signal_running.xml"))!;
        Assert.False(File.Exists(Path.Combine(scripts, "lvai_latch_switch.xml")));
        var focus = File.ReadAllText(Path.Combine(scripts, RunningViTools.FocusHelperFileName));
        Assert.Contains("write+Key Focus", focus);
        // it changes nothing of the target: no Mechanical Action, no save, no revert
        Assert.DoesNotContain("write+Mechanical Action", focus);
        Assert.DoesNotContain("Revert", focus);
        Assert.DoesNotContain("Save", focus);
    }

    [Fact]
    public void The_tool_takes_no_latchedAsSwitch_any_more()
    {
        var parameters = typeof(RunningViTools).GetMethods()
            .Where(m => m.Name.StartsWith("RunningVi", StringComparison.Ordinal) || m.GetParameters().Any(p => p.Name == "stepsJson"))
            .SelectMany(m => m.GetParameters()).Select(p => p.Name).ToList();
        Assert.Contains("stepsJson", parameters);
        Assert.DoesNotContain("latchedAsSwitch", parameters);
    }
}
