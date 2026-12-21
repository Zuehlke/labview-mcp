using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Issue #273: the composer's resident worker caches what it read of a callee, a typedef `.ctl` and
/// a class across composes. The key was path, size and write time, so a file replaced IN PLACE with
/// other bytes of the same size and the same nanosecond time kept its OLD connector pane - the
/// warm worker accepted a renamed output's old label. The key is now the file's content. The probe
/// replaces lvheap.extract with a counter, so it needs no VI and no LabVIEW, only the bundled
/// interpreter; it SKIPS without it, as the other composer tests do.
/// </summary>
public sealed class PylabviewResidentCacheTests
{
    [Fact]
    public async Task A_callee_replaced_with_the_same_size_and_time_is_read_again()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("pylv-callee-cache");
        var probe = tree.PathOf("probe.py");
        var callee = tree.PathOf("Leaf.vi");
        await File.WriteAllTextAsync(probe, $$"""
            import os, sys
            sys.path.insert(0, r"{{setup.ComposerDirectory}}")
            import aixml2vi

            reads = []
            def fake_extract(path, out_dir, timeout=None):
                with open(path, "rb") as f:
                    data = f.read()
                reads.append(data)
                return data
            aixml2vi.lvheap.extract = fake_extract

            path = r"{{callee}}"
            with open(path, "wb") as f:
                f.write(b"OLD-PANE")
            st = os.stat(path)
            first = aixml2vi._extract_callee(path)
            again = aixml2vi._extract_callee(path)
            with open(path, "wb") as f:
                f.write(b"NEW-PANE")            # same size
            os.utime(path, ns=(st.st_atime_ns, st.st_mtime_ns))
            same = os.stat(path)
            assert (same.st_size, same.st_mtime_ns) == (st.st_size, st.st_mtime_ns)
            replaced = aixml2vi._extract_callee(path)
            print(first.decode(), again.decode(), replaced.decode(), len(reads))
            """);
        var run = await PyLabview.RunProcessAsync(setup.Bundle, probe, [], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        // the unchanged file is a cache hit (one read), the replaced one is read again
        Assert.Equal("OLD-PANE OLD-PANE NEW-PANE 2", run.StdOut.Trim());
    }
}
