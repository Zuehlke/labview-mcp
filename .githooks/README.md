# Git hooks

Versioned Git hooks for this repo.

## What it does

`pre-push` runs the test suite before every push and **rejects the push unless all tests
pass**. The suite needs no LabVIEW, no hardware and no network, and takes about
three to four minutes with the build (2026-12-23; twelve on 2026-12-16).

**The suite runs in four processes at once** since 2026-12-23: Layout, Tools, Infra and the rest, which is
the complement of the others. Each has its own `TEMP` below the gate's, and a part that ran no test
fails the gate. `-OneProcess` runs it as before, and so does a machine with fewer than four cores.
`docs/test-suite-time.md`.

Before testing, a run WITHOUT `-AsOnGitHub` **stops an MCP server running from this tree's own build output**
(`src\LabVIEWMCP\bin`). It has to: there is a single configuration and a single artifact (README
section 3), and `dotnet test` rebuilds the main project as a dependency — into the very file the
running server holds open. Without the stop the build fails with `MSB3027`, but only when the
sources actually changed, which makes it an intermittent mystery rather than an error.

**A server running from anywhere else is left alone, and named.** Until 2026-10-10 the gate stopped
every process called `LabVIEWMCP` on the machine, and that killed an INSTALLED plugin serving
another Claude session, which then reported the server as "failed to connect" until its client was
restarted. Only an exe under this tree's `bin` can lock this tree's build output, so only those are
stopped; a process whose path cannot be read is left alone too. `-ShowStopPlan` prints what would be
stopped and what left, and exits without stopping or testing anything.

Stopping is safe — no state lives in the process — but the Claude client does **not** restart a
killed MCP server inside a session, so the `lvai_*` tools stay gone until the client is
restarted. Prefer running this script over a bare `dotnet test` so the stop is deterministic.

**The suite runs with its own `TEMP`**, `%TEMP%\LabVIEWMCP-pre-push`, set only in the gate's own
process. Measured the same day: a test run left a 14-byte stub `lvai_run_and_read_typed.vi` in
`%TEMP%\LabVIEWMCP\helpers`, the helper cache trusts file times, and every runner call of an
installed server on the same machine then answered `1059`.

> Ported from the TestStandMCP hook. That one stops processes because its integration tests
> need exclusive access to the TestStand COM engine; here the reason is the file lock on the
> single build artifact. Same mechanism, different cause.

**Focus-dependent tests are left out.** A test marked `[Trait("Category", "Interactive")]` presses
keys on a LabVIEW panel and needs the keyboard focus, so anything the user does at the same time can
fail it - `SignalLatchedTests.A_latched_button_is_pressed_and_a_path_is_set` blocked two pushes on
2026-11-24 while a LabVIEW project was open. The gate filters with
`Category!=Interactive`; `run-tests.ps1 -IncludeInteractive` runs them too, by hand and after the
others have ended, with the keyboard left alone.

## As on GitHub: `-AsOnGitHub`

```powershell
powershell -ExecutionPolicy Bypass -File .githooks/run-tests.ps1 -AsOnGitHub
```

**This is how the `pre-push` hook runs the suite** since 2026-12-16 (the user's decision). The only
workflow that tests is `release.yml`, on a `v*` tag - not a pull request - so a test that needs
LabVIEW passed at every push and first failed in the release: v3.8.6 stopped on four tests that called
`Clear Errors.vi` from `vi.lib`. The run tests a fresh one-commit clone of HEAD (uncommitted changes are named and NOT tested) with

- no LabVIEW: `LABVIEWMCP_HIDE_LABVIEW=1` hides installations, add-ons and running processes from
  the server (`LabViewPresence`) and from `resolve.py`;
- an empty export cache, no settings file, and culture en-US.

**Run `run-tests.ps1` without the switch as well when a change touches LabVIEW itself**: the tests that
use a running LabVIEW or an installed `vi.lib` skip in this mode, and nothing else runs them.

**After a green suite the command line is smoke-tested** (`smoke-cli.ps1`, 2026-12-16): five calls of
the built `LabVIEWMCP.exe` from PowerShell - list, describe, a call with an argument file, a refused
argument, a VI generated. It checks the interface (flags, answer, exit codes), not the tools, takes
seconds and needs no LabVIEW. GitHub does not run it: `release.yml` calls `run-tests.ps1` without
this switch. The generation uses this checkout's `tools\pylabview\runtime` and is skipped, by name,
where there is none. By hand: `powershell -ExecutionPolicy Bypass -File .githooks/smoke-cli.ps1`.

It stops no MCP server: the clone has a build output of its own. What still differs from the runner:
the .NET SDK and Windows version are this machine's. A test that needs LabVIEW's own files looks for
them through `Support/InstalledLabView`, which finds nothing in this mode; six tests looked under
`C:\Program Files` directly and failed the first such run (`LabViewPresenceTests` keeps it so).

## Which working tree it tests

**It asks git, not itself.** The gate resolves the tree under test with
`git rev-parse --show-toplevel`, and prints what it resolved:

```
  tree under test : C:\Users\...\labview-mcp\.claude\worktrees\my-branch
  test project    : C:\Users\...\my-branch\tests\LabVIEWMCP.Tests\LabVIEWMCP.Tests.csproj
  resolved by     : git rev-parse --show-toplevel
  worktree        : linked (branch claude/my-branch)
```

Read those lines. They are the whole point of the paragraph below.

### The worktree trap (measured 2026-09-11)

The script used to derive the tree from its **own location**, `Split-Path -Parent $PSScriptRoot`.
That is wrong in a linked worktree, and wrong in the worst possible direction.

`core.hooksPath` is git **config**, and config is shared between a repository and every linked
worktree — so each worktree inherits the main checkout's hooks directory. (In this repository the
stored value is also *absolute*: `git config --show-origin --get core.hooksPath` reports
`C:\...\labview-mcp\.githooks` from `.git/worktrees/<name>/config.worktree`, written by the
worktree tooling. A relative `.githooks` would have resolved per-worktree and hidden the bug
behind luck.) So pushing from `.claude/worktrees/<name>` ran the **main checkout's** script, and
the gate tested whatever was checked out at `main`.

