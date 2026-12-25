using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A link to a library member carries the LIBRARY's version (VILinkLibVersion). The composer wrote 1.0.0.0 whatever the
/// library said: copies of NI's Equation Explorer.vi and N channel Pulse and Transition Measurements.vi, whose
/// polymorphic calls go into libraries of version 14.0.0.0, loaded broken (2026-12-25).
/// Needs no LabVIEW; SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerLinkLibraryVersionTests
{
    [Theory]
    [InlineData("14.0.0.0", "14")]
    [InlineData("1.0.0.0", "1")]
    [InlineData("1.0.0.2", "281474976710658")]      // four u16, the major highest
    [InlineData("32.0.0.0", "9007199254740992")]    // a major above 31 does not fit the compact form
    public async Task Links_to_library_members_name_the_librarys_version(string version, string expected)
    {
        if (AixmlComposer.Locate(out _) is null || PyLabview.Locate() is not { } bundle) return;
        using var tree = new TempTree("lvmcp-composer-");
        var fixture = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "remove-from-library", "before");
        foreach (var file in new[] { "Helper.vi", "Inner.vi", "Mode.ctl" })
            File.Copy(Path.Combine(fixture, file), tree.PathOf(file));
        Directory.CreateDirectory(tree.PathOf("Lib"));
        var library = XDocument.Load(Path.Combine(fixture, "Lib", "Lib.lvlib"));
        library.Root!.Elements("Property").Single(p => (string?)p.Attribute("Name") == "NI.Lib.Version").Value = version;
        library.Root.Add(new XElement("Item", new XAttribute("Name", "Choose.vi"), new XAttribute("Type", "VI"),
            new XAttribute("URL", "../../Choose.vi")));
        library.Save(tree.PathOf(Path.Combine("Lib", "Lib.lvlib")));

        await ComposeAsync(tree, "Choose", """
            <VI _name="Choose.vi" description="A polymorphic VI of one instance.">
              <Call uid="4210" uid_parent="root" target="Lib.lvlib:Helper.vi" inputs="Mode:" outputs="Out:"/>
            </VI>
            <?lvmcp polymorph uids="4210" id="1"?>
            """);
        await ComposeAsync(tree, "Caller", """
            <VI _name="Caller.vi" description="Calls through a polymorphic library member.">
              <Constant type="uint16" value="2" uid="4200" uid_parent="root" outputs="value:4200.v"/>
              <Call uid="4210" uid_parent="root" target="Lib.lvlib:Choose.vi" adapt="true" instance="Lib.lvlib:Helper.vi" inputs="Mode:4200.v" outputs="Out:4210.o"/>
              <Indicator _name="Out" type="double" value="0" uid="4220" uid_parent="root" inputs="value:4210.o"/>
            </VI>
            """);

        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("Caller.vi"), "-m", tree.PathOf("caller-main.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var links = XElement.Load(tree.PathOf("caller-main.xml")).Descendants()
            .Where(e => e.Name.LocalName is "VIVI" or "IUVI" or "VIPV" or "PUPV")
            .Select(e => $"{e.Name.LocalName} {(string?)e.Attribute("VILinkLibVersion")}").Order(StringComparer.Ordinal);
        Assert.Equal([$"IUVI {expected}", $"PUPV {expected}", $"VIPV {expected}", $"VIVI {expected}"], links);
    }

    private static async Task ComposeAsync(TempTree tree, string name, string document)
    {
        await File.WriteAllTextAsync(tree.PathOf(name + ".xml"), document);
        var made = await new AixmlTools().ConvertAixmlToViAsync(tree.PathOf(name + ".xml"), tree.PathOf(name + ".vi"), checkExecutable: false);
        Assert.True(Res.Int(made, "errorCode") == 0, Res.Str(made, "errorMessage"));
    }
}
