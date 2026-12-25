using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A ring control bound to its typedef, and a part's own caption (2026-12-25).
/// SKIPS without the bundled interpreter; the first also without NI's PID library.
/// </summary>
public sealed class RingControlTypedefTests
{
    private static async Task<(int Exit, string Text)> Tool(AixmlComposer.Setup setup, string script, params string[] arguments)
    {
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), arguments, 300, default);
        return (run.ExitCode, run.ExitCode == 0 && script == "vi2aixml.py" ? await File.ReadAllTextAsync(arguments[1]) : run.StdOut + run.StdErr);
    }

    [Fact]
    public async Task A_ring_control_is_bound_to_its_typedef_in_the_file()
    {
        const string library = @"vi.lib\addons\control\pid\pid.llb";
        var root = new[] { InstalledLabView.Ni, LabViewPresence.Hidden ? "" : @"C:\Program Files\National Instruments" }.Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateDirectories(d, "LabVIEW 20*")).LastOrDefault(d => Path.Exists(Path.Combine(d, library)));
        if (AixmlComposer.Locate(out _) is not { } setup || root is null) return;
        using var tree = new TempTree("lvmcp-ring-");
        var ctl = Path.Combine(root, library, "PID Structure.ctl").Replace(@"\", @"\5C");
        await File.WriteAllTextAsync(tree.PathOf("a.xml"), $"""
            <VI _name="a.vi" description="d">
              <Control _name="PID Topology" type="uint16" items="Academic (Standard),Parallel,Series" style="Ring" uid="4200" uid_parent="root" value="0" outputs="value:" ctl="{ctl}"/>
            </VI>
            """);
        var made = await Tool(setup, "aixml2vi.py", tree.PathOf("a.xml"), tree.PathOf("a.vi"));
        Assert.True(made.Exit == 0, made.Text);
        // left to LabVIEW's Replace, so composing alone lost the link
        Assert.Contains("typedefBound control|PID Topology|", made.Text);
        Assert.DoesNotContain("typedefNotBound", made.Text);
    }

    [Fact]
    public async Task A_slide_does_not_show_the_caption_of_the_part_it_was_cut_from()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-slide-");
        await File.WriteAllTextAsync(tree.PathOf("a.xml"), """
            <VI _name="a.vi" description="d">
              <Indicator _name="Load" type="uint8" uid="4200" uid_parent="root" value="0" inputs="value:"/>
            </VI>
            <?lvmcp fpclass uid="4200" class="stdSlide" rsrc="21909"?>
            """);
        var made = await Tool(setup, "aixml2vi.py", tree.PathOf("a.xml"), tree.PathOf("a.vi"));
        Assert.True(made.Exit == 0, made.Text);
        var read = await Tool(setup, "vi2aixml.py", tree.PathOf("a.vi"), tree.PathOf("b.xml"));
        Assert.Contains("_name=\"Load\"", read.Text);
        Assert.DoesNotContain("File Progress", read.Text);
    }
}