Measured while pushing a branch from a worktree: the hook printed `Failed: 0, Passed: 1625` while
the same script run by hand inside that worktree printed `1667`. The 42 missing tests were exactly
the two files the pushed branch added. **A green gate for an unrelated tree is worse than no
gate** — and the only tell was a test count nobody compares.

What is authoritative instead: git runs a hook with the **pushed worktree** as the process working
directory. Measured with a probe hook in a real linked worktree — cwd,
`git rev-parse --show-toplevel` and `--git-dir` all named the worktree, and `GIT_DIR` was exported
as `<main>/.git/worktrees/<name>`, which does not misdirect `--show-toplevel`.

There is deliberately **no silent fallback** to the script's location while git is answering: a
resolved tree with no test project is an error the gate stops on, because falling back to another
tree is precisely the behaviour this replaced. The script-location route survives only for "git is
not on `PATH` at all", and the output says so when it is used.

Check the aim without running anything:

```powershell
powershell -ExecutionPolicy Bypass -File .githooks/run-tests.ps1 -ResolveOnly
```

`PrePushGateTests` builds a real `git worktree add` fixture with the absolute `core.hooksPath` and
drives the real script through it, because a fixture that merely *looked* like a worktree passed
against the broken script too.

### The same trap, twice more

Two other places asked "which tree am I in?" and got it wrong the same way. Both are fixed, and
both are worth recognising, because the signal is always a **green** result about someone else's
code:

| Where | What it did | Why |
|---|---|---|
| `AixmlCheckTests.RepoRoot` | linted **main's** `scripts\` instead of the branch's | walked for a *directory* called `.git`; a worktree's `.git` is a **file**, so the walk went past it to the main checkout above |
| `Directory.Build.targets` | re-ran its one-time hook setup on **every** worktree build, warning `MSB3371` three times | MSBuild's `Exists()` is true for a file, so `Exists('.git')` fired in a worktree where the marker can never be written |

