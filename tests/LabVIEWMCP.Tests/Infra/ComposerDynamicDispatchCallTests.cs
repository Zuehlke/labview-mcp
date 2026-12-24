using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A dynamic dispatch call carries the marks LabVIEW saves.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerDynamicDispatchCallTests
{
    [Fact]
    public async Task A_dynamic_dispatch_call_marks_its_dynamic_terminals()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        // either bitness: InstalledLabView.Ni is the 32-bit tree, and Nowhere where LabVIEW is hidden
        var root = new[] { InstalledLabView.Ni, InstalledLabView.Ni.Replace(" (x86)", "") }.Where(Directory.Exists)
            .SelectMany(ni => Directory.EnumerateDirectories(ni, "LabVIEW 20*"))
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "vi.lib", "ActorFramework", "Message", "Message.lvclass")));
        if (root is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Dynamic call.">
              <Constant _name="m" type="ref{UDClassInst}" class="Actor Framework.lvlib\3AMessage.lvclass" value="" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Constant _name="a" type="ref{UDClassInst}" class="Actor Framework.lvlib\3AActor.lvclass" value="" uid="4202" uid_parent="root" outputs="value:4202.v"/>
              <Call target="Actor Framework.lvlib\3AMessage.lvclass\3ADo.vi" uid="4203" uid_parent="root" inputs="Message:4201.v,Actor in:4202.v"/>
            </VI>
            """);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, tree.PathOf("Probe.vi"), "--labview-root", root, "--keep", tree.PathOf("bundle")], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var node = XDocument.Load(tree.PathOf("bundle/Probe_BDHb.xml")).Descendants().Single(e => e.Attribute("class")?.Value == "dynIUse");
        Assert.Equal(0x80, (int)node.Element("objFlags")! & 0x80);
        Assert.Contains(node.Element("termList")!.Elements(), t => ((int?)t.Element("dco")!.Element("objFlags") & 0x1000) == 0x1000);
    }
}
