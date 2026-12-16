using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A Python Node's marshalling options survive AIXML (issue #245): marshalNumPy and
/// marshalNamedTuple name the arguments, the composer sets the Class0184 fields NI's examples carry
/// (Tag027A NumPy, Tag027B named tuple on an input, Tag027C on the return value) and the reader
/// reads them back. Run in LabVIEW by t287. SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class PythonNodeMarshalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pymarshal-" + Guid.NewGuid().ToString("n")[..8]);

    public PythonNodeMarshalTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Document(string marshal) => $$"""
        <VI _name="pym.vi" description="Python Node marshalling">
          <Control _name="a" type="array{double}" value="[1]" outputs="value:4200.v" uid="4200" uid_parent="root"/>
          <Control _name="b" type="cluster{int32.i,int32.j}" value="[1,2]" outputs="value:4201.v" uid="4201" uid_parent="root"/>
          <Constant _name="m" type="path" value="" outputs="value:4202.v" uid="4202" uid_parent="root"/>
          <Constant _name="f" type="string" value="f" outputs="value:4203.v" uid="4203" uid_parent="root"/>
          <Node _name="Open Python Session" inputs="python version:,python path:,error in (no error):" outputs="session out:4210.s,error out:4210.e" uid="4210" uid_parent="root"/>
          <Node _name="Python Node" {{marshal}} inputs="session in:4210.s,module path:4202.v,function name:4203.v,error in (no error):4210.e,return type:4201.v,input parameter:4200.v,input parameter:4201.v" outputs="session out:,error out:,return value:4211.r" uid="4211" uid_parent="root"/>
          <Indicator _name="r" type="cluster{int32.i,int32.j}" value="[0,0]" inputs="value:4211.r" uid="4240" uid_parent="root"/>
        </VI>
        """;

    private async Task<(PyLabview.Run Run, string Vi)> Compose(AixmlComposer.Setup setup, string marshal)
    {
        var xml = Path.Combine(_dir, "pym.xml");
        var vi = Path.Combine(_dir, "pym.vi");
        await File.WriteAllTextAsync(xml, Document(marshal));
        return (await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            ["--parts", setup.PartsDirectory, xml, vi], 300, default), vi);
    }

    [Fact]
    public async Task The_marshalling_options_reach_the_file_and_come_back()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var (run, vi) = await Compose(setup, "marshalNumPy=\"1\" marshalNamedTuple=\"return,2\"");
        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);

        var main = Path.Combine(_dir, "x", "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(main)!);
        var extract = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", main], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var flags = XElement.Load(Path.Combine(_dir, "x", "a_BDHb.xml")).Descendants("dco")
            .Where(d => (string?)d.Attribute("class") == "Class0184")
            .Select(d => string.Concat("ABC".Where(c => d.Element("Tag027" + c)?.Value == "True")));
        Assert.Equal(["C", "A", "B"], flags);       // the return value, then the two input parameters

        var back = Path.Combine(_dir, "back.xml");
        var read = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 120, default);
        Assert.True(read.ExitCode == 0, read.StdErr);
        var node = XElement.Load(back).Elements("Node").Single(n => (string?)n.Attribute("_name") == "Python Node");
        Assert.Equal("1", (string?)node.Attribute("marshalNumPy"));
        Assert.Equal("return,2", (string?)node.Attribute("marshalNamedTuple"));
        // the composer writes no type labels, by which alone the reader knew these two: both wires
        // were gone from the export, and the regenerated VI was broken (test project, 2026-12-16)
        Assert.Contains("module path:4202.value,function name:4203.value,", (string?)node.Attribute("inputs"));
    }

    [Theory]
    [InlineData("marshalNumPy=\"3\"")]          // only two input parameters
    [InlineData("marshalNumPy=\"a\"")]
    [InlineData("marshalNumpy=\"1\"")]          // a misspelled attribute is refused, not dropped
    public async Task An_option_that_names_nothing_is_refused(string marshal)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var (run, _) = await Compose(setup, marshal);
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("UNSUPPORTED", run.StdOut + run.StdErr);
    }
}
