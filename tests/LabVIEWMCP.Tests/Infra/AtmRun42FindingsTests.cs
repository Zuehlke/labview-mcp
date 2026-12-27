using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>The two tool problems ATM run 42 found (2026-12-25, docs/cold-build-atm-pc-oo-42.md §5).</summary>
public sealed class AtmRun42FindingsTests
{
    // ---------------------------------------------------------------- 1. a container without a uid

    /// <summary>A loop with one shift register; {0} is the register's uid attribute, {1} the loop's.</summary>
    private static string Loop(string register = "uid=\"4222\"", string loop = "uid=\"4220\"") => $"""
        <VI _name="Register Probe.vi" description="Counts in a shift register.">
          <Constant _name="Start" type="int32" uid="4210" uid_parent="root" value="0" outputs="value:4210.value" />
          <Constant _name="Turns" type="int32" uid="4211" uid_parent="root" value="3" outputs="value:4211.value" />
          <Structure _name="For Loop" {loop} uid_parent="root" count="" maxin="4211.value" maxout="">
            <ShiftReg {register} uid_parent="4220">
              <Left uid="4223" uid_parent="4222" inputs="value:4210.value" outputs="value:4223.value" />
              <Right uid="4224" uid_parent="4222" inputs="value:4225.x+1" outputs="value:4224.value" />
            </ShiftReg>
            <Node _name="Increment" uid="4225" uid_parent="4220" inputs="x:4223.value" outputs="x+1:4225.x+1" />
          </Structure>
          <Indicator _name="Total" type="int32" uid="4230" uid_parent="root" value="0" inputs="value:4224.value" />
        </VI>
        """;

    private static List<AixmlCheck.Finding> Containers(string xml) =>
        [.. AixmlCheck.Check(xml).Where(f => f.Code == "containerWithoutUid")];

    [Fact]
    public void AShiftRegisterWithoutAUidIsNamedByTheCheck()
    {
        var finding = Assert.Single(Containers(Loop(register: "")));
        Assert.Equal(AixmlCheck.Severity.Error, finding.Severity);
        Assert.Contains("<ShiftReg>", finding.Message);
        Assert.Contains("<Left>", finding.Message);
    }

    [Fact]
    public void SoIsAStructure_andADocumentWithEveryUidHasNoFinding()
    {
        Assert.Contains("For Loop", Assert.Single(Containers(Loop(loop: ""))).Message);
        Assert.Empty(Containers(Loop()));
    }

    [Fact]
    public void AnElementWithNothingInsideMayGoWithoutOne()
    {
        // a comment needs no uid: LabVIEW numbers it (measured 2026-12-25, the VI is executable)
        Assert.Empty(Containers("""<VI _name="A.vi" description="d"><FreeLabel comment="Text" /></VI>"""));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("uid=\"4222\"", false)]
    public async Task TheComposerNamesItToo_insteadOfAStopIteration(string register, bool refused)
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var dir = Path.Combine(Path.GetTempPath(), "atm42-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var xml = Path.Combine(dir, "probe.xml");
            await File.WriteAllTextAsync(xml, Loop(register));
            var composed = await AixmlComposer.ComposeAsync(setup, xml, Path.Combine(dir, "Register Probe.vi"), [], 300, default);
            Assert.True(composed.Written == !refused, composed.Message);
            if (!refused) return;
            Assert.Contains("<ShiftReg>: no uid", composed.Message);
            Assert.DoesNotContain("StopIteration", composed.Message);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // ------------------------------------------------------- 2. an array of a typedef on the pane

    // Read Accounts.vi as pylabview reads it, trimmed: the pane's slot is an Array, its element the TypeDef
    private static readonly XElement ReadAccounts = XElement.Parse("""
        <RSRC>
          <CONP><Section Index="0"><TypeDesc TypeID="1" /></Section></CONP>
          <VCTP><Section Index="0">
            <TypeDesc Type="Cluster" Format="inline" Label="error out" />
            <TypeDesc Type="TypeDef" Flag1="0x0" Format="inline">
              <TypeDesc Type="Cluster" Nested="True" Format="inline"><TypeDesc TypeID="0" /></TypeDesc>
              <Label Text="Account.ctl" />
            </TypeDesc>
            <TypeDesc Type="Array" Format="inline" Label="Accounts">
              <Dimension Flags="0x00FF" FixedSize="0xFFFFFF" />
              <TypeDesc TypeID="1" />
            </TypeDesc>
            <TypeDesc Type="Array" Format="inline" Label="Errors">
              <Dimension Flags="0x00FF" FixedSize="0xFFFFFF" />
              <TypeDesc TypeID="0" />
            </TypeDesc>
            <TypeDesc Type="Function" FuncFlags="0x200" Pattern="0x78">
              <TypeDesc TypeID="0" Flags="0x0900" />
              <TypeDesc TypeID="2" Flags="0x0900" />
              <TypeDesc TypeID="3" Flags="0x0900" />
            </TypeDesc>
            <TopLevel><TypeDesc Index="1" FlatTypeID="4" /></TopLevel>
          </Section></VCTP>
        </RSRC>
        """);

    [Fact]
    public void ATypedefOnAnArraysElementIsNamedWithTheArraysLabel()
    {
        var facts = PaneDispatch.Read(ReadAccounts)!;
        Assert.Equal(new PaneDispatch.PaneTypedef("Accounts", "Account.ctl", ArrayElement: true),
            Assert.Single(facts.Typedefs));   // control: the array of plain clusters names nothing
        Assert.Equal(new TypedefTools.PaneTypedef("Accounts", "Account.ctl"),
            Assert.Single(TypedefTools.PaneTypedefs(ReadAccounts)!));
    }
}
