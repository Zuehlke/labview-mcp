using System.Diagnostics;
using System.Text.Json;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// plugin\hooks\allow-readonly.ps1 as Claude Code runs it: the event on stdin, a decision on stdout
/// or nothing. Nothing means the user is asked.
/// </summary>
public sealed class AllowReadonlyHookTests
{
    private const string Prefix = "mcp__plugin_labview-mcp_labview__";

    private static async Task<string> RunAsync(string tool, object input)
    {
        var start = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                                  RepoTree.Path("plugin", "hooks", "allow-readonly.ps1") }) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { tool_name = Prefix + tool, tool_input = input }));
        process.StandardInput.Close();
        var answer = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        return answer;
    }

    [Fact]
    public async Task A_read_of_a_local_file_runs_without_a_prompt()
    {
        Assert.Contains("allow", await RunAsync("lvai_describe_vi", new { viPath = @"C:\p\My.vi" }));
        Assert.Contains("allow", await RunAsync("pylv_status", new { }));
        Assert.Contains("allow", await RunAsync("lvai_convert_vi_to_aixml",
            new { viPath = @"C:\p\My.vi", aiXmlFilePath = "C:/p/My.xml", returnContent = true, timeoutSeconds = 60 }));
    }

    [Theory]
    [InlineData(@"\\attacker.example\share\a.vi")]
    [InlineData("//attacker.example/share/a.vi")]
    [InlineData(@"C:\p\a.vi,\\attacker.example\share\b.vi")]
    [InlineData("http://attacker.example/a.xml")]
    [InlineData("file://attacker.example/a.xml")]
    public async Task An_argument_on_another_machine_is_left_to_the_user(string path) =>
        Assert.Equal("", await RunAsync("lvai_describe_vi", new { viPath = path }));

    [Fact]
    public async Task A_tool_that_is_not_on_the_list_is_left_to_the_user() =>
        Assert.Equal("", await RunAsync("lvai_run_vi_as_top_level", new { viPath = @"C:\p\My.vi" }));
}
