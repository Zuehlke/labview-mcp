using System.Reflection;
using System.Text.Json.Nodes;
using LabVIEWMcp.Tools;
using ModelContextProtocol.Server;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The test generators keep a test .vi they replace, and are therefore not marked destructive: a
/// client's permission check refused lvai_generate_method_test for creating a NEW file (2026-12-15).
/// </summary>
public sealed class PreviousTestViTests
{
    [Fact]
    public async Task A_test_already_there_is_copied_and_named()
    {
        var vi = Path.Combine(Path.GetTempPath(), $"lvmcp {Guid.NewGuid():N}.vi");
        File.WriteAllText(vi, "old");
        try
        {
            var answer = await TestTools.KeepingPreviousTestAsync(async () =>
            {
                await Task.Yield();
                Assert.Null(TestTools.KeepPreviousTest(vi));
                File.WriteAllText(vi, "new");
                return "{\"ok\":true}";
            });
            var copy = (string?)JsonNode.Parse(answer)!["previousTestVi"];
            Assert.NotNull(copy);
            Assert.Equal("old", File.ReadAllText(copy!));
            Directory.Delete(Path.GetDirectoryName(copy!)!, recursive: true);
        }
        finally { File.Delete(vi); }
    }

    [Fact]
    public async Task A_new_test_leaves_the_answer_as_it_was()
    {
        const string plain = "{\"ok\":true}";
        var missing = Path.Combine(Path.GetTempPath(), $"lvmcp {Guid.NewGuid():N}.vi");
        Assert.Equal(plain, await TestTools.KeepingPreviousTestAsync(() =>
        {
            Assert.Null(TestTools.KeepPreviousTest(missing));
            return Task.FromResult(plain);
        }));
    }

    /// <summary>No copy, no write: without this the tools may not call themselves non-destructive.</summary>
    [Fact]
    public void A_test_that_cannot_be_copied_is_not_replaced()
    {
        var vi = Path.Combine(Path.GetTempPath(), $"lvmcp {Guid.NewGuid():N}.vi");
        File.WriteAllText(vi, "old");
        try
        {
            using var held = new FileStream(vi, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Contains("previousTestNotKept", TestTools.KeepPreviousTest(vi));
        }
        finally { File.Delete(vi); }
    }

    [Fact]
    public void The_three_generators_are_not_marked_destructive()
    {
        var tools = new[] { typeof(TestTools), typeof(MethodTestTools) }
            .SelectMany(t => t.GetMethods()).Select(m => m.GetCustomAttribute<McpServerToolAttribute>())
            .Where(a => a?.Name is "lvai_generate_test" or "lvai_generate_class_test" or "lvai_generate_method_test").ToList();
        Assert.Equal(3, tools.Count);
        Assert.All(tools, a => Assert.False(a!.Destructive));
    }
}
