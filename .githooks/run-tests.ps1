# ============================================================================
#  LabVIEW MCP — pre-push test gate (invoked by .githooks/pre-push)
#  ---------------------------------------------------------------------------
#  0. Resolves WHICH working tree to test — from git, not from this script's own
#     location. See "the worktree trap" below; getting this wrong made the gate
#     report PASS for a tree nobody was pushing.
#  1. Makes sure the `dotnet` on PATH actually has an SDK. See "the SDK trap".
#  2. Stops any running MCP server. It has to: there is one configuration
#     (Debug) and one artifact, and `dotnet test` rebuilds the main project as a
#     dependency — into the very file the running server holds open. Without the
#     stop the build fails with MSB3027, but only when the sources actually
#     changed, which makes it an intermittent mystery rather than an error.
#  3. Runs the test suite.
#  Exits 0 only when ALL tests pass — any other exit code blocks the push.
#
#  Stopping is safe: no state lives in the process. But note the Claude client
#  does NOT restart a killed MCP server inside a session, so the lvai_* tools
#  stay gone until the client is restarted. That is the cost of having a single
#  configuration; the alternative was a second build flavour nobody could keep
#  straight.
#
#  ---------------------------------------------------------------------------
#  THE WORKTREE TRAP (measured 2026-09-11, and it made this gate WORSE THAN NONE)
#  ---------------------------------------------------------------------------
#  This script used to derive the tree under test from its OWN location:
#
#      $repoRoot = Split-Path -Parent $PSScriptRoot      # WRONG
#
#  `core.hooksPath` is git *config*, and config is shared between a repository
#  and every linked worktree — so each worktree inherits the MAIN checkout's
#  hooks directory. (Worse, the value stored in this repo's per-worktree config
#  is ABSOLUTE: `C:\...\labview-mcp\.githooks`. A relative `.githooks` would
#  have resolved per-worktree and hidden the bug behind luck.) So when pushing
#  from `.claude/worktrees/<name>`, $PSScriptRoot was the MAIN checkout's
#  `.githooks`, and the gate tested whatever was checked out at main.
#
#  Measured: pushing a branch from a worktree, the hook printed
#  `Failed: 0, Passed: 1625` while the same script run by hand inside that
#  worktree printed `Failed: 0, Passed: 1667`. The 42 missing tests were exactly
#  the two files the pushed branch added. A green gate, for an unrelated tree.
#
#  What is authoritative instead: git runs a hook with the PUSHED worktree as the
#  process working directory. Measured with a probe hook in a real linked
#  worktree — cwd, `git rev-parse --show-toplevel` and `--git-dir` all named the
#  worktree, and `GIT_DIR` was exported as `<main>/.git/worktrees/<name>`, which
#  does not misdirect `--show-toplevel`. So ASK GIT.
#
#  There is deliberately NO silent fallback to $PSScriptRoot when git answers: a
#  git answer that does not contain the test project is an error worth stopping
#  on, because falling back is precisely the wrong-tree behaviour this replaced.
#  The script-location route survives only for "git is not available at all".
#
#  ---------------------------------------------------------------------------
#  THE SDK TRAP (measured 2026-09-11 on this station)
#  ---------------------------------------------------------------------------
#  `C:\Program Files\dotnet` holds a RUNTIME only — `dotnet.exe`, `host`,
#  `shared`, and no `sdk` directory — while the SDK (8.0.424) is installed
#  per-user at `C:\Users\<user>\.dotnet`. Program Files comes FIRST on PATH, so a
#  bare `dotnet build` / `dotnet test` dies with "No .NET SDKs were found" and a
#  link to the download page. Inside the hook that aborts the push with a message
#  about installing .NET, which is not what went wrong. So preflight the SDK, and
#  where an SDK-bearing `dotnet` is discoverable elsewhere, use THAT one and say
#  so rather than failing with advice.
# ============================================================================

