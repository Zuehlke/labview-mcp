using LabVIEWMcp.Tools;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Infra;

/// <summary>
/// The MCP <c>instructions</c> the server answers in <c>initialize</c>: the orchestrator brief,
/// <c>docs/orchestrator-brief.md</c>, embedded verbatim. It is the one channel that reaches a
/// plugin user's MAIN session - the plugin ships agents, hooks and <c>.mcp.json</c> but no
/// CLAUDE.md, so "delegate to the agents, write a build contract, Caraya by default" was invisible
/// there (docs/server-instructions.md). Kept in step with CLAUDE.md "Agents first".
/// </summary>
internal static class ServerInstructions
{
    internal const string ResourceName = "orchestrator-brief.md";

    /// <summary>
    /// The brief as served, with LF line endings whatever the checkout: Claude Code keeps the first
    /// <see cref="ClientCut"/> characters of a server's instructions, so a CRLF build would lose a
    /// character per line at the end.
    /// </summary>
    internal static string Text => KnowledgeTools.Load(ResourceName).Replace("\r\n", "\n");

    /// <summary>
    /// Where Claude Code cuts a server's instructions: measured 2026-12-08 from a session's own
    /// system prompt, which held the brief of e90cc841 up to character 4096 and then "[truncated]".
    /// Everything past it never reached the orchestrator. (docs/server-instructions.md)
    /// </summary>
    internal const int ClientCut = 4096;

    /// <summary>
    /// Everything the server announces about itself in <c>initialize</c>. Program.cs and the test
    /// that pins the initialize answer both go through here, so they cannot configure it apart.
    /// </summary>
    internal static void Configure(McpServerOptions options)
    {
        options.ServerInfo = new() { Name = "labview-mcp", Version = "0.1.0" };
        options.ServerInstructions = Text;
    }
}