`tests/LabVIEWMCP.Tests/Support/RepoTree.cs` is now the single resolver for the test side: it
matches on `CLAUDE.md` beside `scripts\` — repository content, which is the same in a worktree, a
clone and a CI checkout — rather than on `.git`, whose *kind* of filesystem object depends on how
the tree was created.

### A hook inherits `GIT_*`, and a child git process obeys it

Anything the gate runs inherits the variables git exported: `GIT_DIR` always, and during a push
`GIT_INDEX_FILE`, `GIT_PREFIX` and `GIT_QUARANTINE_PATH` as well. A child `git` obeys those in
preference to its own working directory — so a test that shells out to `git` is, by default,
operating on **the repository being pushed**.

**Measured 2026-09-11, and it damaged the repo.** `PrePushGateTests` builds its fixture with
`git init` / `git add` / `git commit`. Run under a plain `dotnet test` all 1640 tests passed; run
from inside the hook, 6 failed with exit 128 — and `git init` with an inherited `GIT_DIR` and no
work tree **set `core.bare = true` on the real repository**, after which every work-tree operation
answered `fatal: this operation must be run in a work tree`. Repaired with
`git config core.bare false`; `git fsck` was clean.

Two things came out of it, and both are now in place:

- The tests strip every `GIT_*` variable from their child processes (`PrePushGateTests.Run`). Any
  future test that invokes `git` must do the same.
- The gate no longer *guesses* when git cannot name the work tree. That broken state was what
  revealed it: the first fixed script fell back to its own location, tested the main checkout and
  printed **PASS** for a worktree's push — the original defect returning through the escape hatch.
  `GIT_DIR` being set is how the script knows it is a hook, and as a hook git's answer is
  mandatory.

The general lesson, which is the repository's own: **a fix verified only by the test written
alongside it is not verified.** A plain `dotnet test` was green throughout; only a real
`git push` from a worktree found either problem.

**AND THE SAME LEAK REWROTE THE REPO'S IDENTITY, which is the symptom that actually reached a
commit.** `core.bare` was the loud half; the quiet half is that the fixture also ran
`git config user.email` / `user.name` / `commit.gpgsign`, so the real `.git/config` gained a
`[user]` section reading `fixture <fixture@example.invalid>` and a `[commit] gpgsign = false` —
**neither section existed before** — and the next two commits on the branch were authored by
`fixture`. Nothing warns: `git commit` uses whatever identity resolves, and the repo-local value
wins over the global one. **The repair is to UNSET the local keys, not to set a value**: the
identity had always come from `~/.gitconfig`, so writing a guessed name would have pinned the repo
to it for ever. `git config --unset user.name`, `--unset user.email`, `--unset commit.gpgsign`,
then `git rebase <base> --exec "git commit --amend --no-edit --reset-author"` over the affected
range. Check with `git config --show-origin --get user.name` — the *origin* is the answer, not the
value.

So one inherited `GIT_DIR` produced three distinct kinds of damage — a bare repo, a wrong author,
and silently disabled commit signing — and only the first announced itself. **When a stray process
has written to a repo's config, diff the whole file against what it should contain rather than
fixing the symptom you noticed.**

## The .NET SDK preflight

The gate checks for a usable SDK before building, and uses an SDK-bearing `dotnet` even when it is
not the first one on `PATH`.

**Measured 2026-09-11 on this station.** `C:\Program Files\dotnet` holds a runtime only —
`dotnet.exe`, `host`, `shared`, and **no `sdk` directory** — while the SDK (8.0.424) is installed
per-user at `C:\Users\<user>\.dotnet`. Program Files comes **first** on `PATH`, so a bare
`dotnet build` / `dotnet test` dies with:

```
  * You intended to execute a .NET SDK command:
      No .NET SDKs were found.
```

That aborted a push once, with a message about downloading .NET for what is purely **PATH order**.
So the gate looks for a `dotnet` with an `sdk\` directory beside it — checking `DOTNET_ROOT`,
`%USERPROFILE%\.dotnet`, and every `dotnet` on `PATH` — prepends that one for its own process, and
says which it used:

```
  -> dotnet on PATH has no SDK; using C:\Users\<user>\.dotnet\dotnet.exe
     (PATH had C:\Program Files\dotnet\dotnet.exe first - runtime only)
```

If no SDK is discoverable anywhere it prints the diagnosis and the two commands that confirm it
(`Get-Command dotnet -All`, `dotnet --list-sdks`) instead of relaying the raw dump. To fix it for a
whole shell rather than one hook run:

```powershell
$env:PATH = "$env:USERPROFILE\.dotnet;$env:PATH"
```

## Activation (per clone)

This is **automatic**: on the first `dotnet build` / `dotnet test`, `Directory.Build.targets`
in the repo root runs `git config core.hooksPath .githooks` once per clone (tracked by a
marker in `.git/`, which is never committed). Since you always build before pushing, the hook
is active by the time it matters.

That target deliberately does nothing in a **linked worktree**: `core.hooksPath` is shared
config, so the main checkout's build has already set it for every worktree that will ever
exist. A clone that is only ever built inside a worktree therefore needs the manual line
below - though the worktree tooling in this repository sets `core.hooksPath` itself, so that
gap is not reachable in practice.

Set it manually only if you want the hook active *before* the first build, or if `git` was not
on `PATH` during that build:

```powershell
git config core.hooksPath .githooks
```

Verify:

```powershell
git config core.hooksPath   # -> .githooks
```

## Files

| File | Role |
|---|---|
| `pre-push` | POSIX-sh entry point Git invokes; delegates to PowerShell |
| `run-tests.ps1` | Resolves the tree under test **from git**, preflights the .NET SDK, stops a `bin/`-locking server, runs `dotnet test`, returns the result. `-ResolveOnly` prints the aim and exits without building. |
| `smoke-cli.ps1` | Five calls of the built exe from the command line; run by the hook after the suite |

The `pre-push` stub is forced to LF line endings via `.gitattributes`. Without that, `sh.exe`
on Windows aborts with `bad interpreter: /bin/sh^M` and the hook silently never runs.

## Bypassing (emergencies only)

```powershell
git push --no-verify
```
