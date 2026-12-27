using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The links to a library's typedef (VICC, TDCC) carry the LIBRARY's version, as a subVI link does: so in all 342 such
/// records of 217 VIs of an installed LabVIEW (2026-12-25). The composer wrote 1.0.0.0 for every one.
/// Needs no LabVIEW; SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerTypedefLibraryVersionTests
{
    [Theory]
    [InlineData("14.0.0.0", "14")]
    [InlineData("1.0.0.2", "281474976710658")]
    [InlineData("1.0.0.0", "1")]
    public async Task Links_to_a_librarys_typedef_name_the_librarys_version(string version, string expected)
    {
        if (AixmlComposer.Locate(out _) is null || PyLabview.Locate() is not { } bundle) return;
        using var tree = new TempTree("lvmcp-composer-");
        var fixture = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "remove-from-library", "before");
        foreach (var file in new[] { "Helper.vi", "Inner.vi", "Mode.ctl" })
            File.Copy(Path.Combine(fixture, file), tree.PathOf(file));
        Directory.CreateDirectory(tree.PathOf("Lib"));
        var library = XDocument.Load(Path.Combine(fixture, "Lib", "Lib.lvlib"));
        library.Root!.Elements("Property").Single(p => (string?)p.Attribute("Name") == "NI.Lib.Version").Value = version;
        library.Save(tree.PathOf(Path.Combine("Lib", "Lib.lvlib")));

        var ctl = tree.PathOf("Mode.ctl").Replace("\\", "\\5C");
        await File.WriteAllTextAsync(tree.PathOf("probe.xml"), $$"""
            <VI _name="Probe.vi" description="A library's typedef on the panel and the diagram.">
              <Constant _name="Start" type="uint16{Off,Voltage,Current}" value="1" uid="4210" uid_parent="root" outputs="value:4210.v" ctl="{{ctl}}"/>
              <Indicator _name="Out" type="uint16{Off,Voltage,Current}" value="0" uid="4220" uid_parent="root" inputs="value:4210.v" ctl="{{ctl}}"/>
            </VI>
            """);
        var made = await new AixmlTools().ConvertAixmlToViAsync(tree.PathOf("probe.xml"), tree.PathOf("Probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(made, "errorCode") == 0, Res.Str(made, "errorMessage"));

        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("Probe.vi"), "-m", tree.PathOf("probe-main.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var links = XElement.Load(tree.PathOf("probe-main.xml")).Descendants()
            .Where(e => e.Name.LocalName is "VICC" or "TDCC")
            .Select(e => $"{e.Name.LocalName} {string.Join(":", e.Element("LinkSaveQualName")!.Elements("String").Select(s => s.Value))} {(string?)e.Attribute("VILinkLibVersion")}")
            .Order(StringComparer.Ordinal);
        // one record for the panel, one for the diagram
        Assert.Equal([$"TDCC Lib.lvlib:Mode.ctl {expected}", $"TDCC Lib.lvlib:Mode.ctl {expected}", $"VICC Lib.lvlib:Mode.ctl {expected}"], links);
    }
}
