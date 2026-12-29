using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Give Format Into File and Scan From File any number of values. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerFileFormatValuesTests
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
    public async Task Format_Into_File_and_Scan_From_File_take_as_many_values_as_the_format_names()
    {
        // "%d %.2f %s" with 7, 2.5 and abc was written to a file and scanned back.
        if (await ComposeAsync("""
            <Constant _name="p" type="path" uid="4201" uid_parent="root" value="" outputs="value:4201.v"/>
            <Constant _name="s" type="string" uid="4202" uid_parent="root" value="%d %f %s" outputs="value:4202.v"/>
            <Constant _name="i" type="int32" uid="4203" uid_parent="root" value="7" outputs="value:4203.v"/>
            <Constant _name="d" type="double" uid="4204" uid_parent="root" value="2.5" outputs="value:4204.v"/>
            <Constant _name="t" type="string" uid="4205" uid_parent="root" value="abc" outputs="value:4205.v"/>
            <Node _name="Format Into File" uid="4220" uid_parent="root" inputs="format string:4202.v,input file:4201.v,error in:,input 1:4203.v,input 2:4204.v,input 3:4205.v" outputs="output file refnum:,error out:4220.e"/>
            <Node _name="Scan From File" uid="4250" uid_parent="root" inputs="format string:4202.v,input file:4201.v,error in:4220.e,default value 1:4203.v,default value 2:4204.v,default value 3:4205.v" outputs="output file refnum:,error out:,output 1:4250.a,output 2:4250.b,output 3:4250.c"/>
            <Indicator _name="c" type="string" uid="4260" uid_parent="root" value="" inputs="value:4250.c"/>
            """) is not { } vi) return;
        Assert.Matches("Format Into File\"[^>]*input 3:4205[^>]*", vi.Read);
        Assert.Matches("Scan From File\"[^>]*output 3:", vi.Read);
        Assert.DoesNotContain("default value 4", vi.Read);
        Assert.DoesNotContain("input 4", vi.Read);
    }
}