param(
    # Resolve the tree under test, print it, and exit 0 — without stopping any
    # server and without running the suite. Two uses: a human can check what the
    # gate is aimed at, and PrePushGateTests drives it against a real linked
    # worktree, which is the only way to prove the trap above stays fixed.
    [switch]$ResolveOnly,

    # Resolve the tree, then print which MCP server processes step 2 WOULD stop, and
    # exit 0 without stopping anything or running the suite. PrePushGateTests uses it
    # to prove that a server outside the tree under test is never on that list.
    [switch]$ShowStopPlan,

    # Also run the tests marked [Trait("Category", "Interactive")]. They press keys on a LabVIEW
    # panel and need the keyboard focus, so whatever the user does meanwhile can fail them
    # (SignalLatchedTests failed two pushes on 2026-11-24 while a demo project was open). The
    # gate leaves them out; run them by hand with this switch, hands off the keyboard.
    [switch]$IncludeInteractive,

    # Run the whole suite in ONE process, as until 2026-12-23. The default is four at once: 142 s
    # instead of 362 s (docs/test-suite-time.md). A machine with fewer than four cores gets one anyway.
    [switch]$OneProcess,

    # Run the suite the way the RELEASE WORKFLOW runs it (.github/workflows/release.yml, the only
    # workflow that tests): a fresh one-commit clone of HEAD, no LabVIEW, an empty export cache, no
    # settings file, culture en-US. Four tests that needed vi.lib passed here and stopped the release
    # v3.8.6 there (2026-12-16). Only what is COMMITTED is tested. The clone has a build output of
    # its own, so no MCP server of this tree is stopped. Afterwards smoke-cli.ps1 calls that build from
    # the command line - the one thing here that GitHub does not run.
    [switch]$AsOnGitHub
)

# Let $LASTEXITCODE — not an exception — carry dotnet's result, even under
# PowerShell 7's native-command error handling.
$ErrorActionPreference = 'Continue'
if (Get-Variable -Name PSNativeCommandUseErrorActionPreference -ErrorAction SilentlyContinue) {
    $PSNativeCommandUseErrorActionPreference = $false
}

$TestProjectRelativePath = 'tests\LabVIEWMCP.Tests\LabVIEWMCP.Tests.csproj'

Write-Host ''
Write-Host '================================================================' -ForegroundColor Cyan
Write-Host '  pre-push gate: LabVIEW MCP tests' -ForegroundColor Cyan
Write-Host '================================================================' -ForegroundColor Cyan

# -- 0) resolve WHICH tree to test ------------------------------------------
# Normalise git's forward slashes to a native path so the printed line matches
# what every other tool in this repo shows.
function Convert-ToNativePath([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) { return $null }
    try { return [IO.Path]::GetFullPath($path.Trim()) } catch { return $path.Trim() }
}

$treeFromGit = $null
$gitAvailable = $false
if (Get-Command git -ErrorAction SilentlyContinue) {
    $gitAvailable = $true
    $topLevel = & git rev-parse --show-toplevel 2>$null
    if ($LASTEXITCODE -eq 0 -and $topLevel) {
        $treeFromGit = Convert-ToNativePath (@($topLevel)[0])
    }
}

# Git EXPORTS GIT_DIR to a hook - measured with a probe hook in a linked worktree, where it
# was `<main>/.git/worktrees/<name>`. So its presence is how this script knows it is running
# as a hook rather than by hand, and that distinction decides whether a fallback is allowed.
$invokedAsHook = -not [string]::IsNullOrEmpty($env:GIT_DIR)

