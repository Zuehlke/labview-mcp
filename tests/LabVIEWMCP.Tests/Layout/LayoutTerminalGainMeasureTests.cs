using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Measures the 7an rule over many dumps against the 7af rule it narrows (DiagramLayout.
/// TerminalMovesWithoutGain): every diagram planned both ways, summed - data-wire crossings,
/// terminals planned inside the code's x-range, area. 7an keeps controls left and indicators right
/// in a SIMPLE diagram unless a move saves two crossings, so it trades a few crossings for fewer
/// terminals in the middle; the test holds that trade: fewer terminals inside, crossings up by at
/// most 1 %. Measured 2026-12-10: fixtures 656 -> 658 crossings, 56 -> 44 inside; the ATM layout
/// test project's 82 VIs 104 -> 103, 60 -> 46. The repo's layout fixtures by default;
/// LABVIEWMCP_LAYOUT_MEASURE names another folder of dumps (lvbd_file_dump.py output).
/// </summary>
public sealed class LayoutTerminalGainMeasureTests(ITestOutputHelper output)
{
    private sealed record Sum(int Crossings, int Inside, long Area);

    private static Sum Measure(IEnumerable<DiagramModel> models) => Measure(models.Select(model =>
    {
        try { return (model, Plan: DiagramLayout.Plan(model)); }
        catch (Exception) { return (model, Plan: (LayoutPlan?)null); }
    }));

    private static Sum Measure(IEnumerable<(DiagramModel Model, LayoutPlan? Plan)> planned)
    {
        var (crossings, inside, area) = (0, 0, 0L);
        foreach (var (model, plan) in planned)
        {
            if (plan is null) continue;
            crossings += DiagramLayout.DataCrossings(model, plan);
            var top = model.Top.Objects.Where(o => !o.IsText && plan.Predicted.ContainsKey(o.Key)).ToList();
            var code = top.Where(o => !o.IsControlTerminal).Select(o => plan.Predicted[o.Key]).ToList();
            if (code.Count == 0) continue;
            var (l, r) = (code.Min(b => b.L), code.Max(b => b.R));
            inside += top.Count(o => o.IsControlTerminal && plan.Predicted[o.Key] is var b && b.R > l && b.L < r);
            var all = top.Select(o => plan.Predicted[o.Key]).ToList();
            area += (long)(all.Max(b => b.R) - all.Min(b => b.L)) * (all.Max(b => b.B) - all.Min(b => b.T));
        }
        return new Sum(crossings, inside, area);
    }

    [Fact]
    public void Fewer_terminals_stand_inside_the_code_for_hardly_more_crossings()
    {
        var own = Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_MEASURE") is { Length: > 0 } f ? f : null;
        var folder = own ?? LayoutFixtures.Folder;
        var models = Directory.GetFiles(folder, "*.txt")
            .Select(p => { try { return DiagramModel.Parse(File.ReadAllLines(p)); } catch (Exception) { return null; } })
            .OfType<DiagramModel>().ToList();
        var keep = DiagramLayout.TerminalMovesWithoutGain;
        try
        {
            DiagramLayout.TerminalMovesWithoutGain = true;
            var old = Measure(models);
            DiagramLayout.TerminalMovesWithoutGain = false;
            // the shipped rule over our own fixtures is planned once for all tests
            var now = own is null ? Measure(LayoutFixtures.All.Select(x => (x.Model, (LayoutPlan?)x.Plan))) : Measure(models);
            output.WriteLine($"{models.Count} diagrams in {folder}");
            output.WriteLine($"7af rule:  {old.Crossings} crossings, {old.Inside} terminals inside the code, {old.Area / 1e6:F2} Mpx");
            output.WriteLine($"7an rule:  {now.Crossings} crossings, {now.Inside} terminals inside the code, {now.Area / 1e6:F2} Mpx");
            Assert.True(now.Inside < old.Inside, $"{now.Inside} terminals inside the code, {old.Inside} with the 7af rule");
            Assert.True(now.Crossings <= old.Crossings * 1.01, $"7an crosses {now.Crossings} wires, 7af {old.Crossings}");
        }
        finally { DiagramLayout.TerminalMovesWithoutGain = keep; }
    }
}
