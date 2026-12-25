using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Name the installation's typedefs in an export. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ReaderInstallationTypedefTests
{
    [Theory]
    [InlineData(@"Object-Oriented Programming\Actors and Interfaces\Nested\Nested Messages\Lookup Value Msg\Send Lookup Value.vi",
        "_name=\"Message Priority [^>]*ctl=\"[^\"]*Message Priority.ctl\"", "typedef not carried")]
    // ctl= on an array names its ELEMENT's typedef: a matrix written so came back with a matrix per element
    [InlineData(@"Numerics\Numeric Functions.vi", "_name=\"Real Matrix Addend 1[^>]* arrayctl=\"[^\"]*Real Matrix NI_Silver.ctl", "Real Matrix[^>]* ctl=")]
    public async Task A_typedef_of_the_installation_is_named_or_reported(string example, string expected, string unwanted)
    {
        // NI's `<vilib>|...|X.ctl` links were dropped with no word: 75 bindings in 56 shipping examples
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var ni = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "National Instruments");
        var vi = !Directory.Exists(ni) ? null : Directory.EnumerateDirectories(ni, "LabVIEW 20*").Select(d => Path.Combine(d, "examples", example)).LastOrDefault(File.Exists);
        if (vi is null) return;
        using var tree = new TempTree("lvmcp-reader-");
        var back = tree.PathOf("back.xml");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var read = await File.ReadAllTextAsync(back);
        Assert.Matches(expected, read);
        Assert.DoesNotMatch(unwanted, read);
    }
}
