using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A dynamic dispatch call fed a CHILD object (integration test of 2026-11-30): LabVIEW's link
/// record names the wired object's class and the method by name - `Fast Worker.lvclass` +
/// `Run Job.vi` - although Run Job.vi is a member of the parent Worker.lvclass only. The reader
/// wrote `Fast Worker.lvclass:Run Job.vi`, a method that does not exist; regenerating that export
/// CRASHED LabVIEW on load. Now it walks the class files' parent items to the owner, and the
/// composer keeps the trailer's class for the constant (it became a Worker: Done 3 instead of 6).
/// The fixture is the test's own files: Check Dispatch.vi, Worker, Fast Worker, Job.ctl.
/// </summary>
public sealed class ReaderDispatchOwnerTests
{
    [Fact]
    public async Task A_call_on_a_child_object_names_the_class_that_owns_the_method()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var source = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "dispatch-child");
        var folder = Path.Combine(Path.GetTempPath(), "dispatch-child-" + Guid.NewGuid().ToString("n")[..8]);
        try
        {
            foreach (var f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(folder, Path.GetRelativePath(source, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
            var output = Path.Combine(folder, "export.xml");
            var result = await AixmlComposer.ReadAsync(setup, Path.Combine(folder, "Checks", "Check Dispatch.vi"), output, 300, default);
            Assert.True(result.Written, result.Message);

            var text = File.ReadAllText(output);
            Assert.DoesNotContain("Fast Worker.lvclass:Run Job.vi\"", text);
            Assert.Equal(2, CountOf(text, "target=\"Worker.lvclass:Run Job.vi\""));
            // the object stays a Fast Worker for the composer
            Assert.Contains("names=\"Fast Worker.lvclass\"", text);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static int CountOf(string text, string what)
    {
        var n = 0;
        for (var i = text.IndexOf(what, StringComparison.Ordinal); i >= 0; i = text.IndexOf(what, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }
}
