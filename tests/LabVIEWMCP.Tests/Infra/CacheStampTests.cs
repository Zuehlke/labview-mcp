using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// What makes the reader's caches and the composed helpers go stale (2026-10-16). Each case pairs
/// the change that must invalidate with the one that must not, so a rule that invalidates
/// everything cannot pass either.
/// </summary>
public sealed class CacheStampTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "LabVIEWMCP-tests", "stamps-" + Guid.NewGuid().ToString("N")[..8]);

    public CacheStampTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private (string Composer, string Bundle) Reader()
    {
        var composer = Directory.CreateDirectory(Path.Combine(_dir, "composer")).FullName;
        foreach (var f in new[] { "vi2aixml.py", "aixml2vi.py", "lvheap.py", "resolve.py" })
            File.WriteAllText(Path.Combine(composer, f), "# " + f);
        var bundle = Directory.CreateDirectory(Path.Combine(_dir, "bundle")).FullName;
        var package = Directory.CreateDirectory(Path.Combine(bundle, "app", "pylabview")).FullName;
        File.WriteAllText(Path.Combine(package, "LVheap.py"), "# heap");
        File.WriteAllText(Path.Combine(package, "LVblock.py"), "# block");
        return (composer, bundle);
    }

    /// <summary>The stamp covered our four scripts only: a pylabview update - a new commit, or a
    /// patch applied to its modules - kept every cached export and panel list valid.</summary>
    [Fact]
    public void The_reader_stamp_follows_the_bundled_pylabview()
    {
        var (composer, bundle) = Reader();
        string Stamp(string commit) => AixmlExportStore.StampOf(AixmlExportStore.ReaderFiles(composer, bundle), commit);

        var before = Stamp("abc");
        Assert.Equal(before, Stamp("abc"));
        Assert.NotEqual(before, Stamp("def"));

        File.WriteAllText(Path.Combine(bundle, "app", "pylabview", "LVheap.py"), "# heap, patched");
        Assert.NotEqual(before, Stamp("abc"));
    }

    /// <summary>The stamp covered no name table: issue #192 corrected six UDP terminal names in
    /// terminal-names-learned.tsv, and a cached export of NI's UDP examples kept the wrong ones.
    /// A table the reader does not read changes nothing.</summary>
    [Fact]
    public void The_reader_stamp_follows_the_name_tables()
    {
        var (composer, bundle) = Reader();
        string Stamp() => AixmlExportStore.StampOf(AixmlExportStore.ReaderFiles(composer, bundle), "abc");
        File.WriteAllText(Path.Combine(composer, "terminal-names-learned.tsv"), "1723\tUDP Open\t2\tconnection ID\n");
        File.WriteAllText(Path.Combine(bundle, "app", "terminal-names.tsv"), "1050\tAdd\t1\tx\n");

        var before = Stamp();
        File.WriteAllText(Path.Combine(composer, "unrelated.tsv"), "nothing the reader reads");
        Assert.Equal(before, Stamp());

        File.WriteAllText(Path.Combine(composer, "terminal-names-learned.tsv"), "1723\tUDP Open\t2\tport\n");
        var learned = Stamp();
        Assert.NotEqual(before, learned);

        File.WriteAllText(Path.Combine(bundle, "app", "terminal-names.tsv"), "1050\tAdd\t1\ty\n");
        Assert.NotEqual(learned, Stamp());
    }

    [Fact]
    public void The_reader_files_name_every_pylabview_module()
    {
        var (composer, bundle) = Reader();
        var files = AixmlExportStore.ReaderFiles(composer, bundle).Select(Path.GetFileName).ToList();
        Assert.Contains("vi2aixml.py", files);
        Assert.Contains("LVheap.py", files);
        Assert.Contains("LVblock.py", files);
    }

    /// <summary>A helper was rebuilt when its AIXML was NEWER: an older AIXML restored with its own
    /// older timestamp left the helper composed from the newer one in place.</summary>
    [Fact]
    public void A_composed_helper_follows_its_aixml_content_whatever_the_timestamp()
    {
        var aixml = Path.Combine(_dir, "helper.xml");
        var vi = Path.Combine(_dir, "helper.vi");
        var stamp = vi + ".parts";
        File.WriteAllText(aixml, "<VI description=\"one\"/>");
        File.WriteAllBytes(vi, new byte[4096]);
        File.SetLastWriteTimeUtc(aixml, DateTime.UtcNow.AddMinutes(-10));
        File.WriteAllText(stamp, ComposedHelpers.ExpectedStamp("parts|26", aixml));

        // nothing changed: current
        Assert.False(ComposedHelpers.IsStale(aixml, vi, stamp, ComposedHelpers.ExpectedStamp("parts|26", aixml)));

        // older timestamp, other content: stale
        File.WriteAllText(aixml, "<VI description=\"two\"/>");
        File.SetLastWriteTimeUtc(aixml, DateTime.UtcNow.AddMinutes(-20));
        Assert.True(ComposedHelpers.IsStale(aixml, vi, stamp, ComposedHelpers.ExpectedStamp("parts|26", aixml)));

        // other parts or release, same content: stale as before
        File.WriteAllText(aixml, "<VI description=\"one\"/>");
        File.SetLastWriteTimeUtc(aixml, DateTime.UtcNow.AddMinutes(-20));
        Assert.True(ComposedHelpers.IsStale(aixml, vi, stamp, ComposedHelpers.ExpectedStamp("parts|25", aixml)));
    }

    /// <summary>Another version of a helper goes into another folder: LabVIEW may have the old one loaded.</summary>
    [Fact]
    public void A_changed_helper_is_composed_beside_the_old_one_and_a_copy_shares_its_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "lvmcp-scripts-" + Guid.NewGuid().ToString("N"));
        try
        {
            string Scripts(string name, string aixml)
            {
                var dir = Path.Combine(root, name);
                Directory.CreateDirectory(Path.Combine(dir, "aixml-pylabview", "parts"));
                File.WriteAllText(Path.Combine(dir, "helper.xml"), aixml);
                return ComposedHelpers.VersionOf(dir);
            }
            var one = Scripts("one", "<VI>\n</VI>");
            Assert.Equal(one, Scripts("copy", "<VI>\r\n</VI>"));
            Assert.NotEqual(one, Scripts("changed", "<VI a=\"1\">\n</VI>"));

            // and a copy's newer AIXML with the same content rebuilds nothing
            var (aixml, vi) = (Path.Combine(root, "one", "helper.xml"), Path.Combine(root, "helper.vi"));
            File.WriteAllBytes(vi, new byte[4000]);
            var stamp = vi + ".parts";
            File.WriteAllText(stamp, ComposedHelpers.ExpectedStamp("p", aixml));
            File.SetLastWriteTimeUtc(aixml, DateTime.UtcNow.AddHours(1));
            Assert.False(ComposedHelpers.IsStale(aixml, vi, stamp, ComposedHelpers.ExpectedStamp("p", aixml)));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    /// <summary>Two copies of the server on one station compose the same helpers: neither may hold the other's
    /// for stale (a modal "has changed on disk" in LabVIEW, 2026-12-22).</summary>
    [Fact]
    public void Two_copies_of_the_same_parts_have_one_stamp()
    {
        var root = Path.Combine(Path.GetTempPath(), "lvmcp-parts-" + Guid.NewGuid().ToString("N"));
        try
        {
            string Copy(string name, string table, params string[] parts)
            {
                var dir = Path.Combine(root, name);
                Directory.CreateDirectory(dir);
                foreach (var part in parts) File.WriteAllText(Path.Combine(dir, part), "x");
                var file = Path.Combine(dir, "vi-server-props.json");
                File.WriteAllText(file, table);
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-name.Length));
                return ComposedHelpers.PartsStamp(dir);
            }
            var one = Copy("plugin", "{\n}\n", "a.xml", "b.xml");
            Assert.Equal(one, Copy("development", "{\r\n}\r\n", "b.xml", "a.xml"));
            Assert.NotEqual(one, Copy("othertable", "{ }\n", "a.xml", "b.xml"));
            Assert.NotEqual(one, Copy("onemore", "{\n}\n", "a.xml", "b.xml", "c.xml"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