if ($treeFromGit) {
    $repoRoot = $treeFromGit
    $resolvedBy = 'git rev-parse --show-toplevel'
} elseif ($invokedAsHook) {
    # A GATE THAT CANNOT ESTABLISH WHAT IT IS TESTING MUST NOT SAY PASS.
    #
    # Found the hard way, 2026-09-11: with `core.bare` accidentally set to true on the shared
    # config, `rev-parse --show-toplevel` answered "fatal: this operation must be run in a work
    # tree" - and an earlier version of this script fell back to its own location, tested the
    # MAIN checkout and printed PASS for a worktree's push. That is the exact defect this file
    # exists to prevent, walking back in through the fallback. So when git is driving us and
    # git cannot name the work tree, stop.
    Write-Host ''
    Write-Host '  ERROR: git could not name the work tree being pushed.' -ForegroundColor Red
    Write-Host '         Refusing to guess: this gate must not report PASS for a tree it only' -ForegroundColor DarkGray
    Write-Host '         assumed. Check the repository state - `git status` here, and' -ForegroundColor DarkGray
    Write-Host '         `git config --show-origin --get core.bare` (it must be false for a' -ForegroundColor DarkGray
    Write-Host '         normal checkout; true makes every work-tree operation fail).' -ForegroundColor DarkGray
    Write-Host '         Then push again, or bypass in an emergency: git push --no-verify' -ForegroundColor DarkGray
    exit 1
} else {
    # Run by hand outside a repository - an exported tree, a zip, a CI checkout with no git
    # metadata. No push is in flight, so the script's own location is the best evidence there
    # is, and the header says plainly that it was used.
    $repoRoot = Convert-ToNativePath (Split-Path -Parent $PSScriptRoot)
    $resolvedBy = if ($gitAvailable) { 'script location - NOT inside a git work tree' }
                  else               { 'script location - git not on PATH' }
}

$testProj = Join-Path $repoRoot $TestProjectRelativePath

# Print the aim BEFORE doing anything, so a wrong tree is visible in the output
# instead of inferable only from a test count.
Write-Host ("  tree under test : {0}" -f $repoRoot)
Write-Host ("  test project    : {0}" -f $testProj)
Write-Host ("  resolved by     : {0}" -f $resolvedBy) -ForegroundColor DarkGray

# Name a linked worktree explicitly. This is the case that used to be silently
# wrong, so it is the case worth being loud about.
if ($gitAvailable -and $treeFromGit) {
    $commonDir = & git rev-parse --git-common-dir 2>$null
    $gitDir    = & git rev-parse --git-dir 2>$null
    if ($commonDir -and $gitDir -and
        (Convert-ToNativePath (@($commonDir)[0])) -ne (Convert-ToNativePath (@($gitDir)[0]))) {
        $branch = & git rev-parse --abbrev-ref HEAD 2>$null
        Write-Host ("  worktree        : linked (branch {0})" -f (@($branch)[0])) -ForegroundColor DarkGray
    }
}

if (-not (Test-Path $testProj)) {
    Write-Host ''
    Write-Host "  ERROR: test project not found at $testProj" -ForegroundColor Red
    if ($treeFromGit) {
        Write-Host '         git named that work tree, so this is not the worktree trap -' -ForegroundColor DarkGray
        Write-Host '         the pushed tree genuinely has no test project. Refusing to test' -ForegroundColor DarkGray
        Write-Host '         some other tree instead, which is what this gate used to do.' -ForegroundColor DarkGray
    }
    exit 1
}

if ($ResolveOnly) {
    Write-Host ''
    Write-Host '  -ResolveOnly: stopping here without building or testing.' -ForegroundColor DarkGray
    exit 0
}

