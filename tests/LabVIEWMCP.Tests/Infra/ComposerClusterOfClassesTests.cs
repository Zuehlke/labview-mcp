using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A cluster holding objects of DIFFERENT classes links each object to its own class. The composer took the
/// objects in z-order (newest first) against the names in cluster order, so the links were crossed and
/// LabVIEW 2026 broke the Unbundle behind the cluster with "Wire: Class conflict" (2026-12-25).
/// Skips where the composer or its interpreter is missing.
/// </summary>
public sealed class ComposerClusterOfClassesTests
{
    [Fact]
    public async Task Each_object_in_a_cluster_is_linked_to_its_own_class()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-clucls-");
        var fixture = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "classprop");
        foreach (var (from, to) in new[] { ("Motor", "Motor"), ("FastMotor", "FastMotor"), ("Motor", "Pump") })
        {
            Directory.CreateDirectory(tree.PathOf(to));
            File.Copy(Path.Combine(fixture, from, from + ".lvclass"), tree.PathOf($@"{to}\{to}.lvclass"));
        }
        var (xml, script) = (tree.PathOf("probe.xml"), tree.PathOf("links.py"));
        const string type = "cluster{ref{UDClassInst}.a,double.d,ref{UDClassInst}.b,ref{UDClassInst}.c}";
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Three classes in one cluster.">
              <Control _name="held" type="{type}" value="[,0,,]" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Indicator _name="shown" type="{type}" value="[,0,,]" uid="4202" uid_parent="root" inputs="value:4201.v"/>
            </VI>
            <?lvmcp classes uid="4201" names="Motor.lvclass|FastMotor.lvclass|Pump.lvclass"?>
            <?lvmcp classes uid="4202" names="Motor.lvclass|FastMotor.lvclass|Pump.lvclass"?>
            """);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, tree.PathOf("Probe.vi"), "--keep", tree.PathOf("bundle")], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);

        // what each linked object's own type says against what its link says
        await File.WriteAllTextAsync(script, """
            import sys, os, re
            import xml.etree.ElementTree as ET
            sys.path.insert(0, sys.argv[1])
            import lvheap
            main = os.path.join(sys.argv[2], "Probe.xml")
            b = lvheap.Bundle(main)
            own = {}
            for e in b.fp.iter():
                if e.get("class") == "udClassDDO":
                    t = b.heap_type_tree(int(re.sub(r"\D", "", e.findtext("typeDesc"))))
                    own[int(e.get("uid"))] = [i.get("Text") for i in t.iter("Item")][-1]
            for link in ET.parse(main).getroot().iter("FPPI"):
                name = link.find("LinkSaveQualName/String").text
                for o in link.iter("Offset"):
                    uid = int(o.text, 16)
                    print("%s %s %s" % ("same" if own[uid] == name else "CROSSED", own[uid], name))
            """);
        var links = await PyLabview.RunAsync(setup.Bundle, script, [setup.ComposerDirectory, tree.PathOf("bundle")], 60, default);
        Assert.True(links.ExitCode == 0, links.StdErr);
        var lines = links.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(6, lines.Length);
        Assert.All(lines, l => Assert.StartsWith("same ", l));
    }
}
