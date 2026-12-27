// NamesOutsideAsciiTests.cs - names with umlauts on the server's side (2026-12-24): LabVIEW writes a
// name in Windows-1252 and a path holding one as PTH2 in UTF-8. class-routes/umlaut/caller.vi was
// saved by LabVIEW 2026 and calls Erhöhe.vi and accessors of Gerät.lvclass. The Python side is
// NamesOutsideAscii in Python/test_class_routes.py.
using System.Text;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

[Collection("StaleInMemoryGuard")]
public sealed class NamesOutsideAsciiTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "umlaut-" + Guid.NewGuid().ToString("n")[..8]);
    private readonly Dictionary<string, (string, bool)> _held = new(StringComparer.OrdinalIgnoreCase);

    public NamesOutsideAsciiTests()
    {
        Directory.CreateDirectory(_dir);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(_held);
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Caller => Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures",
                                                 "class-routes", "umlaut", "caller.vi");

    private static byte[] Pth2(string kind, params string[] parts)
    {
        var body = new List<byte>(Encoding.ASCII.GetBytes(kind));
        foreach (var part in parts.Select(Encoding.UTF8.GetBytes))
            body.AddRange([(byte)(part.Length >> 8), (byte)part.Length, .. part]);
        return [.. "PTH2"u8, 0, 0, 0, (byte)body.Count, .. body];
    }

    [Theory]
    [InlineData("abs ", 0)]
    [InlineData("rel ", 1)]
    [InlineData("!pth", 2)]
    [InlineData("unc ", 3)]
    public void A_PTH2_path_is_read_as_a_PTH0_one(string kind, int expected)
    {
        byte[] block = [7, .. "PTHx"u8, .. Pth2(kind, "", "Größe.vi")];
        var at = FlatPath.IndexIn(block);
        Assert.Equal(5, at);
        var path = FlatPath.Parse(block, at)!;
        Assert.Equal(expected, path.Kind);
        Assert.Equal(["", "Größe.vi"], path.Parts);
        Assert.Equal(block.Length, path.End);
        Assert.Null(FlatPath.Parse(block.AsSpan(..^1), at));
        Assert.Equal(-1, FlatPath.IndexIn(block, at + 1));
    }

    [Fact]
    public void A_PTH0_path_is_Windows_1252()
    {
        byte[] block = [.. "PTH0"u8, 0, 0, 0, 12, 0, 1, 0, 2, 0, 6, 0xD6, 0x80, .. ".ctl"u8];
        Assert.Equal(["", "Ö€.ctl"], FlatPath.Parse(block, 0)!.Parts);
        block[7]--;
        Assert.Null(FlatPath.Parse(block, 0));
    }

    [Fact]
    public void The_files_a_VI_LabVIEW_saved_links_to_are_seen()
    {
        var linked = ViFile.LinkedPaths(Caller);
        foreach (var file in new[] { "Erhöhe.vi", @"Gerät\Gerät.lvclass", "Größenart.ctl" })
            Assert.Contains(Path.Combine(Path.GetDirectoryName(Caller)!, file), linked);
        Assert.True(ViFile.Links(Caller, "Erhöhe.vi"));
        Assert.True(ViFile.Links(Caller, "Read Länge.vi"));
        Assert.False(ViFile.Links(Caller, "Höhe.vi"));
        Assert.False(ViFile.Links(Caller, "Ωmega.vi"));
        Assert.Contains(ViLinks.Read(File.ReadAllBytes(Caller)), r => r.Type == 1 && r.Parts[^1] == "Erhöhe.vi");
    }

    [Fact]
    public void A_caller_in_the_project_is_found()
    {
        var project = Path.Combine(_dir, "P.lvproj");
        File.WriteAllText(project, "<Project/>");
        File.Copy(Caller, Path.Combine(_dir, "Prüfe Gerät.vi"));
        var found = CallerScan.Find(project, [Path.Combine(_dir, "Erhöhe.vi")], [], [], [".vi"]);
        Assert.Equal([Path.Combine(_dir, "Prüfe Gerät.vi")], found.NotInProject);
    }

    [Theory]
    [InlineData("Größe", true)]
    [InlineData("Café – 5 €", true)]
    [InlineData("Ωmega", false)]
    [InlineData("Прибор", false)]
    [InlineData("Łódź", false)]
    [InlineData("Pumpe 😀", false)]
    public void A_name_Windows_1252_lacks_is_named(string name, bool fine)
    {
        var problem = AnsiText.NameProblem("className", name);
        Assert.Equal(fine, problem is null);
        if (!fine) Assert.StartsWith("nameNotCp1252: className '" + name + "' holds ", problem);
        if (!fine) Assert.Throws<ArgumentException>(() => LvClass.ParseFields("double." + name));
        else Assert.Equal(name, FlatDefaults.FromPyLabview(FlatDefaults.AsPyLabview(name)));
    }

    [Fact]
    public async Task A_class_and_its_accessors_are_written_with_umlauts_and_no_LabVIEW()
    {
        if (PyLabview.Locate() is null || StatusTools.ScriptsDirectory() is null || AixmlComposer.Locate(out _) is null) return;
        if (AixmlBackend.LabViewInUse() is null) return;   // no LabVIEW installed: nothing says which version to stamp
        var cls = Path.Combine(_dir, "Größe", "Größe.lvclass");
        var written = await ClassFileRoute.CreateAsync(
            new(cls, LvClass.ParseFields("double.Länge,string.Maß"), null, [], null), 180, CancellationToken.None);
        Assert.True(written.Kind is null, written.Kind + ": " + written.Detail);
        var (made, why, more) = await AccessorFileRoute.CreateAsync(
            new(cls, true, true, true, true, false, "", 0, null, false), 180, CancellationToken.None);
        Assert.True(made is not null, why + ": " + more);
        foreach (var vi in new[] { "Read Länge.vi", "Write Länge.vi", "Read Maß.vi", "Write Maß.vi" })
        {
            var file = Path.Combine(_dir, "Größe", vi);
            Assert.Equal(["Größe.lvclass"], ViFile.Owners(file));
            Assert.Contains(cls, ViFile.LinkedPaths(file));
        }
        var fields = await ClassBindTools.PrivateDataFields.ReadAsync(cls, 180, ct: CancellationToken.None);
        Assert.Equal(["Länge", "Maß"], fields.Labels);
    }

    [Fact]
    public async Task An_unspellable_name_leaves_nothing_behind()
    {
        var folder = Path.Combine(_dir, "Ωmega");
        Assert.Contains("nameNotCp1252", await new ClassTools().CreateInterfaceAsync("Ωmega", folder));
        Assert.Contains("nameNotCp1252", await new ClassTools().CreateClassAsync("Ωmega", folder));
        Assert.Contains("nameNotCp1252", await new ClassTools().CreateClassAsync("Omega", folder, fields: "double.Ω"));
        Assert.False(Directory.Exists(folder));
    }
}
