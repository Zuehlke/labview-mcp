using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>A control bound to a typedef keeps its own default. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerTypedefDefaultTests
{
    [Fact]
    public async Task A_control_bound_to_a_typedef_keeps_its_own_default()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-composer-");
        var ctl = tree.PathOf("Person.ctl");
        var made = await new TypedefCreateTools().CreateTypedefAsync(ctl, "cluster{uint32.ID,string.Name}", route: "file");
        Assert.True(File.Exists(ctl), made);
        // LabVIEW's own save stamps the type with its modification time; the file route writes 0
        var patch = tree.PathOf("stamp.py");
        await File.WriteAllTextAsync(patch, """
            import os, sys
            sys.path.insert(0, sys.argv[1])
            import lvheap
            d = os.path.join(sys.argv[3], "ctl")
            os.makedirs(d)
            main = lvheap.extract(sys.argv[2], d)
            text = open(main, encoding="utf-8").read()
            assert text.count('Flag1="0x0"') > 0, text.count("Flag1")
            open(main, "w", encoding="utf-8").write(text.replace('Flag1="0x0"', 'Flag1="0xD294E5B4"'))
            lvheap.rebuild(main, sys.argv[2])
            """);
        var stamped = await PyLabview.RunAsync(setup.Bundle, patch, [setup.ComposerDirectory, ctl, tree.PathOf("stamped")], 300, default);
        Assert.True(stamped.ExitCode == 0, stamped.StdErr);
        var xml = tree.PathOf("probe.xml");
        var at = ctl.Replace("\\", "\\5C");
        await File.WriteAllTextAsync(xml, $$"""
            <VI _name="Probe.vi" description="Bound.">
              <Control _name="own" type="cluster{uint32.ID,string.Name}" value="[7,Smith]" ctl="{{at}}" uid="4201" uid_parent="root" outputs="value:"/>
              <Control _name="plain" type="cluster{uint32.ID,string.Name}" value="[0,]" ctl="{{at}}" uid="4202" uid_parent="root" outputs="value:"/>
            </VI>
            """);
        var bundle = tree.PathOf("bundle");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, tree.PathOf("Probe.vi"), "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var stamp = XDocument.Load(Path.Combine(bundle, "Probe.xml")).Descendants("TypeDesc")
            .First(t => t.Attribute("Type")?.Value == "TypeDef").Attribute("Flag1")!.Value;
        Assert.NotEqual(0u, Convert.ToUInt32(stamp, 16));
        var bound = XDocument.Load(Path.Combine(bundle, "Probe_FPHb.xml")).Descendants("ddo")
            .Where(d => d.Attribute("class")?.Value == "typeDef").ToList();
        Assert.Equal(2, bound.Count);
        Assert.Equal(["", "True"], bound.Select(d => d.Element("kSLHDefaultValueMatchesCtlVI")!.Value).Order());
        Assert.All(bound, d => Assert.Equal(Convert.ToUInt32(stamp, 16), Convert.ToUInt32(d.Element("stamp")?.Value ?? "0", 16)));
    }
}