# -- 0b) as on GitHub: this script again, inside a fresh clone ---------------
if ($AsOnGitHub) {
    if (-not $treeFromGit) {
        Write-Host '  ERROR: -AsOnGitHub clones HEAD and needs a git work tree.' -ForegroundColor Red
        exit 1
    }
    # a hook's GIT_DIR would aim every git call below at the outer repository
    Get-ChildItem env: | Where-Object { $_.Name -like 'GIT_*' } | ForEach-Object { Remove-Item "env:$($_.Name)" }
    $pending = @(& git -C $repoRoot status --porcelain)
    if ($pending.Count -gt 0) {
        Write-Host ("  WARNING: {0} uncommitted change(s) are NOT tested - GitHub sees commits only." -f $pending.Count) -ForegroundColor Yellow
    }
    $runRoot = Join-Path ([System.IO.Path]::GetTempPath()) 'lvmcp-as-on-github'
    if (Test-Path $runRoot) { Remove-Item -Recurse -Force $runRoot }
    New-Item -ItemType Directory -Force -Path $runRoot | Out-Null
    $clone = Join-Path $runRoot 'labview-mcp'
    & git clone --quiet --depth 1 --no-tags ('file:///' + $repoRoot.Replace('\', '/')) $clone
    if ($LASTEXITCODE -ne 0) { Write-Host '  ERROR: the clone failed.' -ForegroundColor Red; exit 1 }
    & git -C $clone checkout --quiet --detach
    Write-Host ("  as on GitHub    : fresh clone of {0}, no LabVIEW, empty cache, en-US" -f (& git -C $clone rev-parse --short HEAD)) -ForegroundColor Cyan

    $hidden = @{
        LABVIEWMCP_HIDE_LABVIEW  = '1'
        LABVIEWMCP_CACHE_DIR     = (Join-Path $runRoot 'cache')
        LABVIEWMCP_SETTINGS      = (Join-Path $runRoot 'no-settings.json')
        LABVIEWMCP_TEST_CULTURE  = 'en-US'
        CI                       = 'true'
        GITHUB_ACTIONS           = 'true'
    }
    $before = @{}
    foreach ($name in $hidden.Keys) {
        $before[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $hidden[$name])
    }
    Push-Location $clone
    try {
        & (Get-Process -Id $PID).Path -NoProfile -ExecutionPolicy Bypass -File (Join-Path $clone '.githooks\run-tests.ps1')
        $code = $LASTEXITCODE
    } finally {
        Pop-Location
        foreach ($name in $hidden.Keys) { [Environment]::SetEnvironmentVariable($name, $before[$name]) }
    }
    # The command line, called as a user calls it - here only, not on GitHub (smoke-cli.ps1 has why).
    # The pushed commit's own script on its own build; a commit from before it has neither.
    $smoke = Join-Path $clone '.githooks\smoke-cli.ps1'
    if ($code -eq 0 -and (Test-Path $smoke)) {
        & (Get-Process -Id $PID).Path -NoProfile -ExecutionPolicy Bypass -File $smoke -PyLabview (Join-Path $repoRoot 'tools\pylabview\runtime')
        $code = $LASTEXITCODE
    }
    if ($code -eq 0) { Remove-Item -Recurse -Force $runRoot -ErrorAction SilentlyContinue }
    else { Write-Host ("  The clone is kept: {0}" -f $clone) -ForegroundColor DarkGray }
    exit $code
}

# -- 1) make sure `dotnet` has an SDK ---------------------------------------
# Returns the path of a `dotnet` that can actually run SDK commands, or $null.
function Find-DotnetWithSdk {
    $candidates = [System.Collections.Generic.List[string]]::new()

    $onPath = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($onPath) { $candidates.Add($onPath.Source) }

    # The usual homes for an SDK the PATH order hides: an explicit DOTNET_ROOT, the
    # per-user install, and any other `dotnet` further down PATH.
    if ($env:DOTNET_ROOT) { $candidates.Add((Join-Path $env:DOTNET_ROOT 'dotnet.exe')) }
    if ($env:USERPROFILE) { $candidates.Add((Join-Path $env:USERPROFILE '.dotnet\dotnet.exe')) }
    if ($HOME)            { $candidates.Add((Join-Path $HOME '.dotnet\dotnet.exe')) }
    Get-Command dotnet -All -ErrorAction SilentlyContinue |
        ForEach-Object { $candidates.Add($_.Source) }

    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate)) { continue }
        if (-not (Test-Path $candidate)) { continue }
        # An SDK directory beside the host is the cheap test, and it is the exact
        # thing missing from the runtime-only install: no process launch needed.
        $sdkDir = Join-Path (Split-Path -Parent $candidate) 'sdk'
        if (-not (Test-Path $sdkDir)) { continue }
        if (@(Get-ChildItem $sdkDir -Directory -ErrorAction SilentlyContinue).Count -gt 0) {
            return (Convert-ToNativePath $candidate)
        }
    }
    return $null
}

