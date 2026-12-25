using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A class's Property Node with nothing wired to its reference (a DQMH VI, 2026-12-25): no wire says the
/// class, so the export has to. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ClassNodeUnwiredReferenceTests
{
    private static async Task<(int Exit, string Text)> Tool(AixmlComposer.Setup setup, string script, params string[] arguments)
    {
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), arguments, 300, default);
        return (run.ExitCode, run.ExitCode == 0 && script == "vi2aixml.py" ? await File.ReadAllTextAsync(arguments[1]) : run.StdOut + run.StdErr);
    }

    [Fact]
    public async Task The_export_names_the_class_and_composes_again()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-classnode-");
        // a copy beside the document: the search looks around it first, and other tests keep a Motor in %TEMP%
        var fixture = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "classprop");
        foreach (var file in Directory.EnumerateFiles(fixture, "*", SearchOption.AllDirectories))
        {
            var copy = tree.PathOf(Path.GetRelativePath(fixture, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
        await File.WriteAllTextAsync(tree.PathOf("a.xml"), """
            <VI _name="a.vi" description="d">
              <Node _name="Property Node" type="{Motor.lvclass}" fields="read+Speed" uid="4201" uid_parent="root" inputs="reference:" outputs="Speed:4201.v"/>
              <Indicator _name="v" type="double" value="0" uid="4202" uid_parent="root" inputs="value:4201.v"/>
            </VI>
            """);
        foreach (var (from, to) in new[] { ("a", "b"), ("b", "c") })
        {
            var made = await Tool(setup, "aixml2vi.py", tree.PathOf(from + ".xml"), tree.PathOf(from + ".vi"));
            Assert.True(made.Exit == 0, made.Text);
            var read = await Tool(setup, "vi2aixml.py", tree.PathOf(from + ".vi"), tree.PathOf(to + ".xml"));
            Assert.Contains("<?lvmcp classes uid=\"4201\" names=\"Motor.lvclass\"?>", read.Text);
        }
    }
}
