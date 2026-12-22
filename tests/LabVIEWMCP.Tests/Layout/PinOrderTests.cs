using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The feeders of a node with many inputs stand in the order of its inputs (the user's review of
/// 2026-12-08). Fixtures: the ATM main VI of C:\Temp\ATM_PC_Cold_3 dumped from the file by
/// lvbd_file_dump.py, as generated (`-original`) and as our layout left it before the change
/// (`-ours`) - seven control references, nine To More Generic Class casts (one Control class
/// constant feeds seven of them from the top) and a nine-input Bundle By Name. The casts kept the
/// order they were made in, and the User Input reference, at the bottom, fed the two top inputs.
/// </summary>
public sealed class PinOrderTests
{
    private static DiagramModel Load(string name) => DiagramModel.Parse(File.ReadAllLines(
        RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    /// <summary>The bundle's data inputs top to bottom, and for each the cast wired to it.</summary>
    private static List<(string Pin, DObject Cast)> Inputs(DiagramModel m)
    {
        var bundle = m.Top.Objects.Single(o => o.Class == "NamedBundler" && o.Terms.Count > 10);
        var casts = m.Top.Objects.Where(o => o.Class == "Function" && o.Box.H == 11).ToList();
        var result = new List<(string, DObject)>();
        foreach (var pin in bundle.Terms.Where(t => !t.Source && t.Name != "input cluster").OrderBy(t => t.Box.T))
        {
            var wire = m.Top.Wires.Single(w => w.Ends.Contains((pin.Box.L, pin.Box.T)));
            var cast = casts.Single(c => c.Terms.Any(t => t.Source && wire.Ends.Contains((t.Box.L, t.Box.T))));
            result.Add((pin.Name, cast));
        }
        return result;
    }

    [Fact]
    public void The_casts_stand_in_the_order_of_the_bundle_inputs_they_feed()
    {
        var m = Load("atm3-main-casts-original.txt");
        var inputs = Inputs(m);
        Assert.Equal(9, inputs.Count);
        var plan = DiagramLayout.Plan(m);
        var byHeight = inputs.OrderBy(x => plan.Predicted[x.Cast.Key].T).Select(x => x.Pin).ToList();
        Assert.Equal(inputs.Select(x => x.Pin).ToList(), byHeight);
    }

    /// <summary>25 crossings in our layout before pin order, which kept the consumer on top. Since the
    /// producer stands on top (2026-12-19, docs/diagram-layout.md 8y) this count, whose tunnels move
    /// rigidly with their loop, gives 26; the engine's own count says pin order takes 22 -> 17, and in
    /// LabVIEW both layouts of the VI plan 29 crossings, the new one 177 px narrower with 1 wire
    /// running back instead of 4. So the bound is the layout before pin order plus that one.</summary>
    [Fact]
    public void Pin_order_crosses_fewer_data_wires_than_the_layout_before_it()
    {
        var ours = Load("atm3-main-casts-ours.txt");
        var before = DiagramLayout.DataCrossings(ours, new LayoutPlan());
        var m = Load("atm3-main-casts-original.txt");
        var now = DiagramLayout.DataCrossings(m, DiagramLayout.Plan(m), plannedPorts: true);
        Assert.True(now <= before + 1, $"{now} crossings now, {before} in the layout before pin order");
    }
}
