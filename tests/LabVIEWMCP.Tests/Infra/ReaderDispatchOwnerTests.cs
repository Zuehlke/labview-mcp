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

    /// <summary>
    /// Issue #177: a class file older than the plain-text Parent item (LabVIEW 2019 and older)
    /// names its parent only in the encoded NI.LVClass.ParentClassLinkInfo, and the walk stopped
    /// there - None for every method an ancestor owns. The record carries a PTH0 path to the
    /// parent: `&lt;vilib&gt;`-anchored in Pane Relief Main UI.lvclass (LVVersion 15008000, parent
    /// Panel Actor), relative to the class file in MGI's Special Monitor.lvclass (LVVersion
    /// 13008000, parent Actor Monitor, itself old, then AF's Actor). Both ship with LabVIEW 2026.
    /// </summary>
    [Fact]
    public async Task The_walk_follows_a_parent_named_only_in_ParentClassLinkInfo()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        const string lv = @"C:\Program Files (x86)\National Instruments\LabVIEW 2026";
        var pane = Path.Combine(lv, @"resource\dialog\QuickDrop\plugins\_PaneReliefSupport\Classes\Pane Relief Main UI\Pane Relief Main UI\Pane Relief Main UI.lvclass");
        var monitor = Path.Combine(lv, @"examples\MGI\MGI Monitored Actor\Example\Special Monitor\Special Monitor.lvclass");
        if (!File.Exists(pane) || !File.Exists(monitor)) return;
        Assert.DoesNotContain("Type=\"Parent\"", await File.ReadAllTextAsync(pane));
        Assert.DoesNotContain("Type=\"Parent\"", await File.ReadAllTextAsync(monitor));

        var folder = Path.Combine(Path.GetTempPath(), "dispatch-old-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(folder);
        try
        {
            var probe = Path.Combine(folder, "probe.py");
            await File.WriteAllTextAsync(probe, $$"""
                import sys
                sys.path.insert(0, r"{{setup.ComposerDirectory}}")
                import vi2aixml
                for cls, vi in ((r"{{pane}}", "Pre Launch Init.vi"), (r"{{pane}}", "Stop Core.vi"),
                                (r"{{monitor}}", "Launch Nested Actor.vi"), (r"{{pane}}", "No Such Method.vi")):
                    print("%s|%s" % (vi, vi2aixml.dispatch_owner(cls, vi)))
                """);
            var run = await PyLabview.RunProcessAsync(setup.Bundle, probe, [], 120, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            var got = run.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(
            [
                "Pre Launch Init.vi|Panel Actor.lvlib:Panel Actor.lvclass",                 // <vilib> path
                "Stop Core.vi|Pane Relief Main UI.lvlib:Pane Relief Main UI.lvclass",      // its own member
                "Launch Nested Actor.vi|Actor Framework.lvlib:Actor.lvclass",               // relative, two old levels
                "No Such Method.vi|None",
            ], got);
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
