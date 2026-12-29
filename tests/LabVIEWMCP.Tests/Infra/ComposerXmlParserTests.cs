using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Compose the XML parser's methods. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerXmlParserTests
{
    private static async Task<(XDocument Heap, XDocument Main, string Read)?> ComposeAsync(string elements, string trailer = "")
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Probe.\">\n{elements}\n</VI>\n{trailer}");
        var (vi, back, bundle) = (tree.PathOf("Probe.vi"), tree.PathOf("back.xml"), tree.PathOf("bundle"));
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, vi, "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return (XDocument.Load(Path.Combine(bundle, "Probe_BDHb.xml")), XDocument.Load(Path.Combine(bundle, "Probe.xml")),
            await File.ReadAllTextAsync(back));
    }

    [Fact]
    public async Task The_XML_parsers_methods_are_composed()
    {
        // run with New.vi before and DUXAppendChild behind them: <Data>Data</Data>
        if (await ComposeAsync("""
            <Control _name="doc" type="ref{GenClass.XML_Document.DOMUserDefRef}" uid="4200" uid_parent="root" value="" outputs="value:4200.v"/>
            <Constant _name="tag" type="string" uid="4201" uid_parent="root" value="Data" outputs="value:4201.v"/>
            <Node _name="Invoke Node" uid="4210" uid_parent="root" target="DUXCreateElement" type="{GenClass.XML_Document.DOMUserDefRef}" inputs="doc:4200.v,Tag Name:4201.v" outputs="doc:4210.d,error out:4210.e,New Element:4210.n"/>
            <Node _name="Invoke Node" uid="4214" uid_parent="root" target="DUXGetXML" type="{GenClass.XML_Document.DOMUserDefRef}" inputs="doc:4210.d,error in (no error):4210.e" outputs="doc:,error out:,XML:4214.x"/>
            <Indicator _name="xml" type="string" uid="4220" uid_parent="root" value="" inputs="value:4214.x"/>
            """) is not { } vi) return;
        Assert.Matches("target=\"DUXCreateElement\"[^>]*Tag Name:4201", vi.Read);
        Assert.Matches("target=\"DUXGetXML\"[^>]*XML:4214.XML", vi.Read);
    }
}
