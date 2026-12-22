using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using LabVIEWMcp.Cli;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Protocol;
using Xunit;

namespace LabVIEWMcp.Tests.Cli;

/// <summary>
/// <c>--call</c> and its neighbours, through the BUILT exe: the mode sets process-wide switches, and
/// what it promises is about processes. LabVIEW is hidden, so nothing here reaches one.
/// </summary>
public sealed class CallToolTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("lvcall_").FullName;

    public void Dispose()
    {
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
    }

    private sealed record Ran(int Code, string Out, string Err)
    {
        public JsonNode Json => JsonNode.Parse(Out)!;
    }

    private Process Start(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, UseShellExecute = false,
        };
        start.ArgumentList.Add(typeof(CallTool).Assembly.Location);
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment[CacheDirectory.OverrideVariable] = folder;
        start.Environment[LabViewPresence.HideVariable] = "1";
        return Process.Start(start)!;
    }

    private static async Task<Ran> EndAsync(Process p, string? stdin = null)
    {
        using (p)
        {
            if (stdin is not null) await p.StandardInput.WriteAsync(stdin);
            p.StandardInput.Close();
            var err = p.StandardError.ReadToEndAsync();
            var text = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return new Ran(p.ExitCode, text, await err);
        }
    }

    private Task<Ran> RunAsync(params string[] args) => EndAsync(Start(args));

    private string ArgsFile(string json, bool bom = false)
    {
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json, new UTF8Encoding(bom));
        return path;
    }

    /// <summary>Another process of the command line, running <paramref name="tool"/>: pid 0 is nobody's.</summary>
    private FileStream Running(string tool)
    {
        var calls = Directory.CreateDirectory(Path.Combine(folder, "state", "calls")).FullName;
        return new FileStream(Path.Combine(calls, $"{tool}.0.x"), FileMode.Create, FileAccess.ReadWrite,
                              FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    [Fact]
    public async Task Lists_describes_and_prints_the_brief()
    {
        var all = await RunAsync("--tools");
        Assert.Equal(0, all.Code);
        Assert.Contains("lvai_generate_vi  -", all.Out);
        Assert.Contains("lvai_exec_state", all.Out);

        var one = (await RunAsync("--describe-tool", "lvai_describe_vi")).Json;
        Assert.NotNull(one["arguments"]!["properties"]!["viPath"]);

        Assert.Equal(ServerInstructions.Text.Trim(), (await RunAsync("--brief")).Out.Replace("\r\n", "\n").Trim());
    }

    [Fact]
    public async Task Answers_a_folded_name_a_number_for_a_text_and_a_file_with_a_BOM()
    {
        // section is a string parameter; Section is folded onto it
        var ran = await RunAsync("--call", "lvai_aixml_reference", "--args", ArgsFile("""{"Section": 4}""", bom: true));
        Assert.Equal(0, ran.Code);
        Assert.Contains("Elements", ran.Out);

        Assert.Equal(ran.Out, (await EndAsync(Start("--call", "lvai_aixml_reference", "--args", "-"), """{"section": "4"}""")).Out);
    }

    [Fact]
    public async Task A_call_that_is_not_made_exits_2_and_says_why()
    {
        var unknown = await RunAsync("--call", "lvai_exec_stat");
        Assert.Equal(2, unknown.Code);
        Assert.Equal("unknownTool", (string?)unknown.Json["errorKind"]);
        Assert.Equal("lvai_exec_state", (string?)unknown.Json["detail"]!["similar"]![0]);

        var key = await RunAsync("--call", "lvai_describe_vi", "--args", ArgsFile("""{"file": "a.vi"}"""));
        Assert.Equal(2, key.Code);
        Assert.Equal("file", (string?)key.Json["detail"]!["unrecognised"]![0]);

        foreach (var bad in new[] { ArgsFile("[1]"), ArgsFile("{ no"), Path.Combine(folder, "gone.json") })
            Assert.Equal("badArguments", (string?)(await RunAsync("--call", "lvai_describe_vi", "--args", bad)).Json["errorKind"]);
    }

    /// <summary>An answer that reports a failure is an answer, as on the server.</summary>
    [Fact]
    public async Task A_failure_the_tool_reports_exits_0()
    {
        var ran = await RunAsync("--call", "lvai_exec_state", "--args", ArgsFile("""{"viPath": "C:\\none\\A.vi"}"""));
        Assert.Equal(0, ran.Code);
        Assert.False((bool)ran.Json["ok"]!);
    }

    [Theory]
    [InlineData("ArgumentException", 2)]          // the binder's
    [InlineData("IOException", 1)]
    public void The_exception_tells_a_call_not_made_from_a_tool_that_threw(string exception, int code)
    {
        var text = Json.Error("badArguments", "x", new { exception });
        Assert.Equal(code, CallTool.ExitCode(new CallToolResult { IsError = true }, text));
    }

    [Fact]
    public async Task A_project_change_waits_for_another_process_and_goes_as_soon_as_it_ends()
    {
        string[] close = ["--call", "lvai_close_active_project"];
        var before = ParallelCalls.MaxWait;
        try
        {
            using (Running("lvai_generate_vi"))
            {
                ParallelCalls.MaxWait = TimeSpan.FromMilliseconds(200);
                var now = await RunAsync(close);
                Assert.Equal(2, now.Code);
                Assert.Equal("projectChangeWhileParallel", (string?)now.Json["errorKind"]);
                Assert.Contains("lvai_generate_vi", (string?)now.Json["error"]);
            }
            // the other call has ended: nothing is timed
            var after = await RunAsync(close);
            Assert.NotEqual("projectChangeWhileParallel", (string?)after.Json["errorKind"]);
        }
        finally { ParallelCalls.MaxWait = before; }
    }

    [Fact]
    public async Task A_call_waits_for_the_project_change_of_another_process()
    {
        var before = ParallelCalls.MaxWait;
        Directory.CreateDirectory(Path.Combine(folder, "state"));
        try
        {
            ParallelCalls.MaxWait = TimeSpan.FromMilliseconds(200);
            string[] describe = ["--call", "lvai_describe_vi", "--args", ArgsFile("""{"viPath": "C:\\none\\A.vi"}""")];
            using (new FileStream(Path.Combine(folder, "state", "project-change.turn"), FileMode.OpenOrCreate,
                                  FileAccess.ReadWrite, FileShare.None))
            {
                var now = await RunAsync(describe);
                Assert.Equal("projectChangeWhileParallel", (string?)now.Json["errorKind"]);
                Assert.Contains("another process", (string?)now.Json["error"]);
            }
            Assert.NotEqual("projectChangeWhileParallel", (string?)(await RunAsync(describe)).Json["errorKind"]);
        }
        finally { ParallelCalls.MaxWait = before; }
    }

    [Fact]
    public async Task Reads_beside_each_other_and_a_call_that_died_refuse_no_project_change()
    {
        using (Running("lvai_exec_state"))
            await RunAsync("--call", "lvai_describe_vi", "--args", ArgsFile("""{"viPath": "C:\\none\\A.vi"}"""));
        File.WriteAllText(Path.Combine(folder, "state", "calls", "lvai_generate_vi.0.dead"), "");

        var close = await RunAsync("--call", "lvai_close_active_project");
        Assert.NotEqual("projectChangeWhileParallel", (string?)close.Json["errorKind"]);
        Assert.Empty(Directory.GetFiles(Path.Combine(folder, "state", "calls")));
    }
}