$dotnet = Find-DotnetWithSdk
if (-not $dotnet) {
    Write-Host ''
    Write-Host '  ERROR: no .NET SDK found - cannot run the tests.' -ForegroundColor Red
    Write-Host ''
    Write-Host '  This is usually PATH ORDER, not a missing install. A runtime-only' -ForegroundColor DarkGray
    Write-Host '  "C:\Program Files\dotnet" (dotnet.exe + shared, NO sdk directory) ahead of a' -ForegroundColor DarkGray
    Write-Host '  per-user SDK in "%USERPROFILE%\.dotnet" gives exactly this, and dotnet reports' -ForegroundColor DarkGray
    Write-Host '  it as "No .NET SDKs were found" with a download link.' -ForegroundColor DarkGray
    Write-Host ''
    Write-Host '  Check which hosts you have, and whether each has an sdk directory:' -ForegroundColor DarkGray
    Write-Host '      Get-Command dotnet -All | ForEach-Object { $_.Source }' -ForegroundColor DarkGray
    Write-Host '      dotnet --list-sdks' -ForegroundColor DarkGray
    Write-Host ''
    Write-Host '  If one of them does, put it first for this shell:' -ForegroundColor DarkGray
    Write-Host '      $env:PATH = "$env:USERPROFILE\.dotnet;$env:PATH"' -ForegroundColor DarkGray
    Write-Host '  Otherwise install an SDK: https://aka.ms/dotnet/download' -ForegroundColor DarkGray
    exit 1
}

$dotnetDir = Split-Path -Parent $dotnet
$firstOnPath = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if ($firstOnPath -and (Convert-ToNativePath $firstOnPath) -ne $dotnet) {
    # The first `dotnet` on PATH has no SDK. Put the one that does in front for
    # this process, so MSBuild's own child `dotnet` calls agree with ours.
    Write-Host ("  -> dotnet on PATH has no SDK; using {0}" -f $dotnet) -ForegroundColor Yellow
    Write-Host ("     (PATH had {0} first - runtime only)" -f $firstOnPath) -ForegroundColor DarkGray
    $env:PATH = "$dotnetDir;$env:PATH"
}

