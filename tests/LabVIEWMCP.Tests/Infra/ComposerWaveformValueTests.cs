using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>A waveform keeps its start time, spacing and samples. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerWaveformValueTests
{
    [Fact]
    public async Task A_waveform_keeps_its_start_time_spacing_and_samples()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-composer-");
        string[] values = ["[2025-06-01T12:00:00Z,0.001,[0,0.5,1.5]]", "", "[[,0.5,[1,2]],[,2,[7]],]", "[,0.25,[3,-4]]"];
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Waveforms.">
              <Constant _name="demo" type="doublewaveform" value="{values[0]}" uid="4201" uid_parent="root" outputs="value:4201.value"/>
              <Constant _name="empty" type="doublewaveform" value="{values[1]}" uid="4202" uid_parent="root" outputs="value:4202.value"/>
              <Constant _name="several" type="{"array{doublewaveform}"}" value="{values[2]}" uid="4203" uid_parent="root" outputs="value:4203.value"/>
              <Control _name="wave" type="doublewaveform" value="{values[3]}" uid="4204" uid_parent="root" outputs="value:"/>
            </VI>
            """);
        var vi = tree.PathOf("Probe.vi");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"), [xml, vi], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var back = tree.PathOf("back.xml");
        run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var read = await File.ReadAllTextAsync(back);
        Assert.All(new[] { ("demo", 0), ("empty", 1), ("several", 2), ("wave", 3) }, x =>
            Assert.Matches($"_name=\"{x.Item1}\"[^>]* value=\"{System.Text.RegularExpressions.Regex.Escape(values[x.Item2])}\"", read));
    }
}
