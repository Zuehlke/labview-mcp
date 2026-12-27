// =============================================================================
// LabViewRestartTests.cs - when a restart is needed, when it is refused, and the
// quit by WM_CLOSE to LabVIEW's frame (measured 2026-12-11).
// =============================================================================
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The windows are those of the ATM P/C OO run 2 (docs/cold-build-atm-pc-oo-2.md §3.1): LabVIEW's
/// frame `LVFrame`, its start window, and run 1's project `ATM PC OO.lvproj * - Project Explorer`.
/// </summary>
public sealed class LabViewRestartTests
{
    private static readonly LabViewRestart.MemoryReading Clean = new(true, [], []);

    private static FakeLabViewMachine LabView(params (string Cls, string Title)[] windows)
    {
        var machine = new FakeLabViewMachine();
        machine.AddProcess(42, "LabVIEW", path: @"C:\Program Files (x86)\National Instruments\LabVIEW 2026\LabVIEW.exe");
        machine.AddWindow(42, "LVFrame", "LabVIEW", visible: true, handle: 7);
        machine.AddWindow(42, "LVDChild", "LabVIEW", visible: true, owner: 7);
        foreach (var (cls, title) in windows) machine.AddWindow(42, cls, title, visible: true, owner: 7);
        return machine;
    }

    [Fact]
    public void IfNeeded_on_a_clean_labview_does_nothing()
    {
        var decision = LabViewRestart.Decide(LabViewRestart.IfNeeded, LabViewState.Take(LabView()), Clean);

        Assert.False(decision.Restart);
        Assert.Null(decision.Refusal);
        Assert.Contains("nothing of an earlier build", Assert.Single(decision.Reasons));
    }

    [Fact]
    public void IfNeeded_restarts_for_an_open_project_or_a_user_vi_in_memory()
    {
        var project = LabViewRestart.Decide(LabViewRestart.IfNeeded,
            LabViewState.Take(LabView(("LVDChild", "ATM PC OO.lvproj - Project Explorer"))), Clean);
        Assert.True(project.Restart);
        Assert.Contains("project open: ATM PC OO.lvproj - Project Explorer", project.Reasons);

        var memory = LabViewRestart.Decide(LabViewRestart.IfNeeded, LabViewState.Take(LabView()),
            new LabViewRestart.MemoryReading(true, [@"C:\Temp\ATM\Get Menu.vi"], []));
        Assert.True(memory.Restart);
    }

    /// <summary>
    /// Issue #292, LabVIEW 2020: an `LV Debug Deployment` LVFrame, visible, 0 x 0, owned by nobody
    /// and owning the start window, was taken for a dialog and refused every restart.
    /// </summary>
    [Fact]
    public void LabVIEW_2020s_debug_deployment_window_without_any_size_is_no_dialog()
    {
        var machine = new FakeLabViewMachine();
        machine.AddProcess(42, "LabVIEW", path: @"C:\Program Files (x86)\National Instruments\LabVIEW 2020\LabVIEW.exe");
        machine.AddWindow(42, "LVFrame", "LV Debug Deployment", visible: true, handle: 5, noArea: true);
        machine.AddWindow(42, "LVFrame", "LabVIEW", visible: true, handle: 7);
        machine.AddWindow(42, "LVDChild", "LabVIEW", visible: true, owner: 5);

        var decision = LabViewRestart.Decide(LabViewRestart.Always, LabViewState.Take(machine), Clean);
        Assert.Null(decision.Refusal);
        Assert.True(decision.Restart);

        // the control arm: the same window WITH a size, and a real dialog beside the empty one
        Assert.NotNull(LabViewRestart.Decide(LabViewRestart.Always,
            LabViewState.Take(LabView(("LVFrame", "LV Debug Deployment"))), Clean).Refusal);
        machine.AddWindow(42, "LVDChild", "Save changes before closing?", visible: true, owner: 7);
        Assert.NotNull(LabViewRestart.Decide(LabViewRestart.Always, LabViewState.Take(machine), Clean).Refusal);
    }

