using System.ComponentModel;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

[McpServerToolType]
internal sealed class JobTools
{
    [McpServerTool(Name = "lvai_job_status", ReadOnly = true,
                   Title = "Progress or answer of a call that answered stillRunning")]
    [Description("""
        Status: the job a `stillRunning` answer named by `jobId` - its ANSWER once it has one
        (waited for up to about 45 s), else `stillRunning` again with `progress` (step, done of
        total, the item in work, stage, updatedSecondsAgo). Takes only the id, so a call with a
        large argument (an itemsJson of 6 KB) is not sent again; calling the original tool with the
        same arguments still works. A `done` that stops moving while updatedSecondsAgo grows is the
        sign of a stuck call. A job is collected once: afterwards its id is unknownJob. Works across
        a server restart (the jobs folder). docs/dqmh-scripting.md §9g.
        """)]
    public static async Task<CallToolResult> JobStatusAsync(
        [Description("The `jobId` a stillRunning answer gave")] string jobId,
        CancellationToken ct = default)
    {
        // a little under LateCalls' own limit: this call is itself wrapped by it, and must answer
        // before the wrapper would answer stillRunning for the status call
        var budget = LateCalls.AnswerWithin - TimeSpan.FromSeconds(5);
        if (budget < TimeSpan.FromSeconds(1)) budget = TimeSpan.FromSeconds(1);
        if (await LateCalls.CollectAsync(jobId, budget, ct) is { } result) return result;
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = Json.Error("unknownJob",
                $"No job '{jobId}' is known, in this server process or in {JobStore.Folder}. Its answer was " +
                "collected already (by this tool or by the same call again), or the call never went past " +
                "50 s and answered directly, or the server process that ran it died without an answer.",
                new { jobId }) }],
        };
    }
}
