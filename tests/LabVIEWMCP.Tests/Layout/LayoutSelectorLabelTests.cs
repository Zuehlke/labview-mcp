using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// A Case, Event or Disable Structure stays wider than its selector label (issue #238). Sized to
/// its contents alone, our layout made the cases of the branch test (C:\Temp\Branch238_Test,
/// 2026-12-14) 60 px wide under a 62 px "Ethernet" label, and an Event Structure's label hung
/// outside its right border (the user's screenshot of Bare Event Structure.vi). No structure of
/// 264 measured in vi.lib and NI's examples was narrower than its label + 27. The fixtures are
/// file dumps (lvbd_file_dump.py) of the composed VIs, which carry the label width as `selw`.
/// </summary>
public class LayoutSelectorLabelTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Theory]
    [InlineData("case-selector-labels-composed.txt", "CaseStructure", 5)]
    [InlineData("bare-event-structure-composed.txt", "EventStructure", 1)]
    public void A_structure_is_planned_at_least_its_selector_label_plus_the_spare(string fixture, string cls, int count)
    {
        var model = Load(fixture);
        var structures = model.AllObjects.Where(o => o.Class == cls).ToList();
        Assert.Equal(count, structures.Count);
        Assert.All(structures, s => Assert.True(s.SelectorLabelW > 0, "the dump carries selw"));

        var plan = DiagramLayout.Plan(model);
        foreach (var s in structures)
        {
            var size = plan.Sizes.Single(z => z.DiagramId == s.DiagramId && z.Index == s.Index);
            output.WriteLine($"{cls} label {s.SelectorLabelW} -> planned {size.Target.W}");
            Assert.True(size.Target.W >= s.SelectorLabelW + DiagramLayout.SelectorLabelSpare,
                $"{size.Target.W} < {s.SelectorLabelW} + {DiagramLayout.SelectorLabelSpare}");
        }
    }

    /// <summary>A dump without the field (the VI Server route's, an old fixture) parses to 0 and
    /// changes nothing.</summary>
    [Fact]
    public void A_dump_without_selw_reads_zero()
    {
        var model = Load("case-selector-labels-composed.txt");
        var lines = File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "case-selector-labels-composed.txt"))
            .Select(l => l.Split('|'))
            .Where(f => f[0] == "D" || (f[0] == "O" && f[3] == "CaseStructure"))
            .Select(f => string.Join('|', f[0] == "O" ? f.Take(16) : f));
        var old = DiagramModel.Parse(lines);
        Assert.All(old.AllObjects.Where(o => o.Class == "CaseStructure"), o => Assert.Equal(0, o.SelectorLabelW));
        Assert.Contains(old.AllObjects, o => o.Class == "CaseStructure");
        Assert.True(model.AllObjects.First(o => o.Class == "CaseStructure").SelectorLabelW > 0);
    }
}
