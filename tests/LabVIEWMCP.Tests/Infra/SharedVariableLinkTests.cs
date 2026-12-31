using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The link record of a Shared Variable node beyond a network variable of a plain type (issue #340, 2026-12-31). The
/// fixtures are the LIbd and LIvi blocks LabVIEW 2026 saved for NI's Shared Variable Client, its two variables made
/// network or single-process, with a real-time FIFO, a typedef, and a cluster typedef holding an enum typedef. One
/// record pylabview could not read left the whole block binary, and a composed node came back `Not linked`.
/// SKIPS without the bundled interpreter.
/// </summary>
public sealed class SharedVariableLinkTests
{
    private const string Client = @"Data Communication\Shared Variable\Shared Variable Client - Variable Nodes.vi";

    private static byte[] Block(string variant, string tag) => File.ReadAllBytes(Path.Combine(
        RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "shared-variable-links", $"{variant}.{tag}.bin"));

    private static async Task RunAsync(string script, params string[] args)
    {
        var setup = AixmlComposer.Locate(out _)!;
        var path = script == "readRSRC.py"
            ? Path.Combine(setup.Bundle.Directory, "app", "pylabview", script) : Path.Combine(setup.ComposerDirectory, script);
        var run = await PyLabview.RunAsync(setup.Bundle, path, args, 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
    }

    /// <summary>The VI extracted, and the main XML with its link blocks replaced by raw bytes.</summary>
    private static async Task<string> WithBlocksAsync(TempTree tree, string vi, params (string Tag, byte[] Bytes)[] blocks)
    {
        Directory.CreateDirectory(tree.PathOf("raw"));
        var main = tree.PathOf(@"raw\Client.xml");
        await RunAsync("readRSRC.py", "-x", "-i", vi, "-m", main);
        var xml = XDocument.Load(main);
        foreach (var (tag, bytes) in blocks)
        {
            var section = xml.Descendants(tag).Single().Element("Section")!;
            section.RemoveNodes();
            section.SetAttributeValue("Format", "bin");
            section.SetAttributeValue("File", $"Client_{tag}.bin");
            await File.WriteAllBytesAsync(tree.PathOf($@"raw\Client_{tag}.bin"), bytes);
        }
        xml.Save(main);
        return main;
    }

    private static async Task<XDocument> ExtractAsync(TempTree tree, string vi, string folder)
    {
        Directory.CreateDirectory(tree.PathOf(folder));
        var main = tree.PathOf(Path.Combine(folder, "V.xml"));
        await RunAsync("readRSRC.py", "-x", "-i", vi, "-m", main);
        return XDocument.Load(main);
    }

    [Theory]
    [InlineData("network", 0, true)]
    [InlineData("network-fifo", 0, true)]
    [InlineData("network-typedef", 1, true)]
    [InlineData("network-two-typedefs", 2, false)]      // its VI was broken, and LabVIEW keeps no LIvi record then
    [InlineData("single-process", 0, true)]
    [InlineData("single-process-fifo", 0, true)]
    [InlineData("single-process-typedef", 1, true)]
    [InlineData("single-process-two-typedefs", 2, false)]
    public async Task Every_kind_of_variable_is_read_and_written_back_byte_for_byte(string variant, int typedefs, bool hasVi)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-svlink-");
        var (doc, probe, raw, again) = (tree.PathOf("p.xml"), tree.PathOf("Client.vi"), tree.PathOf("Raw.vi"), tree.PathOf("Again.vi"));
        await File.WriteAllTextAsync(doc, """
            <VI _name="Client.vi" description="Probe.">
              <Constant _name="a" type="cluster{uint16{Off,Slow}.Mode,double.Value,string.Name}" uid="4200" uid_parent="root" value="[0,0,]" outputs="value:4200.value"/>
              <Indicator _name="b" type="cluster{uint16{Off,Slow}.Mode,double.Value,string.Name}" uid="4201" uid_parent="root" value="[0,0,]" inputs="value:4200.value"/>
            </VI>
            """);
        await RunAsync("aixml2vi.py", doc, probe);
        (string Tag, byte[] Bytes)[] blocks = hasVi
            ? [("LIbd", Block(variant, "LIbd")), ("LIvi", Block(variant, "LIvi"))] : [("LIbd", Block(variant, "LIbd"))];
        await RunAsync("readRSRC.py", "-c", "-m", await WithBlocksAsync(tree, probe, blocks), "-i", raw);

        var read = await ExtractAsync(tree, raw, "read");
        foreach (var (tag, _) in blocks) Assert.Equal("inline", (string?)read.Descendants(tag).Single().Element("Section")!.Attribute("Format"));
        var nodes = read.Descendants("HpVL").ToArray();
        Assert.Equal(2, nodes.Length);
        Assert.All(nodes, n => Assert.Equal(typedefs, n.Elements("VRTC").Count()));
        Assert.All(nodes, n => Assert.Equal(2 + typedefs, n.Elements("TypeDesc").Count()));

        await RunAsync("readRSRC.py", "-c", "-m", tree.PathOf(@"read\V.xml"), "-i", again);
        var file = await File.ReadAllBytesAsync(again);
        foreach (var (tag, bytes) in blocks) Assert.True(file.AsSpan().IndexOf(bytes) >= 0, $"{variant} {tag} was written differently");
    }

    [Fact]
    public async Task A_composed_node_names_the_typedef_from_where_the_new_VI_lies()
    {
        if (AixmlComposer.Locate(out _) is null || ShippingExamples.Find(Client) is not { } ni) return;
        using var tree = new TempTree("lvmcp-svlink-");
        Directory.CreateDirectory(tree.PathOf(@"src\sub\deep"));
        var (vi, doc, far) = (tree.PathOf(@"src\Client.vi"), tree.PathOf("a.xml"), tree.PathOf(@"src\sub\deep\Far.vi"));
        await File.WriteAllTextAsync(tree.PathOf(@"src\Value.ctl"), "");      // only its place is asked for
        await RunAsync("readRSRC.py", "-c", "-m", await WithBlocksAsync(tree, ni, ("LIbd", Block("single-process-typedef", "LIbd")),
            ("LIvi", Block("single-process-typedef", "LIvi"))), "-i", vi);
        await RunAsync("vi2aixml.py", vi, doc);
        Assert.DoesNotContain("link not carried", await File.ReadAllTextAsync(doc));
        await RunAsync("aixml2vi.py", doc, far);

        var links = await ExtractAsync(tree, far, "far");
        Assert.Equal(2, links.Descendants("HpVL").Count());
        Assert.Equal(2, links.Descendants("VIVl").Count());
        var typedefs = links.Descendants("VRTC").ToArray();
        Assert.Equal(4, typedefs.Length);
        Assert.All(typedefs, t => Assert.Null(t.Attribute("lvmcp_file")));
        Assert.All(typedefs, t => Assert.Equal(["", "", "", "Value.ctl"],
            t.Element("LinkSavePathRef")!.Elements("String").Select(x => x.Value)));
    }

    [Fact]
    public async Task An_unread_link_block_is_said_in_the_export()
    {
        if (AixmlComposer.Locate(out _) is null || ShippingExamples.Find(Client) is not { } ni) return;
        using var tree = new TempTree("lvmcp-svlink-");
        var bytes = Block("network", "LIbd");
        bytes[bytes.AsSpan().IndexOf("HpVL"u8)] = (byte)'?';          // a record nobody knows
        var (vi, doc) = (tree.PathOf("Client.vi"), tree.PathOf("a.xml"));
        await RunAsync("readRSRC.py", "-c", "-m", await WithBlocksAsync(tree, ni, ("LIbd", bytes)), "-i", vi);
        await RunAsync("vi2aixml.py", vi, doc);

        var fields = ControlLooks.NotCarriedFields(doc, notes: true).ToDictionary(f => f.Key, f => f.Value);
        var lines = fields["linkNotCarried"]!.AsArray().Select(l => (string)l!).ToArray();
        Assert.Equal(3, lines.Length);
        Assert.Contains("LIbd (the block diagram's links) could not be read", lines);
        Assert.Contains(lines, l => l.StartsWith("Shared Variable 'Monitor Value 1' (uid ", StringComparison.Ordinal));
        Assert.Contains("regenerate: false", (string)fields["linkNote"]!);
    }
}
