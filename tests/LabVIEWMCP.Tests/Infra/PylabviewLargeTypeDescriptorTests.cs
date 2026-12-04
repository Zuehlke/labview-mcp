using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A type descriptor longer than 0x7FFF bytes survives a pylabview round trip (patches.json
/// `td-size-4byte-*`, 2026-12-03). LabVIEW writes such a descriptor's size in the 4-byte form (top
/// bit set); upstream pylabview wrote it in 2 bytes, the reader then took the high bit for the
/// 4-byte flag, and every later descriptor of VCTP came back empty. Found through
/// lvai_layout_diagram: its fit-view rebuild of a customer VI holding NI TestStand's 39 kB "TestStand
/// API Numeric Constants" enum left a VI LabVIEW refused with load error code 1, nothing edited; the
/// composer failed the same way on a carrier VI for a large enum.
///
/// Fixture: `Large Enum.ctl`, a typedef of a uint16 enum with 1 200 labels that LabVIEW 2026 saved
/// itself (lvai_create_typedef). Its VCTP holds all three size fields the patch writes: the typedef
/// (main list, `80 00 A4 42`), the enum nested in it (`80 00 A4 2B`) and a main-list enum
/// (`80 00 A4 25`). Unpatched, the rebuilt VCTP differed; patched, every block is byte-identical.
/// SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class PylabviewLargeTypeDescriptorTests
{
    private static readonly string Fixture = Path.Combine(
        RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "large-typedesc", "Large Enum.ctl");

    private static async Task<byte[]> VctpAsync(PyLabview.Bundle bundle, string file, string dir)
    {
        Directory.CreateDirectory(dir);
        var copy = Path.Combine(dir, "a.ctl");
        File.Copy(file, copy, overwrite: true);
        var dump = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-d", "-i", copy, "-m", Path.Combine(dir, "a.xml")], 120, default);
        Assert.True(dump.ExitCode == 0, dump.StdErr);
        return await File.ReadAllBytesAsync(Path.Combine(dir, "a_VCTP.bin"));
    }

    [Fact]
    public async Task A_type_descriptor_past_32_kB_is_rebuilt_byte_for_byte()
    {
        if (PyLabview.Locate() is not { } bundle) return;
        var dir = Path.Combine(Path.GetTempPath(), "largetd-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var xml = Path.Combine(dir, "x", "LargeEnum.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(xml)!);
            var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-x", "-i", Fixture, "-m", xml], 120, default);
            Assert.True(extract.ExitCode == 0, extract.StdErr);
            var rebuilt = Path.Combine(dir, "rebuilt.ctl");
            var create = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-c", "-m", xml, "-i", rebuilt], 120, default);
            Assert.True(create.ExitCode == 0, create.StdErr);

            var original = await VctpAsync(bundle, Fixture, Path.Combine(dir, "d0"));
            var again = await VctpAsync(bundle, rebuilt, Path.Combine(dir, "d1"));
            Assert.Equal(original.Length, again.Length);
            Assert.True(original.AsSpan().SequenceEqual(again), "the rebuilt VCTP differs from LabVIEW's");

            // and the reader sees every descriptor again (it answered "data size 0" for each one
            // after the oversized one)
            Directory.CreateDirectory(Path.Combine(dir, "y"));
            var reread = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
                ["-x", "-i", rebuilt, "-m", Path.Combine(dir, "y", "LargeEnum.xml")], 120, default);
            Assert.DoesNotContain("too small to be valid", reread.StdErr + reread.StdOut);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }
}
