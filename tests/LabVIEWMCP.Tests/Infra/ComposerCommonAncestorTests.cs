using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A wire fed by objects of two classes has their nearest common ANCESTOR: a Case Structure's output
/// tunnel, Build Array and Select. Measured in LabVIEW 2026 (2026-12-25): with siblings B and C of A
/// a method of B behind each is "Wire: Class conflict", one of A runs, and LabVIEW's own save types all
/// three A. The composer gave the wire the FIRST object's class. Fixture: FastMotor, child of Motor,
/// and a copy of it as its sibling SlowMotor. Skips where the composer or its interpreter is missing.
/// </summary>
public sealed class ComposerCommonAncestorTests
{
    private static string Doc(string first, string second) => $$"""
        <VI _name="Probe.vi" description="Two classes on one wire.">
          <Constant _name="sel" type="bool" value="true" uid="4200" uid_parent="root" outputs="value:4200.v"/>
          <Constant _name="one" type="ref{UDClassInst}" class="{{first}}.lvclass" value="" uid="4201" uid_parent="root" outputs="value:4201.v"/>
          <Constant _name="two" type="ref{UDClassInst}" class="{{second}}.lvclass" value="" uid="4202" uid_parent="root" outputs="value:4202.v"/>
          <Node _name="Build Array" uid="4203" uid_parent="root" inputs="element:4201.v,element:4202.v" outputs="appended array:4203.v"/>
          <Node _name="Select" uid="4204" uid_parent="root" inputs="t:4201.v,s:4200.v,f:4202.v" outputs="s? t\3Af:4204.v"/>
          <Structure _name="Case Structure" selectin="4200.v" uid="4210" uid_parent="root">
            <CaseFrame selector="True" selectout="" uid="4211" uid_parent="4210">
              <Tunnel _id="In1" outputs="value:4212.v" uid="4212" uid_parent="4211"/>
              <Tunnel _id="Out1" inputs="value:4212.v" uid="4213" uid_parent="4211"/>
            </CaseFrame>
            <CaseFrame selector="False" selectout="" uid="4221" uid_parent="4210">
              <Constant _name="three" type="ref{UDClassInst}" class="{{second}}.lvclass" value="" uid="4222" uid_parent="4221" outputs="value:4222.v"/>
              <Tunnel _id="Out1" inputs="value:4222.v" uid="4223" uid_parent="4221"/>
            </CaseFrame>
            <Tunnel _id="In1" inputs="value:4201.v" uid="4230" uid_parent="4210"/>
            <Tunnel _id="Out1" outputs="value:4231.v" uid="4231" uid_parent="4210"/>
          </Structure>
        </VI>
        """;

    [Theory]
    [InlineData("FastMotor", "SlowMotor", "Motor.lvclass")]
    [InlineData("FastMotor", "Motor", "Motor.lvclass")]
    [InlineData("Motor", "SlowMotor", "Motor.lvclass")]
    [InlineData("FastMotor", "FastMotor", "FastMotor.lvclass")]
    [InlineData("FastMotor", "Pump", "LabVIEW Object")]
    // interfaces, NI's rules: a common class wins, the only common interface counts
    [InlineData("Valve", "Lamp", "ISwitch.lvclass")]
    [InlineData("Valve", "ISwitch", "ISwitch.lvclass")]
    [InlineData("FastMotor", "ISwitch", "LabVIEW Object")]
    [InlineData("Valve", "BigValve", "Valve.lvclass")]
    // two and no common class: LabVIEW breaks the VI, so it is refused
    [InlineData("Lamp", "Horn", null)]
    public async Task A_wire_of_two_classes_is_their_nearest_common_ancestor(string first, string second, string? wanted)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-ancestor-");
        var fixture = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "classprop");
        foreach (var (from, to) in new[] { ("Motor", "Motor"), ("FastMotor", "FastMotor"), ("FastMotor", "SlowMotor"), ("Motor", "Pump") })
        {
            Directory.CreateDirectory(tree.PathOf(to));
            File.Copy(Path.Combine(fixture, from, from + ".lvclass"), tree.PathOf($@"{to}\{to}.lvclass"));
        }
        void Declare(string name, bool isInterface, params string[] parents)
        {
            Directory.CreateDirectory(tree.PathOf(name));
            File.WriteAllText(tree.PathOf($@"{name}\{name}.lvclass"), $"<?xml version='1.0' encoding='UTF-8'?>\n<LVClass LVVersion=\"26008000\">" +
                "<Property Name=\"NI.Lib.Version\" Type=\"Str\">1.0.0.0</Property>" +
                $"<Property Name=\"NI.LVClass.IsInterface\" Type=\"Bool\">{(isInterface ? "true" : "false")}</Property>" +
                "<Item Name=\"Parent Libraries\" Type=\"Parent Libraries\">" +
                string.Concat(parents.Select(p => $"<Item Name=\"{p}.lvclass\" Type=\"Parent\" URL=\"../../{p}/{p}.lvclass\"/>")) +
                "</Item></LVClass>");
        }
        Declare("ISwitch", true);
        Declare("ISound", true);
        Declare("Valve", false, "ISwitch");
        Declare("BigValve", false, "Valve");
        Declare("Lamp", false, "ISwitch", "ISound");
        Declare("Horn", false, "ISound", "ISwitch");
        var (xml, script) = (tree.PathOf("probe.xml"), tree.PathOf("types.py"));
        await File.WriteAllTextAsync(xml, Doc(first, second));
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, tree.PathOf("Probe.vi"), "--keep", tree.PathOf("bundle")], 300, default);
        if (wanted is null)
        {
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains("several interfaces (ISound.lvclass, ISwitch.lvclass)", run.StdErr);
            return;
        }
        Assert.True(run.ExitCode == 0, run.StdErr);

        await File.WriteAllTextAsync(script, """
            import sys, os, re
            sys.path.insert(0, sys.argv[1])
            import lvheap
            b = lvheap.Bundle(os.path.join(sys.argv[2], "Probe.xml"))
            for t in b.bd.iter("SL__arrayElement"):
                d = t.find("dco")
                if d is None or not int(d.findtext("objFlags") or 0) & 1 or not d.findtext("typeDesc"):
                    continue
                names = [i.get("Text") for i in b.heap_type_tree(int(re.sub(r"\D", "", d.findtext("typeDesc")))).iter("Item")]
                if names:
                    print("%s=%s" % (d.get("class"), names[-1]))
            """);
        var types = await PyLabview.RunAsync(setup.Bundle, script, [setup.ComposerDirectory, tree.PathOf("bundle")], 60, default);
        Assert.True(types.ExitCode == 0, types.StdErr);
        var got = types.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(3, got.Length);                       // the tunnel, Build Array, Select
        Assert.All(got, line => Assert.EndsWith("=" + wanted, line));
    }
}
