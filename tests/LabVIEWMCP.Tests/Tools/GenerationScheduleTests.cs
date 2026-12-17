using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>Which lvai_generate_vis entries run at once (2026-12-17), and that the waiting holds.</summary>
public sealed class GenerationScheduleTests
{
    private static (string, string) Entry(string name, string body = "", string? viName = null) =>
        ($@"C:\t\{name}.vi", $"<VI _name=\"{viName ?? name + ".vi"}\" description=\"\">{body}</VI>");

    [Fact]
    public void Independent_entries_wait_for_nothing() =>
        Assert.All(GenerationSchedule.Of([Entry("A"), Entry("B"), Entry("C")]), Assert.Empty);

    [Theory]
    [InlineData("<Call target=\"Read &amp; Scale, Fast.vi\"/>")]
    [InlineData("<Call target=\"My.lvlib\\3ARead &amp; Scale\\2C Fast.vi\"/>")]
    public void A_caller_waits_for_its_callee_however_the_name_is_spelled(string call)
    {
        var waits = GenerationSchedule.Of([(@"C:\t\Read & Scale, Fast.vi", "<VI/>"), Entry("B"), Entry("Caller", call)]);
        Assert.Empty(waits[1]);
        Assert.Equal([0], waits[2]);
    }

    [Fact]
    public void A_callee_given_after_its_caller_waits_so_the_order_given_stands() =>
        Assert.Equal([0], GenerationSchedule.Of([Entry("Caller", "<Call target=\"B.vi\"/>"), Entry("B")])[1]);

    [Fact]
    public void A_class_member_runs_alone()
    {
        var waits = GenerationSchedule.Of([Entry("A"), Entry("M", viName: "X.lvclass\\3AM.vi"), Entry("B"), Entry("C")]);
        Assert.Equal([0], waits[1]);
        Assert.Equal([1], waits[2]);
        Assert.Equal([1], waits[3]);
    }

    [Fact]
    public async Task Entries_overlap_where_they_may_and_a_failure_does_not_stop_the_rest()
    {
        var both = new Barrier(2);
        var ended = new List<int>();
        var overlapped = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => GenerationSchedule.RunAsync([[], [], [0, 1]], i =>
        {
            if (i < 2 && both.SignalAndWait(TimeSpan.FromSeconds(20))) overlapped = true;
            lock (ended) ended.Add(i);
            return i == 0 ? throw new InvalidOperationException("entry 0") : Task.CompletedTask;
        }, default));
        Assert.True(overlapped);
        Assert.Equal(2, ended[^1]);
        Assert.Equal(3, ended.Count);
    }

    /// <summary>Only toolkit files are held: no own code, no plain vi.lib VI, nothing that is not there.</summary>
    [Fact]
    public void Only_existing_toolkit_files_are_held()
    {
        var root = Directory.CreateTempSubdirectory("hold-").FullName;
        try
        {
            string Make(params string[] parts)
            {
                var path = Path.Combine([root, .. parts]);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "");
                return path;
            }
            var assert = Make("vi.lib", "addons", "Kit", "Assert.vi");
            var user = Make("user.lib", "U.vi");
            Make("vi.lib", "Utility", "Plain.vi");
            ViLinks.PathRef Ref(int type, params string[] parts) => new(type, parts);
            Assert.Equal([assert, user], ToolkitHold.ToolkitFiles(
            [
                Ref(0, "<vilib>", "addons", "Kit", "Assert.vi"), Ref(0, "<vilib>", "addons", "Kit", "Assert.vi"),
                Ref(0, "<vilib>", "addons", "Kit", "Gone.vi"), Ref(0, "<vilib>", "Utility", "Plain.vi"),
                Ref(1, "", "Own.vi"), Ref(0, "<userlib>", "U.vi"),
            ], root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
