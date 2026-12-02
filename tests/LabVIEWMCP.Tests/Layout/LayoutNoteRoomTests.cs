using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Notes go where they make the diagram no larger and read first (the user's review of Cold_10,
/// 2026-12-02, docs/diagram-layout.md 7ac). Fixtures: the REAL dumps of Cold_10's ATM main and
/// DQMH Main before any layout.
/// </summary>
public sealed class LayoutNoteRoomTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    /// <summary>"Producer sends commands; consumer runs them" stood under the code at the bottom
    /// left (y 495 of 581) with the top left empty. It goes up to the top of the diagram.</summary>
    [Fact]
    public void A_free_note_inside_the_code_goes_up_into_free_room()
    {
        var model = Load("cold10-atm-main-original.txt");
        var plan = DiagramLayout.Plan(model);
        var note = model.Top.Objects.Single(o => o.Text?.StartsWith("Producer sends commands") == true);
        var p = plan.Predicted[note.Key];
        var top = model.Top.Objects.Where(o => o != note && !o.IsDecoration && plan.Predicted.ContainsKey(o.Key))
                                   .Min(o => plan.Predicted[o.Key].T - o.Overhang.T);
        output.WriteLine($"note at {p}, code top {top}");
        Assert.True(p.T <= top, $"note at y {p.T}, code starts at {top}");
    }

    /// <summary>The Stop Module frame's note was fitted into the whole width, but that frame's
    /// code starts 94 px further right, behind the widest Event Data Node: it widened the event
    /// structure 94 px past every frame's code (711 px). Now it stays within the code's width.</summary>
    [Fact]
    public void A_frame_note_does_not_widen_its_structure_past_the_code()
    {
        var model = Load("cold10-dqmh-main-original.txt");
        var plan = DiagramLayout.Plan(model);
        var events = model.Diagrams.Values.Select(d => d.Owner).OfType<DObject>().First(o => o.Class == "EventStructure");
        var frames = model.Diagrams.Values.Where(d => d.Owner == events).ToList();
        var objects = frames.SelectMany(f => f.Objects).Where(o => plan.Predicted.ContainsKey(o.Key)).ToList();
        int R(DObject o) => plan.Predicted[o.Key].R + o.Overhang.R;
        var codeR = objects.Where(o => !o.IsText).Max(R);
        var noteR = objects.Where(o => o.IsText && !o.IsSubdiagramLabel).Max(R);
        output.WriteLine($"event structure {plan.Predicted[events.Key].W} px wide, code to {codeR}, notes to {noteR}");
        Assert.True(noteR <= codeR, $"a note reaches {noteR - codeR} px past every frame's code");
    }

    /// <summary>Cold_10's User Input reference feeds the Build Array beside it and Initialize
    /// Session at the bottom. Level with Initialize Session (y 447), its wire up to the Build
    /// Array ran back left round the other references (docs/diagram-layout.md 7ad). It stands
    /// nearer the Build Array than Initialize Session now.</summary>
    [Fact]
    public void A_constant_feeding_two_sinks_stands_by_the_nearer_one()
    {
        var model = Load("cold10-atm-main-original.txt");
        var plan = DiagramLayout.Plan(model);
        var refc = model.Top.Objects.Single(o => o.Key == "0#5");          // User Input
        var build = model.Top.Objects.Single(o => o.Key == "0#16");        // Build Array
        var init = model.Top.Objects.Single(o => o.Key == "0#19");         // Initialize Session
        int Mid(DObject o) => plan.Predicted[o.Key].T + plan.Predicted[o.Key].H / 2;
        output.WriteLine($"User Input {Mid(refc)}, Build Array {Mid(build)}, Initialize Session {Mid(init)}");
        Assert.True(Math.Abs(Mid(refc) - Mid(build)) < Math.Abs(Mid(refc) - Mid(init)));
    }
}
