using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A bracket or brace in the NAME of an enum item, ring item or cluster field. AIXML escapes the
/// closing bracket of `Volts [V]` and leaves the opening one raw, and the composer counted brackets
/// as structure: the enum came out with ONE item and a cluster lost every later field, in silence
/// (2026-12-25; NI's Continuous Serial Write and Read.vi has an enum with `[`, `{`, `|` and `}`).
/// The composer tests SKIP without the bundled interpreter, as the others do.
/// </summary>
public sealed class ComposerBracketedNamesTests
{
    [Fact]
    public async Task Items_and_fields_with_brackets_and_braces_survive_compose_and_read()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Bracketed names.">
              <Control _name="unit" type="uint16{Volts [V\5D,Amps [A\5D,a\2Cb}" uid="4201" uid_parent="root" value="1" outputs="value:4201.v"/>
              <Control _name="record" type="cluster{double.Speed [m/s\5D,uint16{{,|,}}.Sep,bool.On}" uid="4202" uid_parent="root" value="[2.5,2,true]" outputs="value:4202.v"/>
              <Control _name="range" type="int32" style="Ring" items="Volts [V\5D,[,Amps" uid="4203" uid_parent="root" value="2" outputs="value:4203.v"/>
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        var back = await File.ReadAllTextAsync(tree.PathOf("back.xml"));
        Assert.Contains(@"type=""uint16{Volts [V\5D,Amps [A\5D,a\2Cb}""", back);
        Assert.Contains(@"type=""cluster{double.Speed [m/s],uint16{\7B,|,\7D}.Sep,bool.On}""", back);
        Assert.Contains(@"value=""[2.5,2,true]""", back);
        Assert.Contains(@"items=""Volts [V],[,Amps""", back);
    }

    [Fact]
    public void The_run_tool_finds_such_an_item_by_name()
    {
        const string type = @"uint16{Volts [V\5D,Amps [A\5D,a\2Cb}";
        Assert.Equal(1, ComValues.FromText("Amps [A]", type, out _));
        Assert.Equal("a,b", ComValues.EnumItemName(type, "2"));
    }
}
