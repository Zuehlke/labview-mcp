<#
.SYNOPSIS
    PreToolUse hook: auto-allow the 12 read-only LabVIEW MCP tools, prompt for the rest.

.DESCRIPTION
    A plugin cannot ship a permissions allow-list: a plugin's settings.json honours only
    the `agent` and `subagentStatusLine` keys (Claude Code plugins reference, "Settings"),
    and `permissions` is not among them. So the allow-list that lived in
    .claude/settings.json is reimplemented here as a decision hook.

    Claude Code pipes the PreToolUse event as JSON on stdin. We read `tool_name`, and if it
    is one of the 12 passive tools we return an `allow` decision so the read runs without a
    prompt. For anything else
    we print nothing and exit 0, which means "no decision; normal permission flow applies",
    so those still prompt.

    Tool names are the PLUGIN-SCOPED names. A tool from a plugin's bundled MCP server is
    named  mcp__plugin_<plugin-name>_<server-name>__<tool>  (Claude Code plugins reference,
    "Plugin-provided MCP servers" / hooks "Match MCP tools"). Here the plugin is
    `labview-mcp` and the server key in .mcp.json is `labview`, so the prefix is
    mcp__plugin_labview-mcp_labview__ .

    Why exactly these 12: they read and change nothing - status, descriptions, references,
    indexes and an export (2026-12-21: NI's gRPC-only tools and the six `lvai_monitor_*` tools
    were removed from the server, docs/grpc-removal-plan.md). The server is deliberately NOT
    allow-listed wholesale: that would wave through `lvai_run_vi_as_top_level`.

    An argument naming ANOTHER MACHINE gets no decision either (2026-12-16): `\\server\share`,
    `//server/share` or a URL. Opening such a path sends the user's Windows credentials to that
    host, and text inside a VI the model has just read can be what put it there. The one tool of
    the list that takes an OUTPUT path (`lvai_convert_vi_to_aixml`) refuses in the server to
    replace a file that is no earlier export, so it can stay on it.
#>
$ErrorActionPreference = 'Stop'

$prefix = 'mcp__plugin_labview-mcp_labview__'
$allow = @(
    'pylv_status',
    'lvai_describe_vi',
    'lvai_describe_project',
    'lvai_convert_vi_to_aixml',
    'lvai_validate_aixml',
    'lvai_aixml_reference',
    'lvai_dqmh_reference',
    'lvai_lvproj_reference',
    'lvai_list_labview_installations',
    'lvai_lvlib_reference',
    'lvai_vi_server_reference',
    'lvai_palette_index'
) | ForEach-Object { $prefix + $_ }

# Read the whole event off stdin. If there is nothing, or it does not parse, stay silent
# (exit 0, no output) so the normal permission flow decides — never fail a tool call.
$raw = [Console]::In.ReadToEnd()
if ([string]::IsNullOrWhiteSpace($raw)) { exit 0 }

try {
    $event = $raw | ConvertFrom-Json
} catch {
    exit 0
}

$tool = $event.tool_name

# A drive letter is one character, so `C:\` is no scheme; `file:/` and `http://` are.
$remote = '(?im)(^|[,;])\s*"?([\\/]{2}|[a-z][a-z0-9+.-]+:[\\/])'
if ($null -ne $event.tool_input) {
    foreach ($argument in $event.tool_input.PSObject.Properties) {
        if (@($argument.Value) -match $remote) { exit 0 }
    }
}

if ($allow -contains $tool) {
    $decision = @{
        hookSpecificOutput = @{
            hookEventName      = 'PreToolUse'
            permissionDecision = 'allow'
        }
    }
    # -Compress keeps it to one line; -Depth covers the nested object.
    [Console]::Out.Write(($decision | ConvertTo-Json -Compress -Depth 5))
}

exit 0
