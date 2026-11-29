using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// Findings of an Actor Framework build's change requests of 2026-11-28 that need no LabVIEW.
/// The others are pinned beside the code they touch (RunnerAixmlTests, BuildContractTests,
/// TypedefBuildFindingsTests).
/// </summary>
public sealed class ActorBuildReportTests
{
    /// <summary>A `.ctl` answered an empty AIXML document; it is refused by name now, and points
    /// at describe_ctl. Control: a `.vi` is not refused.</summary>
    [Fact]
    public void AControlFileIsRefusedByConvertWithThePointerToDescribeCtl()
    {
        var refusal = AixmlTools.CtlRefusal(@"C:\Build\State.ctl");
        Assert.NotNull(refusal);
        Assert.Contains("ctlNotConvertible", refusal);
        Assert.Contains("lvai_describe_ctl", refusal);

        Assert.NotNull(AixmlTools.CtlRefusal(@"C:\Build\State.CTL"));
        Assert.Null(AixmlTools.CtlRefusal(@"C:\Build\State.vi"));
    }

    /// <summary>A layout that leaves fewer wires than it found is a loss; the same count or more
    /// is not.</summary>
    [Theory]
    [InlineData(12, 11, true)]
    [InlineData(12, 12, false)]
    [InlineData(12, 13, false)]
    public void FewerWiresAfterALayoutIsALoss(int before, int after, bool lost) =>
        Assert.Equal(lost, DiagramLayoutTools.WiresLost(before, after));
}
