using System.Reflection;
using System.Text.Json;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using ModelContextProtocol.Server;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// One writer at a time for a project, class or library. Measured 2026-12-24 on the server before it:
/// four lvai_set_class_interfaces at once on one class, all `ok: true`, and one of four listed.
/// </summary>
public sealed class OwnerTurnTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("owner-turn-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Project()
    {
        var path = Path.Combine(_dir, "App.lvproj");
        File.WriteAllText(path, LvClass.Project([], "26008000"));
        return path;
    }

    [Fact]
    public async Task Classes_listed_in_one_project_at_once_are_all_there()
    {
        var project = Project();
        await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(() =>
            LvClass.AddToProject(project, $"K{i}", $"K{i}/K{i}.lvclass"))));
        var text = File.ReadAllText(project);
        for (var i = 0; i < 24; i++) Assert.Contains($"Name=\"K{i}.lvclass\"", text);
    }

    [Fact]
    public async Task A_call_waits_for_the_one_that_has_the_owner()
    {
        var owner = Path.Combine(_dir, "A.lvclass");
        var first = await OwnerTurn.TakeAsync(owner, default);
        var second = OwnerTurn.TakeAsync(owner.ToUpperInvariant(), default);
        await Task.Delay(100);
        Assert.False(second.IsCompleted);
        using (await OwnerTurn.TakeAsync(Path.Combine(_dir, "B.lvclass"), default)) { }     // another file is free
        first!.Dispose();
        using var got = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(got);
    }

    [Fact]
    public async Task A_call_that_has_the_owner_passes_its_own_edits()
    {
        var owner = Path.Combine(_dir, "A.lvclass");
        using var turn = await OwnerTurn.TakeAsync(owner, default);
        OwnerTurn.Adopt(owner);
        using (OwnerTurn.Hold(owner)) { }
        await Task.Run(() => { using var inner = OwnerTurn.Hold(owner); });      // and in what it starts
        using (OwnerTurn.Hold(owner)) { }
    }

    [Fact]
    public void An_edit_inside_an_edit_passes_and_the_file_is_free_after_the_outer_one()
    {
        var file = Path.Combine(_dir, "A.lvproj");
        using (OwnerTurn.Hold(file))
        using (OwnerTurn.Hold(file)) { }
        Assert.True(Task.Run(() => { using var again = OwnerTurn.Hold(file); return true; }).Wait(5000));
    }

    [Theory]
    [InlineData("lvai_create_accessors", "lvclassPath", true)]
    [InlineData("lvai_set_member_scope", "ownerPath", true)]
    [InlineData("lvai_describe_class", "lvclassPath", false)]       // reads
    [InlineData("lvai_generate_class_test", "lvclassPath", false)]  // its subject, unchanged
    [InlineData("lvai_set_vi_icon", "ownerPath", false)]            // the owner's template, read
    public void Only_a_call_that_edits_the_owner_takes_it(string tool, string argument, bool takes)
    {
        var arguments = new Dictionary<string, JsonElement> { [argument] = JsonSerializer.SerializeToElement(Path.Combine(_dir, "A.lvclass")) };
        Assert.Equal(takes, OwnerTurn.OwnerOf(tool, arguments) is not null);
    }

    [Fact]
    public void Every_named_argument_is_one_its_tool_declares()
    {
        var tools = typeof(ClassTools).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            .Select(m => (Method: m, Tool: m.GetCustomAttribute<McpServerToolAttribute>()?.Name))
            .Where(m => m.Tool is not null)
            .ToDictionary(m => m.Tool!, m => m.Method.GetParameters().Select(p => p.Name).ToList());
        Assert.All(OwnerTurn.Editing, e => Assert.Contains(e.Value, tools[e.Key]));
    }

    [Fact]
    public void A_project_being_written_is_read_a_moment_later()
    {
        var project = Project();
        var writer = new FileStream(project, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        // a thread of its own: after an `await` the release waits for a free pool thread, and on a busy
        // GitHub runner that took longer than the reader's 500 ms
        var release = new Thread(() => { Thread.Sleep(80); writer.Dispose(); });
        release.Start();
        try { Assert.Contains("<Project", LvTextFile.ReadText(project)); }
        finally { release.Join(); }
    }
}
