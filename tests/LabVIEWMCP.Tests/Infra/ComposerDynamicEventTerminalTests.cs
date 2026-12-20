using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A composed Event Structure SHOWS its dynamic event terminals, and a registration refnum routed
/// in through a tunnel no frame reads is wired straight onto the left one - as LabVIEW draws a
/// structure wired by hand (the user, 2026-12-13: "So müsste das Icon aussehen, beim User Events
/// Eingang", a structure dropped and wired beside ours and saved). Read off that save and NI's
/// Dynamic Event Generation.vi: the dynamic terminals' terms carry 0x8040 (left, wired) and 0x40
/// (right) - the part cut from Radio Buttons.vi carried 0x800000 on both, LabVIEW's HIDDEN bit
/// (pylv-show-dynamic-events.py's A/B of 2026-09-10). The user-event skeleton composed that way
/// ran Ticks Received = 5 in LabVIEW 2026, rendered with the terminal drawn and no extra tunnel.
/// A tunnel a frame READS is kept. The registration is taken off the RIGHT terminal again for
/// what follows the structure on its diagram, instead of a wire around it. SKIPS where the bundled interpreter or the composer is missing.
/// </summary>
public sealed class ComposerDynamicEventTerminalTests : IDisposable
{
    private const int Hidden = 0x800000;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dynterm-" + Guid.NewGuid().ToString("n")[..8]);

    public ComposerDynamicEventTerminalTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static readonly string Skeleton =
        Path.Combine(RepoTree.Root, "scripts", "aixml-skeletons", "user-event-two-loops.xml");

    /// <summary>The skeleton as the server hands it to the composer: written in the short form
    /// (no uid_parent, no self-named outputs), expanded first.</summary>
    private static async Task<string> SkeletonAsync() =>
        AixmlShorthand.Expand(await File.ReadAllTextAsync(Skeleton)).Xml;

    /// <summary>Compose the document, extract it again, answer the composer's stdout and the
    /// block diagram heap's Event Structure.</summary>
    private async Task<(string Report, XElement Event)?> ComposedEventAsync(string document, string name)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        var xml = Path.Combine(_dir, name + ".xml");
        var vi = Path.Combine(_dir, name + ".vi");
        await File.WriteAllTextAsync(xml, document);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            ["--parts", setup.PartsDirectory, xml, vi], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var back = Path.Combine(_dir, "x-" + name, "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(back)!);
        var extract = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", back], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var heap = XElement.Load(Path.Combine(_dir, "x-" + name, "a_BDHb.xml"));
        return (run.StdOut + run.StdErr, heap.Descendants().Single(e => (string?)e.Attribute("class") == "eventStruct"));
    }

    private static List<long> DynamicTermFlags(XElement ev) =>
        ev.Element("termList")!.Elements()
            .Where(t => (string?)t.Element("dco")?.Attribute("class") == "eventDynDCO")
            .Select(t => long.Parse(t.Element("objFlags")!.Value))
            .ToList();

    [Fact]
    public async Task The_dynamic_terminals_are_shown_and_the_unread_registration_tunnel_is_folded()
    {
        if (await ComposedEventAsync(await SkeletonAsync(), "skeleton") is not { } composed) return;
        var (report, ev) = composed;
        var flags = DynamicTermFlags(ev);
        Assert.Equal(2, flags.Count);
        Assert.All(flags, f => Assert.Equal(0, f & Hidden));
        // BOTH wired: the registration goes in on the left and is taken off the right one again,
        // towards the loop's output tunnel and Unregister For Events (the user, 2026-12-13: "Der
        // Event reg Ausgang wird normalerweise hinten wieder abgenommen") - 0x8040 each
        Assert.All(flags, f => Assert.Equal(0x8000, f & 0x8000));
        // In1 (the registration, read by no frame) is gone; In2, In3 and Out1 stay
        Assert.Equal(3, ev.Element("tunnelList")!.Elements().Count());
        Assert.Contains("unread registration tunnel In1 wired onto the dynamic event terminal", report);
        Assert.Contains("1 consumer(s) of the registration read the right dynamic event terminal", report);
    }

    /// <summary>The reader writes the net off the RIGHT terminal after &lt;/VI&gt; (`dynout`) - it is
    /// sourceless in AIXML - and the composer wires that terminal again: export and recompose keep
    /// both terminals wired. Measured 2026-12-13: the recomposed VI is executable.</summary>
    [Fact]
    public async Task Export_and_recompose_keep_the_right_terminal_wired()
    {
        if (await ComposedEventAsync(await SkeletonAsync(), "first") is null) return;
        var setup = AixmlComposer.Locate(out _)!;
        var export = Path.Combine(_dir, "export.xml");
        var read = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
            [Path.Combine(_dir, "first.vi"), export], 120, default);
        Assert.True(read.ExitCode == 0, read.StdErr);
        var text = await File.ReadAllTextAsync(export);
        Assert.Matches("<\\?lvmcp dynout uid=\"4230\" net=\"[^\"]+\"\\?>", text);
        var (_, ev) = (await ComposedEventAsync(text, "again"))!.Value;
        Assert.All(DynamicTermFlags(ev), f => Assert.Equal(0x8000, f & (0x8000 | Hidden)));
    }

    [Fact]
    public async Task A_registration_tunnel_a_frame_reads_is_kept()
    {
        var document = AixmlShorthand.Expand((await File.ReadAllTextAsync(Skeleton))
            .Replace("<Tunnel _id=\"In1\" uid=\"4241\"", "<Tunnel _id=\"In1\" outputs=\"value:4241.value\" uid=\"4241\"")).Xml;
        Assert.Contains("value:4241.value", document);
        if (await ComposedEventAsync(document, "read") is not { } composed) return;
        var (report, ev) = composed;
        Assert.All(DynamicTermFlags(ev), f => Assert.Equal(0, f & Hidden));
        Assert.Equal(4, ev.Element("tunnelList")!.Elements().Count());
        Assert.DoesNotContain("unread registration tunnel", report);
    }
}
