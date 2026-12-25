using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// What the composer or the reader used to drop without a word, found over NI's 1607 shipping examples
/// until 2026-12-25. SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerStructureAttributeTests
{
    [Theory]
    [InlineData("<Structure _name=\"Event Structure\" uid=\"4210\" uid_parent=\"root\" timeout=\"4201.v\"/>", "timeout=\"4201.v\"", "timeoutin")]
    [InlineData("<Structure _name=\"While Loop\" uid=\"4210\" uid_parent=\"root\" count=\"\" maxin=\"4201.v\"/>", "maxin=\"4201.v\"", "count")]
    [InlineData("<Structure _name=\"For Loop\" uid=\"4210\" uid_parent=\"root\" count=\"\" maxin=\"4201.v\" maxout=\"\">" +
                "<Tunnel _id=\"In1\" indexing=\"false\" uid=\"4211\" uid_parent=\"4210\" inputs=\"value:4201.v\" outputs=\"value:4211.v\"/></Structure>",
                "indexing=\"false\"", "mode")]
    [InlineData("<Structure _name=\"Case Structure\" uid=\"4210\" uid_parent=\"root\" selectin=\"4201.v\">" +
                "<CaseFrame selector=\"0,Default\" default=\"true\" uid=\"4211\" uid_parent=\"4210\" selectout=\"\"/></Structure>", "default=\"true\"", "selector")]
    public async Task An_attribute_a_structure_does_not_have_is_refused(string structure, string named, string takes)
    {
        // passed over until then: a Case or a For Loop composed without it, an Event Structure with a frame waited for ever
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Probe.">
              <Constant _name="n" type="int32" uid="4201" uid_parent="root" value="100" outputs="value:4201.v"/>
              {structure}
            </VI>
            """);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, tree.PathOf("Probe.vi")], 300, default);
        Assert.Contains("UNSUPPORTED", run.StdErr);
        Assert.Contains($"has no attribute {named}", run.StdErr);
        Assert.Contains(takes, run.StdErr);
    }

    [Fact]
    public async Task What_the_reader_writes_on_a_structure_is_taken()
    {
        // every attribute of a loop, its Condition, shift register and tunnels, a Case and an Event Structure
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Probe.">
              <Constant _name="n" type="int32" uid="4201" uid_parent="root" value="3" outputs="value:4201.v"/>
              <Constant _name="b" type="bool" uid="4202" uid_parent="root" value="true" outputs="value:4202.v"/>
              <Structure _name="While Loop" label="Once" comment="" iter="" uid="4210" uid_parent="root" count="">
                <ShiftReg uid="4211" uid_parent="4210"><Left uid="4212" uid_parent="4211" inputs="value:4201.v" outputs="value:4212.v"/><Right uid="4213" uid_parent="4211" inputs="value:4212.v" outputs="value:"/></ShiftReg>
                <Tunnel _id="In1" uid="4214" uid_parent="4210" inputs="value:4202.v" outputs="value:4214.v"/>
                <Condition uid="4215" uid_parent="4210" value="stopIfTrue" inputs="value:4214.v"/>
              </Structure>
              <Structure _name="For Loop" uid="4220" uid_parent="root" count="4220.i" maxin="4201.v" maxout="">
                <Tunnel _id="Out1" mode="index" uid="4221" uid_parent="4220" inputs="value:4220.i" outputs="value:4221.v"/>
              </Structure>
              <Indicator _name="i" type="array{int32.x}" uid="4230" uid_parent="root" value="[]" inputs="value:4221.v"/>
            </VI>
            """);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, tree.PathOf("Probe.vi")], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
    }
}
