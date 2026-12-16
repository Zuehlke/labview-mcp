using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A member of an .llb is extracted INTO the output folder whatever it is called (patches.json
/// `member-name-backslash-*`, `member-ext-backslash-llb`, 2026-12-16). Upstream's character class
/// missed the backslash, so `--keep-names` - which resolve.py runs on every .llb a project brings -
/// joined a section named `..\..\x` to the folder as it stands and wrote outside it.
///
/// The container is built here from an XML of two named blocks, one per patched code path: UCRF (a
/// member file) and PLM2 (a generic block's `.bin`). SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class PylabviewMemberNameTests
{
    [Theory]
    [InlineData(@"..\..\escaped.bat", "..-..-escaped")]
    [InlineData(@"..\../escaped.bat", "..-..-escaped")]
    [InlineData("ordinary name.vi", "ordinary name")]
    public async Task A_member_is_written_inside_the_output_folder(string member, string expectedBase)
    {
        if (PyLabview.Locate() is not { } bundle) return;
        var root = Path.Combine(Path.GetTempPath(), "llbname-" + Guid.NewGuid().ToString("n")[..8]);
        try
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "a", "b", "out");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(source, "member.bin"), "echo a member that is no RSRC file, long enough for a header");
            await File.WriteAllBytesAsync(Path.Combine(source, "block.bin"), [0, 0, 0, 0]);
            await File.WriteAllTextAsync(Path.Combine(source, "llb.xml"), $"""
                <?xml version='1.0' encoding='utf-8'?>
                <RSRC FormatVersion="3" Type="LVAR" Encoding="mac_roman" Int1="0x00000000" Int2="0x00000000">
                  <PLM2>
                    <Section Index="1" Name="{member}" Int5="0x00000000" Format="bin" File="block.bin" />
                  </PLM2>
                  <UCRF>
                    <Section Index="1" Name="{member}" Int5="0x00000000" Format="bin" File="member.bin" />
                  </UCRF>
                </RSRC>
                """);
            var llb = Path.Combine(root, "crafted.llb");
            var build = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
                ["-c", "-m", Path.Combine(source, "llb.xml"), "-i", llb], 120, default);
            Assert.True(build.ExitCode == 0 && File.Exists(llb), build.StdErr);
            var before = Files(root);

            var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
                ["-x", "--keep-names", "-i", llb, "-m", Path.Combine(output, "llb.xml")], 120, default);

            Assert.True(extract.ExitCode == 0, extract.StdErr);
            var written = Files(root).Except(before).ToList();
            Assert.All(written, f => Assert.Equal(output, Path.GetDirectoryName(f)));
            Assert.Contains(written, f => Path.GetFileNameWithoutExtension(f) == expectedBase);
            Assert.Contains(written, f => Path.GetFileName(f) == expectedBase + "_PLM2.bin");
        }
        finally { try { Directory.Delete(root, recursive: true); } catch { /* best effort */ } }
    }

    private static List<string> Files(string root) =>
        [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)];
}
