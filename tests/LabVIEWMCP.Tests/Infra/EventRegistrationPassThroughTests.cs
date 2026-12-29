using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// An event registration wired THROUGH an Event Structure that handles no event of it (a DQMH API tester,
/// 2026-12-25): the right dynamic terminal had no type and no source. SKIPS without the bundled interpreter.
/// </summary>
public sealed class EventRegistrationPassThroughTests
{
    private static async Task<(int Exit, string Text)> Tool(AixmlComposer.Setup setup, string script, params string[] arguments)
    {
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), arguments, 300, default);
        return (run.ExitCode, run.ExitCode == 0 && script == "vi2aixml.py" ? await File.ReadAllTextAsync(arguments[1]) : run.StdOut + run.StdErr);
    }

    [Fact]
    public async Task A_registration_passes_a_structure_with_no_frame_for_its_events()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-dynout-");
        await File.WriteAllTextAsync(tree.PathOf("a.xml"), """
            <VI _name="a.vi" description="A registration through an Event Structure that handles no event of it.">
              <Constant _name="Go" type="int32" uid="4201" uid_parent="root" value="0" outputs="value:4201.value"/>
              <Constant type="int32" uid="4204" uid_parent="root" value="20" outputs="value:4204.value"/>
              <Node _name="Create User Event" uid="4202" uid_parent="root" inputs="user event datatype:4201.value,error in:" outputs="user event:4202.user event,error out:4202.error out"/>
              <Node _name="Register For Events" uid="4203" uid_parent="root" inputs="event registration refnum:,error in (no error):4202.error out,event source:4202.user event" outputs="event registration refnum:4203.reg,error out:4203.error out"/>
              <Structure _name="Event Structure" timeoutin="4204.value" uid="4230" uid_parent="root">
                <CaseFrame selector=" Timeout " uid="4500" uid_parent="4230">
                  <Constant type="bool" uid="4502" uid_parent="4500" value="true" outputs="value:4502.value"/>
                  <Tunnel _id="Out1" uid="4503" uid_parent="4500" inputs="value:4502.value"/>
                </CaseFrame>
                <Tunnel _id="Out1" uid="4280" uid_parent="4230" outputs="value:4280.value"/>
              </Structure>
              <Node _name="Unregister For Events" uid="4270" uid_parent="root" inputs="event registration refnum:4230.dynout,error in:4203.error out" outputs="error out:4270.error out"/>
              <Node _name="Destroy User Event" uid="4271" uid_parent="root" inputs="user event:4202.user event,error in:4270.error out" outputs="error out:4271.error out"/>
              <Indicator _name="timed out?" type="bool" uid="4298" uid_parent="root" value="false" inputs="value:4280.value"/>
              <Indicator _name="error out" type="cluster{bool.status,int32.code,string.source}" uid="4299" uid_parent="root" value="[false,0,]" inputs="value:4271.error out"/>
            </VI>
            <?lvmcp dynreg uid="4230" net="4203.reg"?>
            <?lvmcp dynout uid="4230" net="4230.dynout"?>
            """);
        var made = await Tool(setup, "aixml2vi.py", tree.PathOf("a.xml"), tree.PathOf("a.vi"));
        Assert.True(made.Exit == 0, made.Text);
        var back = await Tool(setup, "vi2aixml.py", tree.PathOf("a.vi"), tree.PathOf("b.xml"));
        Assert.Contains("<?lvmcp dynreg uid=\"4230\"", back.Text);
        Assert.Contains("<?lvmcp dynout uid=\"4230\"", back.Text);
    }
}