# -- 2) free the build output ------------------------------------------------
# ONLY THIS TREE'S OWN BUILD. This used to stop every process named LabVIEWMCP on the
# machine - measured 2026-10-10 killing an INSTALLED plugin that was serving another
# Claude session, which then reported the server as "failed to connect" until the
# client was restarted. Only an exe under this tree's src\LabVIEWMCP\bin can lock the
# build output, so only those are stopped; a process whose path cannot be read is
# left alone and named.
$buildOutput = Join-Path $repoRoot 'src\LabVIEWMCP\bin'
$all = @(Get-Process -Name 'LabVIEWMCP' -ErrorAction SilentlyContinue)
$running = @($all | Where-Object {
    $_.Path -and (Convert-ToNativePath $_.Path).StartsWith($buildOutput + '\', [System.StringComparison]::OrdinalIgnoreCase)
})
$leftAlone = @($all | Where-Object { $running -notcontains $_ })

if ($ShowStopPlan) {
    Write-Host ("  build output    : {0}" -f $buildOutput)
    foreach ($p in $running)   { Write-Host ("  would stop      : pid {0}  {1}" -f $p.Id, $p.Path) }
    foreach ($p in $leftAlone) { Write-Host ("  would leave     : pid {0}  {1}" -f $p.Id, $p.Path) }
    Write-Host '  -ShowStopPlan: stopping here without stopping anything or testing.' -ForegroundColor DarkGray
    exit 0
}

foreach ($p in $leftAlone) {
    Write-Host ("  -> leaving pid {0} alone: not this tree's build ({1})" -f $p.Id, $p.Path) -ForegroundColor DarkGray
}
if ($running.Count -gt 0) {
    Write-Host ("  -> stopping {0} MCP server process(es) - they lock the build output" -f $running.Count) -ForegroundColor Yellow
    $running | ForEach-Object { Write-Host "     pid $($_.Id)  $($_.Path)" -ForegroundColor DarkGray }
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    # The OS releases the file handles a moment after the process dies.
    Start-Sleep -Milliseconds 700
    Write-Host '     (restart the Claude client afterwards to get the lvai_* tools back)' -ForegroundColor DarkGray
}

# -- 3) run the tests -------------------------------------------------------
Write-Host '  -> dotnet test (Debug / net8.0) ...' -ForegroundColor Yellow
Write-Host ''

# THE TESTS GET THEIR OWN TEMP. Measured 2026-10-10: a test run leaves a 14-byte stub
# lvai_run_and_read_typed.vi in %TEMP%\LabVIEWMCP\helpers, and the helper cache trusts
# file times, so every runner call of an INSTALLED server on the same machine then
# answered 1059. Pointing TEMP/TMP at a folder of the gate's own keeps the real cache
# out of reach; it lives only in this process's environment.
$testTemp = Join-Path ([System.IO.Path]::GetTempPath()) 'LabVIEWMCP-pre-push'
New-Item -ItemType Directory -Force -Path $testTemp | Out-Null
$env:TEMP = $testTemp
$env:TMP = $testTemp
Write-Host ("  test TEMP       : {0}" -f $testTemp) -ForegroundColor DarkGray

# Run from the tree under test, so anything resolved relative to the working
# directory (a nuget.config, a Directory.Build.* probe) belongs to that tree too.
Push-Location $repoRoot
try {
    & $dotnet build $testProj --configuration Debug --nologo -v quiet -clp:ErrorsOnly
    $code = $LASTEXITCODE
    if ($code -ne 0) {
        Write-Host '  the build failed.' -ForegroundColor Red
    } else {
        # SEPARATE PROCESSES, not xunit's parallel collections: many tests set static switches. Each
        # has its own TEMP, because the test cache and the job folder lie there (CacheRedirect).
        # 'rest' is the complement of the others, so a new namespace cannot fall out.
        $name = 'FullyQualifiedName'
        $areas = @('Layout', 'Tools', 'Infra')
        $parts = [ordered]@{}
        if ($OneProcess -or [Environment]::ProcessorCount -lt 4) {
            $parts['all'] = 'Category!=Interactive'
        } else {
            foreach ($a in $areas) { $parts[$a.ToLowerInvariant()] = "Category!=Interactive&$name~LabVIEWMcp.Tests.$a." }
            $parts['rest'] = 'Category!=Interactive&' + (($areas | ForEach-Object { "$name!~LabVIEWMcp.Tests.$_." }) -join '&')
        }

        function Start-Part([string]$part, [string]$filter) {
            $dir = Join-Path $testTemp $part
            New-Item -ItemType Directory -Force -Path $dir | Out-Null
            $trx = Join-Path $dir 'result.trx'
            if (Test-Path $trx) { Remove-Item -Force $trx }
            $env:TEMP = $dir
            $env:TMP = $dir
            $log = Join-Path $dir 'log.txt'
            $arguments = @('test', "`"$testProj`"", '--configuration', 'Debug', '--no-build', '--nologo',
                           '--filter', "`"$filter`"", '--logger', '"trx;LogFileName=result.trx"',
                           '--results-directory', "`"$dir`"")
            $process = Start-Process -FilePath $dotnet -ArgumentList $arguments -PassThru -NoNewWindow `
                -RedirectStandardOutput $log -RedirectStandardError (Join-Path $dir 'error.txt')
            $null = $process.Handle      # without it Windows PowerShell answers no ExitCode
            $env:TEMP = $testTemp
            $env:TMP = $testTemp
            [pscustomobject]@{ Name = $part; Process = $process; Log = $log; Trx = $trx; Reported = $false }
        }

        # Prints one finished part and answers whether it is green. A part that ran NO test is not:
        # `dotnet test` answers 0 when its filter matches nothing.
        function Test-Part($run) {
            $run.Process.WaitForExit()
            $ran = 0; $passed = 0; $failed = 0
            if (Test-Path $run.Trx) {
                $counters = ([xml](Get-Content -Raw -Encoding UTF8 $run.Trx)).TestRun.ResultSummary.Counters
                $ran = [int]$counters.executed; $passed = [int]$counters.passed; $failed = [int]$counters.failed
            }
            $script:testsRun += $ran
            $seconds = [int]((Get-Date) - $run.Process.StartTime).TotalSeconds
            $green = $run.Process.ExitCode -eq 0 -and $ran -gt 0 -and $passed -eq $ran
            $color = if ($green) { 'Green' } else { 'Red' }
            Write-Host ("  {0,-12} {1,5} run, {2,5} passed, {3} failed  ({4} s, exit {5})" -f $run.Name, $ran, $passed, $failed, $seconds, $run.Process.ExitCode) -ForegroundColor $color
            if (-not $green) {
                if ($ran -eq 0) { Write-Host '  this part ran NO test.' -ForegroundColor Red }
                Get-Content -Encoding UTF8 $run.Log | Write-Host
                Get-Content -Encoding UTF8 (Join-Path (Split-Path -Parent $run.Log) 'error.txt') | Write-Host
            }
            return $green
        }

        if (-not $IncludeInteractive) {
            Write-Host '  -> leaving out Category=Interactive tests (focus-dependent; -IncludeInteractive runs them)' -ForegroundColor DarkGray
        }
        Write-Host ("  -> {0} process(es): {1}" -f $parts.Count, ($parts.Keys -join ', ')) -ForegroundColor DarkGray
        $script:testsRun = 0
        $runs = @()
        try {
            foreach ($part in $parts.Keys) { $runs += Start-Part $part $parts[$part] }
            while ($open = @($runs | Where-Object { -not $_.Reported })) {
                foreach ($run in $open) {
                    if (-not $run.Process.HasExited) { continue }
                    $run.Reported = $true
                    if (-not (Test-Part $run)) { $code = 1 }
                }
                Start-Sleep -Milliseconds 300
            }
            if ($IncludeInteractive) {
                # alone: they press keys and need the focus
                Write-Host '  -> Category=Interactive tests (keep hands off the keyboard)' -ForegroundColor Yellow
                $runs += Start-Part 'interactive' 'Category=Interactive'
                if (-not (Test-Part $runs[-1])) { $code = 1 }
            }
        } finally {
            # stopped half-way: the parts this run started, and nothing else
            $runs | Where-Object { -not $_.Process.HasExited } | ForEach-Object { & taskkill /F /T /PID $_.Process.Id 2>$null | Out-Null }
        }
        Write-Host ("  {0} tests run" -f $script:testsRun)
    }
} finally {
    Pop-Location
}

Write-Host ''
if ($code -eq 0) {
    Write-Host ("  PASS: all tests green in {0} - push continues." -f $repoRoot) -ForegroundColor Green
} else {
    Write-Host ("  FAIL: tests did not pass (exit {0}) - push aborted." -f $code) -ForegroundColor Red
    Write-Host ("        Tree tested: {0}" -f $repoRoot) -ForegroundColor DarkGray
    Write-Host '        Fix the tests, or bypass in an emergency: git push --no-verify' -ForegroundColor DarkGray
}

exit $code
