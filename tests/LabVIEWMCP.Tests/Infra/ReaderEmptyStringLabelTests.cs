using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Keep the label of an empty string constant. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ReaderEmptyStringLabelTests
{
    /// <summary>One of NI's shipping examples, of either bitness; null where none is installed or LabVIEW is hidden.</summary>
    private static string? ExampleVi(string relative) =>
        LabViewPresence.Hidden ? null
            : new[] { InstalledLabView.Ni, @"C:\Program Files\National Instruments" }.Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateDirectories(d, "LabVIEW 20*"))
                .Select(d => Path.Combine(d, "examples", relative)).LastOrDefault(File.Exists);

    [Fact]
    public async Task A_labelled_empty_string_constant_keeps_its_name()
    {
        // it names the user event NI's Pre Launch Init.vi creates from it; <FixedConst> has no place for a label
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var vi = ExampleVi(@"Design Patterns\Actor Framework\Classes\Customer\Pre Launch Init.vi");
        if (vi is null) return;
        using var tree = new TempTree("lvmcp-reader-");
        var back = tree.PathOf("back.xml");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Matches("<Constant _name=\"Item\" type=\"string\"", await File.ReadAllTextAsync(back));
    }
}
