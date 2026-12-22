# Using the tools from the command line

Every LabVIEW tool of this project also runs from a shell, with no MCP server. Use this route when
your client cannot run MCP servers, or when you want to call the tools from a script.

How it works inside, and what was measured, is in [cli-mode.md](../cli-mode.md).

**Contents**

- [Before you start](#before-you-start)
- [1. Set up](#1-set-up)
- [2. Connect your agent](#2-connect-your-agent)
- [3. Run a tool](#3-run-a-tool)
- [Example: generate a VI and run it](#example-generate-a-vi-and-run-it)
- [Use it in a script](#use-it-in-a-script)
- [Troubleshooting](#troubleshooting)
- [Command line or MCP server?](#command-line-or-mcp-server)

---

## Before you start

- **Ask whether it is allowed.** The command line can do everything the server can. If MCP servers
  are blocked by policy, this is not a way around that policy: check with whoever made it.
- **Do not allow-list `--call`.** Every tool is the same command, so allowing it also allows the
  tools that overwrite files and run VIs. Leave the shell prompt of your client on.
- **Work on copies, or commit first.** [safety.md](safety.md) says what the writing tools destroy.

## 1. Set up

1. Download `labview-mcp.zip` from the
   [latest release](https://github.com/Zuehlke/labview-mcp/releases/latest) and unpack it, for
   example to `C:\Tools\labview-mcp`. Keep the folder together: the exe needs the files beside it.
2. Start LabVIEW. Lookups, the AIXML check and the file audit work without it.
3. Check that the tools answer:

```powershell
& "C:\Tools\labview-mcp\bin\LabVIEWMCP.exe" --call pylv_status
```

There is nothing to register and nothing keeps running between two calls. To update, unpack a newer
release into the folder after emptying it; the next call uses it.

## 2. Connect your agent

Add this to the instructions file your agent reads, such as `CLAUDE.md` or `AGENTS.md`, with your
own path:

```markdown
## LabVIEW tools

Run LabVIEW tools from the shell with "C:\Tools\labview-mcp\bin\LabVIEWMCP.exe":

- Before any LabVIEW work, run it with --brief and follow those rules. The labview-* agents
  it names are not available on this route: do that work yourself.
- Find a tool with --tools "<words>". Read its arguments with --describe-tool <tool>;
  never guess them.
- Run it with --call <tool> --args <file.json>. Write the arguments as one JSON object
  with your file tool, not through the shell.
- Exit code 0 means the tool answered: read "ok" in the answer to see if it worked.
  1 means the tool threw, 2 means it was not called.
- Use a shell timeout of 10 minutes. Stopping a call stops its work midway.
- Each call starts a new process, so prefer tools that take several VIs or lookups at once.
```

## 3. Run a tool

**Find it.** Every word has to appear in the tool's name or description. `[read-only]` marks the
tools that change nothing.

```powershell
& "C:\Tools\labview-mcp\bin\LabVIEWMCP.exe" --tools "executable"
```

**Read its arguments:**

```powershell
& "C:\Tools\labview-mcp\bin\LabVIEWMCP.exe" --describe-tool lvai_exec_state
```

**Write them to a file**, here `args.json`. Backslashes are doubled, as always in JSON:

```json
{ "viPath": "C:\\Projects\\Demo\\Main.vi" }
```

**Call it:**

```powershell
& "C:\Tools\labview-mcp\bin\LabVIEWMCP.exe" --call lvai_exec_state --args args.json
```

The answer goes to stdout, progress to stderr. A call waits until its work is done, however long
that takes.

| Exit code | Meaning | What to do |
|---|---|---|
| 0 | The tool answered | Read `ok` in the answer: it says whether the work succeeded |
| 1 | The tool threw | Read `error` in the answer |
| 2 | The tool was not called | Fix the name or arguments, or wait until other calls have finished |

`--args` also takes `-` for stdin, or the JSON itself. Prefer a file: Windows PowerShell 5.1 strips
the quotes of inline JSON.

## Example: generate a VI and run it

The release ships small, complete VIs as AIXML text under `bin\scripts\aixml-skeletons`. This turns
one into a VI. Save as `generate.json`:

```json
{
  "aiXmlFilePath": "C:\\Tools\\labview-mcp\\bin\\scripts\\aixml-skeletons\\find-by-key.xml",
  "viPath": "C:\\Temp\\Find by Key.vi"
}
```

```powershell
& "C:\Tools\labview-mcp\bin\LabVIEWMCP.exe" --call lvai_generate_vi --args generate.json
```

The answer says whether the VI was written, whether it is executable and whether its diagram was
laid out. An existing VI at that path is overwritten.

Now run it. Save as `run.json`:

```json
{ "viPath": "C:\\Temp\\Find by Key.vi" }
```

```powershell
& "C:\Tools\labview-mcp\bin\LabVIEWMCP.exe" --call lvai_run_vi_and_read_values --args run.json
```

The answer holds the value of every indicator. Inputs can be set in the same call:
`--describe-tool` shows how.

## Use it in a script

Check the exit code first, then `ok`:

```powershell
$answer = & "C:\Tools\labview-mcp\bin\LabVIEWMCP.exe" --call lvai_exec_state --args args.json
if ($LASTEXITCODE -ne 0) { throw "Not answered: $answer" }
$result = ($answer -join "`n") | ConvertFrom-Json
if (-not $result.ok) { throw $result.error }
```

## Troubleshooting

| What you see | Why, and what helps |
|---|---|
| `unknownTool` | The name is wrong. `similar` in the answer lists close ones; `--tools` lists all |
| `badArguments` | An argument is missing, misspelt or of the wrong type. The answer lists the accepted ones |
| `--args could not be read as a JSON object` | Usually single backslashes in a path, or inline JSON that lost its quotes. Use a file |
| `projectChangeWhileParallel` | A project change runs alone. The call waited 45 s for another one to end, and did nothing. Repeat it when that one, named in the answer, has finished |
| `labviewNotRunning` | Start LabVIEW, or call `lvai_ensure_labview` |
| A call does not end | Often a LabVIEW dialog waiting for an answer. `--call lvai_labview_state` in a second shell shows it |
| `[tool] still running (60 s)` | Not an error: a sign of life on stderr every 30 s |

**Do not use the MCP server and the command line on one LabVIEW at the same time.** They do not see
each other's calls.

Anything else: [troubleshooting.md](troubleshooting.md).

## Command line or MCP server?

Both run the same tools through the same code and give the same answers. ✅ marks the better
option; no mark means a tie.

| | 💻 Command line (`--call`) | 🔌 MCP server |
|---|---|---|
| **Access** | | |
| Requirements | ✅ An agent that may run shell commands | A client that supports MCP, and is allowed to |
| Scripts and CI | ✅ Works directly, with exit codes | Needs an MCP client |
| After an update | ✅ Active from the next call | Client restart needed |
| **Speed** | | |
| Reference or palette lookup | 0.4–0.6 s | ✅ under 0.1 s |
| Example search | about 5 s | ✅ 0.6 s once loaded |
| Four VIs generated at once | 5.2 s | ✅ 2.9 s |
| **Running work** | | |
| Getting a long result | ✅ One call returns the final result | Collected separately after 50 s |
| Surviving a timeout | A shell timeout stops the work midway | ✅ The work continues in the server |
| Parallel agents | Supported; LabVIEW steps take turns | Supported; LabVIEW steps take turns |
| **Working with an agent** | | |
| Finding tools | Agent searches with `--tools` and `--describe-tool` | ✅ Tools and parameters are visible directly |
| Model context | ✅ Only the descriptions it looks up | Some clients load every description up front |
| Working rules | Agent must request them with `--brief` | ✅ Delivered at startup |
| `labview-*` agents | Not supported yet | ✅ Included |
| **Safety** | | |
| Permissions | All tools share one command, so it is all or nothing | ✅ Set per tool; read-only tools can run without a prompt |

Take the MCP server if you can. Take the command line where MCP is blocked, or for scripts and CI.