    /// <summary>Measured live 2026-12-11: a shown Context Help window refused the restart as `dialogOpen`.</summary>
    [Fact]
    public void A_shown_context_help_window_is_no_dialog()
    {
        var decision = LabViewRestart.Decide(LabViewRestart.IfNeeded,
            LabViewState.Take(LabView(("LVDChild", "Context Help"), ("LVDChild", "ATM PC OO 2.lvproj - Project Explorer"))), Clean);

        Assert.Null(decision.Refusal);
        Assert.True(decision.Restart);
    }

    [Fact]
    public void Always_restarts_a_clean_labview()
    {
        Assert.True(LabViewRestart.Decide(LabViewRestart.Always, LabViewState.Take(LabView()), Clean).Restart);
    }

    [Fact]
    public void Unsaved_changes_refuse_even_always()
    {
        var window = LabViewRestart.Decide(LabViewRestart.Always,
            LabViewState.Take(LabView(("LVDChild", "ATM PC OO.lvproj * - Project Explorer"))), Clean);
        Assert.False(window.Restart);
        Assert.Equal("unsavedChanges", window.Refusal);
        Assert.Contains("ATM PC OO.lvproj *", window.Message);

        var memory = LabViewRestart.Decide(LabViewRestart.IfNeeded, LabViewState.Take(LabView()),
            new LabViewRestart.MemoryReading(true, [], [@"C:\Temp\A.vi"]));
        Assert.Equal("unsavedChanges", memory.Refusal);
    }

    [Fact]
    public void A_dialog_or_two_labviews_refuse()
    {
        var dialog = LabViewRestart.Decide(LabViewRestart.Always,
            LabViewState.Take(LabView(("LVDChild", "Save changes before closing?"))), Clean);
        Assert.Equal("dialogOpen", dialog.Refusal);

        var two = LabView();
        two.AddProcess(43, "LabVIEW");
        Assert.Equal("severalLabViews", LabViewRestart.Decide(LabViewRestart.Always, LabViewState.Take(two), Clean).Refusal);
    }

    [Fact]
    public void No_labview_running_needs_no_quit()
    {
        var decision = LabViewRestart.Decide(LabViewRestart.Always, LabViewState.Take(new FakeLabViewMachine()), Clean);

        Assert.False(decision.Restart);
        Assert.Null(decision.Refusal);
    }

    [Fact]
    public void The_vis_in_memory_answer_gives_user_vis_and_modified_ones_but_not_helpers()
    {
        var answer = JsonNode.Parse("""
            {"instances":[
              {"state":"read","other":[{"name":"Get Menu.vi","path":"C:\\Temp\\ATM\\Get Menu.vi"},"Untitled 1"],
               "modified":[{"name":"LVMCP Validate.vi","origin":"helper"},{"name":"A.vi","origin":"other","path":"C:\\A.vi"}]},
              {"state":"noActiveProject"}]}
            """);

        var reading = LabViewRestart.FromVisInMemory(answer);

        Assert.True(reading.MemoryRead);
        Assert.Equal([@"C:\Temp\ATM\Get Menu.vi", "Untitled 1"], reading.UserVis);
        Assert.Equal([@"C:\A.vi"], reading.ModifiedVis);
        Assert.False(LabViewRestart.FromVisInMemory(null).MemoryRead);
    }

    [Fact]
    public async Task The_quit_closes_the_frame_and_waits_for_the_process()
    {
        var machine = LabView();
        machine.SecondsToExit = 8.2;

        var quit = await LabViewRestart.QuitAsync(machine, machine.ProcessList[0], TimeSpan.FromSeconds(30), default);

        Assert.True(quit["quit"]!.GetValue<bool>());
        Assert.Equal([7L], machine.CloseRequests);
        Assert.Empty(machine.Processes("LabVIEW"));
    }

    [Fact]
    public async Task A_labview_that_does_not_end_is_reported_and_never_killed()
    {
        var machine = LabView();   // SecondsToExit null: it never ends

        var quit = await LabViewRestart.QuitAsync(machine, machine.ProcessList[0], TimeSpan.FromSeconds(30), default);

        Assert.False(quit["quit"]!.GetValue<bool>());
        Assert.Equal("stillRunning", quit["reason"]!.GetValue<string>());
        Assert.Single(machine.Processes("LabVIEW"));
    }
}
