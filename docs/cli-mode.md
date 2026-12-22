# Command-line mode: the tools with no MCP server

`LabVIEWMCP.exe --call <tool>` runs one tool once and prints its answer (issue #246). It is for a
station where an agent may run shell commands but no MCP server is configured. Every served tool is
reachable, with the same arguments and the same answer. How to set it up and use it is in
[guide/cli.md](guide/cli.md); this page is what is different inside, and what was measured.

**It can do everything the server can.** Where MCP servers are not allowed, ask whoever made that
rule whether this is: it is another way to the same tools, not a smaller one.

## Use

```powershell
LabVIEWMCP.exe --tools "class field"                      # find a tool (no query: all of them)
LabVIEWMCP.exe --describe-tool lvai_add_class_field       # its description and arguments, as JSON
LabVIEWMCP.exe --call lvai_exec_state --args args.json    # run it
LabVIEWMCP.exe --brief                                    # the orchestrator brief
```

`--args` takes a file holding one JSON object, `-` for stdin, or inline JSON. **Use a file**, written
with an editor or a file tool: Windows PowerShell 5.1 strips the quotes of inline JSON, and a shell
heredoc eats the backslashes of a Windows path. A BOM is accepted.

`--brief` prints `docs/orchestrator-brief.md`. A server hands that text to its client at the start
(`docs/server-instructions.md`); here nothing does, so an agent has to ask for it.

| Exit code | Meaning |
|---|---|
| 0 | the tool answered. The answer says whether the work succeeded: read `ok` |
| 1 | the tool threw |
| 2 | the call was not made: `unknownTool`, `badArguments`, `projectChangeWhileParallel` |

The answer goes to stdout; everything else (waiting, still running) to stderr.

## The same wrapper, not a copy

`Cli/CallTool.cs` registers the tools as `Program.cs` does and invokes `DiagnosingTool` directly. No
transport is started. So argument folding, the backend choice, the project guard,
`saveVersionCheck` and `audit` are the server's own, and a later addition to the wrapper reaches the
command line by itself.

## What one process per call changes

**A call is waited for to its end.** No client gives up at 60 s, so nothing answers `stillRunning`
and `lvai_job_status` has nothing to collect. The limit is the shell's instead: an agent's shell tool
often stops a command after 2 minutes by default. Give a long call a long timeout - ending the
process ends the work in the middle.

**LabVIEW operations take turns across processes** (`Infra/AcrossProcesses.cs`). On the server,
parallel agents meet in one process, whose gate lets one ActiveX operation at a time reach LabVIEW;
that gate does not reach another process. A shared lock does. It covers one operation, not the
whole call, so agents work in parallel and only their LabVIEW steps queue, as on the server.

**A project open, a project close and a graft run alone**, as on the server: they wait up to 45 s for the
calls running, and calls that arrive meanwhile wait for them (`state\project-change.turn`).
Each running call is a file in `state\calls` that Windows removes with its process,
so a call that was killed blocks nobody.

**What a later call needs is on disk** (`Infra/SharedState.cs`, `state\` beside the caches):

| Fact | Lost without it |
|---|---|
| the states of a VI LabVIEW has loaded (`StaleLoads`) | a same-size rewrite within about 15 s runs the OLD code, silently |
| VIs whose source-only strip waits for the project close | they keep their compiled code |
| project folders our library tools emptied | they stay behind, empty |
| which LabVIEW we started | `startedByThisServer` is always false |

The first was measured on 2026-12-16: from one start file, two `lvai_set_constant` calls in one
process moved the file's time on by 21 s; the same two in two processes left it alone, one second
after the version before. The server writes the first three as well, so a restarted server has them
too; the last stays in memory there, on purpose (`LabViewOwnership`).

**Not covered:** a server and `--call` working on one LabVIEW at the same time. The server does not
take the shared lock - two servers were never guarded against each other either.

## What it costs

Measured 2026-12-16, LabVIEW 2026 32-bit, a small VI (`find-by-key.xml`):

| | `--call` | server |
|---|---|---|
| a reference or palette lookup | 0.4-0.6 s | under 0.1 s |
| the example index | about 5 s | 0.6 s once loaded |
| `lvai_generate_vi`, one after another | 3.0 s each | - |
| four `lvai_generate_vi` at once | 5.2 s | 2.9 s |

Every call starts .NET and, where it composes, Python with the composer; the server keeps both warm.
So batch: the tools that take several VIs or lookups in one call are the ones to use. With turns for
whole calls instead of single operations the four at once took 10.2 s. A whole build by several
agents has not been measured.

Also run against LabVIEW that day: a constant changed and the VI run, four times over in eight
processes - every run returned the new value; a VI started, read, pressed and stopped in five
processes; one call of 66 s, answered once, with its result.

## Tests

`CallToolTests` runs the built program in the suite, on GitHub too. The pre-push hook then calls the
exe itself from PowerShell, five times (`.githooks/smoke-cli.ps1`); GitHub does not.

## Permissions

On the server a client can allow tools one by one. Here every tool is the same command, so a rule
that allows `LabVIEWMCP.exe --call` allows ALL of them, those that overwrite files and run VIs
included. Leave the shell's prompt on. `--tools` marks the tools that only read.

The `labview-*` agent definitions name MCP tools and do not work over this route yet.
