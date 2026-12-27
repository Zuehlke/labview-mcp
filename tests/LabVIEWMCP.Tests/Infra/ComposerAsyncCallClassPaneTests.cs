using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A Start Asynchronous Call whose callee takes a CLASS OBJECT. The export's type= says UDClassInst, not which
/// class, and the call was refused; the strictly typed refnum wired into `reference` knows it. Every DQMH module's
/// Start Module.vi launches its Main.vi so (2026-12-24). The class is the dispatch-child fixture's Worker.
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerAsyncCallClassPaneTests
{
    [Fact]
    public async Task The_wired_refnum_names_the_class_of_a_class_terminal()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var source = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "dispatch-child");
        foreach (var f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var to = tree.PathOf(Path.GetRelativePath(source, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to, true);
        }
        const string pane = "function{78,0,0,0,0,0,0,0,0,0,0,0,1000{void,void,void,void,void,void,void,void,void,void,void,ref{UDClassInst}.Job Object}}";
        var xml = tree.PathOf("start.xml");
        await File.WriteAllTextAsync(xml, $$"""
            <VI _name="Start.vi" description="Start a VI that takes an object.">
              <Constant _name="Type" type="ref{LV.VI}{{{pane}}}" value="" outputs="value:4200.v" uid="4200" uid_parent="root"/>
              <Constant _name="Object" type="ref{UDClassInst}" value="" outputs="value:4201.v" uid="4201" uid_parent="root"/>
              <Node _name="Start Asynchronous Call" type="{{pane}}" inputs="reference:4200.v,error in (no error):,Job Object:4201.v" outputs="reference out:,error out:" uid="4210" uid_parent="root"/>
            </VI>
            <?lvmcp classes uid="4200" names="Worker.lvclass"?>
            <?lvmcp classes uid="4201" names="Worker.lvclass"?>
            """);
        var tools = new AixmlTools();
        var target = Path.Combine(tree.PathOf("Checks"), "Start.vi");
        var composed = await tools.ConvertAixmlToViAsync(xml, target, checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        await tools.ConvertViToAixmlAsync(target, tree.PathOf("back.xml"));
        var back = await File.ReadAllTextAsync(tree.PathOf("back.xml"));
        Assert.Matches("_name=\"Start Asynchronous Call\"[^>]*Job Object:4201", back);
        Assert.Contains("<?lvmcp classes uid=\"4200\" names=\"Worker.lvclass\"?>", back);
    }
}
