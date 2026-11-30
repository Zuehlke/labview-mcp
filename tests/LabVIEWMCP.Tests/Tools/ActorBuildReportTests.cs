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

    /// <summary>
    /// Point 14: "Modal and switch-when-released were set afterwards through VI Server, because
    /// AIXML cannot carry them." A boolean's `style` names all six mechanical actions now, with the
    /// objFlags bits LabVIEW read back per label (2026-11-29); every latch variant carries the latch
    /// bit and no switch does. The composer's and the reader's tables must say the same.
    /// </summary>
    [Fact]
    public void MechanicalActionStylesCarryTheMeasuredBitsInEveryTable()
    {
        Assert.True(LabVIEWMcp.Infra.MechanicalAction.IsLatch("latched"));
        Assert.True(LabVIEWMcp.Infra.MechanicalAction.IsLatch("latchWhenReleased"));
        Assert.True(LabVIEWMcp.Infra.MechanicalAction.IsLatch("latchUntilReleased"));
        Assert.False(LabVIEWMcp.Infra.MechanicalAction.IsLatch("switchWhenReleased"));
        Assert.False(LabVIEWMcp.Infra.MechanicalAction.IsLatch("Ring"));
        Assert.False(LabVIEWMcp.Infra.MechanicalAction.IsLatch(null));
        Assert.True(LabVIEWMcp.Infra.MechanicalAction.IsAction("switchWhenPressed"));

        var dir = System.IO.Path.Combine(LabVIEWMcp.Tests.Support.RepoTree.Root, "scripts", "aixml-pylabview");
        var composer = File.ReadAllText(System.IO.Path.Combine(dir, "aixml2vi.py"));
        var reader = File.ReadAllText(System.IO.Path.Combine(dir, "vi2aixml.py"));
        foreach (var (style, bits) in LabVIEWMcp.Infra.MechanicalAction.Styles)
        {
            Assert.Contains($"\"{style}\": 0x{bits:X5},", composer);
            if (bits != 0 && style != "latchWhenPressed")
                Assert.Contains($"0x{bits:X5}: \"{style}\"", reader);
        }
    }

    /// <summary>
    /// Point 6: the Shared Variable API nodes. Open Variable Connection (sharedVariableDynamicOpen,
    /// 23779) and Write Variable (23782) are named, every terminal of the four nodes is LabVIEW's own
    /// Terminals[] name joined with the parts' terminal_IDs (2026-11-29), and Read Variable's slots 2
    /// and 3 are the right way round - the learned rows had swapped them, so the reader wired an
    /// indicator to the refnum. Measured: composed Open, Write, Read, Close ran against a deployed
    /// variable (42.5 written in one run and read in the next; int32 too).
    /// </summary>
    [Fact]
    public void SharedVariableApiNodesAreNamedWithLabviewsTerminalNames()
    {
        var dir = System.IO.Path.Combine(LabVIEWMcp.Tests.Support.RepoTree.Root, "scripts", "aixml-pylabview");
        string Rows(string file) => File.ReadAllText(System.IO.Path.Combine(dir, file)).Replace("\r\n", "\n");
        var prims = Rows("primitive-names-extra.tsv");
        Assert.Contains("23779\tOpen Variable Connection\t", prims);
        Assert.Contains("23782\tWrite Variable\t", prims);
        var extra = Rows("terminal-names-extra.tsv");
        foreach (var row in new[]
                 {
                     "23779\tOpen Variable Connection\t10\tdata type", "23779\tOpen Variable Connection\t6\taccess",
                     "23779\tOpen Variable Connection\t3\tshared variable refnum out",
                     "23782\tWrite Variable\t10\tdata in", "23782\tWrite Variable\t11\tshared variable refnum in",
                 })
            Assert.Contains(row, extra);
        var learned = Rows("terminal-names-learned.tsv");
        Assert.Contains("23781\tRead Variable\t2\tdata out\n", learned);
        Assert.Contains("23781\tRead Variable\t3\tshared variable refnum out\n", learned);
        foreach (var part in new[] { "prim__23779.xml", "prim__23781.xml", "prim__23782.xml", "prim__23783.xml" })
            Assert.True(File.Exists(System.IO.Path.Combine(dir, "parts", part)), part);
        Assert.Contains("\"sharedVariableDynamicOpen\")", File.ReadAllText(System.IO.Path.Combine(dir, "aixml2vi.py")));
    }

    /// <summary>The window trailer is reported as ignored on grpc only when it asks for more than
    /// the default.</summary>
    [Theory]
    [InlineData("<?lvmcp window behavior=\"modal\"?>", true)]
    [InlineData("<?lvmcp window behavior=\"floating\"?>", true)]
    [InlineData("<?lvmcp window behavior=\"default\"?>", false)]
    [InlineData("", false)]
    public void AWindowTrailerAsksForABehavior(string trailer, bool asks) =>
        Assert.Equal(asks, BulkTools.AsksForWindowBehavior("<VI _name=\"a.vi\" description=\"\"></VI>\n" + trailer));
}
