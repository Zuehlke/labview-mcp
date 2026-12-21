using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_check_wiring around <see cref="LabVIEWMcp.Infra.WiringCheck"/>: a VI is read by the reader
/// (the stand-in here, answering a real export), an AIXML candidate is read as it is, and a repair
/// writes a NEW file and never touches the plan or the candidate.
/// </summary>
public sealed class WiringToolsTests : IDisposable
{
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();
    private readonly TempTree _dir = new("lvai-wiring-tests");

    private static readonly string Fixtures = Path.Combine(
        RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "aixml", "wiring");

    public void Dispose() => _dir.Dispose();

    private string PlanFile() => _dir.Write("plan.xml", File.ReadAllText(Path.Combine(Fixtures, "error-case.plan.xml")));
    private static string Export() => File.ReadAllText(Path.Combine(Fixtures, "error-case.export.xml"));

    [Fact]
    public async Task A_saved_VI_is_read_by_the_reader_and_matches_its_plan()
    {
        _lv.ReadXml = Export();
        var vi = _dir.Write("error-case.vi", "a VI");

        var answer = await new WiringTools().CheckWiringAsync(PlanFile(), viPath: vi);

        Assert.True(Res.Bool(answer, "ok"));
        Assert.True(Res.Bool(answer, "matched"));
        Assert.Equal(1, _lv.Reads);
    }

    [Fact]
    public async Task A_miswired_VI_answers_the_differing_terminals()
    {
        _lv.ReadXml = Export().Replace("inputs=\"f:20176.value,s:4235.x &lt; 0?,t:4238.error out\"",
                                       "inputs=\"t:20176.value,s:4235.x &lt; 0?,f:4238.error out\"");

        var answer = await new WiringTools().CheckWiringAsync(PlanFile(), viPath: _dir.Write("x.vi", "a VI"));

        Assert.False(Res.Bool(answer, "matched"));
        Assert.Equal(2, Res.Obj(answer)["differenceCount"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_repair_writes_a_new_file_and_leaves_the_candidate_alone()
    {
        var plan = PlanFile();
        var swapped = Export().Replace("inputs=\"f:20176.value,s:4235.x &lt; 0?,t:4238.error out\"",
                                       "inputs=\"t:20176.value,s:4235.x &lt; 0?,f:4238.error out\"");
        var candidate = _dir.Write("candidate.xml", swapped);
        var repaired = _dir.PathOf("repaired.xml");

        var answer = await new WiringTools().CheckWiringAsync(plan, candidateAixmlPath: candidate, repairedAixmlPath: repaired);

        Assert.True(Res.Bool(answer, "repaired"));
        Assert.True(Res.Bool(answer, "matchedAfterRepair"));
        Assert.Equal(swapped, File.ReadAllText(candidate));
        Assert.True(File.Exists(repaired));
        Assert.Equal(0, _lv.Reads);
    }

    [Fact]
    public async Task Neither_the_plan_nor_the_candidate_is_overwritten()
    {
        var plan = PlanFile();
        var candidate = _dir.Write("candidate.xml", Export());

        var answer = await new WiringTools().CheckWiringAsync(plan, candidateAixmlPath: candidate, repairedAixmlPath: candidate);

        Assert.Equal("badArguments", Res.Str(answer, "errorKind"));
    }

    [Fact]
    public async Task Exactly_one_candidate_is_needed()
    {
        var answer = await new WiringTools().CheckWiringAsync(PlanFile());

        Assert.Equal("badArguments", Res.Str(answer, "errorKind"));
    }
}
