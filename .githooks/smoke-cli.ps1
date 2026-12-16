# ============================================================================
#  LabVIEW MCP - smoke test of the command line (docs/cli-mode.md)
#  ---------------------------------------------------------------------------
#  Five calls of the BUILT exe from PowerShell, as a user makes them: does the
#  interface hold - flags, argument file, answer on stdout, exit codes? What the
#  tools do is the test suite's business. Seconds, no LabVIEW (it is hidden).
#
#  run-tests.ps1 -AsOnGitHub runs it on the pushed commit's build. NOT on GitHub:
#  release.yml runs run-tests.ps1 without that switch.
#
#  By hand, on this tree's build:
#      powershell -ExecutionPolicy Bypass -File .githooks\smoke-cli.ps1
# ============================================================================

param(
    # The exe to call; this tree's debug build by default.
    [string]$Exe,
    # The pylabview bundle for the generation; it is not in the repository, so a clone has none.
    [string]$PyLabview
)

$ErrorActionPreference = 'Continue'
if (Get-Variable -Name PSNativeCommandUseErrorActionPreference -ErrorAction SilentlyContinue) {
    $PSNativeCommandUseErrorActionPreference = $false
}

$repo = Split-Path -Parent $PSScriptRoot
if (-not $Exe)       { $Exe = Join-Path $repo 'src\LabVIEWMCP\bin\Debug\net8.0\LabVIEWMCP.exe' }
if (-not $PyLabview) { $PyLabview = Join-Path $repo 'tools\pylabview\runtime' }

Write-Host ''
Write-Host ("  -> command-line smoke test: {0}" -f $Exe) -ForegroundColor Yellow
if (-not (Test-Path -LiteralPath $Exe)) {
    Write-Host '  FAIL: there is no such build.' -ForegroundColor Red
    exit 1
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) ('lvmcp-smoke-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null
$settings = @{
    LABVIEWMCP_HIDE_LABVIEW = '1'
    LABVIEWMCP_CACHE_DIR    = (Join-Path $work 'cache')
    LABVIEWMCP_SETTINGS     = (Join-Path $work 'no-settings.json')
    LABVIEWMCP_PYLABVIEW    = $PyLabview
}
$before = @{}
foreach ($name in $settings.Keys) {
    $before[$name] = [Environment]::GetEnvironmentVariable($name)
    [Environment]::SetEnvironmentVariable($name, $settings[$name])
}

$script:failed = 0
# Runs the exe and checks its exit code, then what $Test says about the answer.
function Check([string]$what, [int]$code, [string[]]$arguments, [scriptblock]$test) {
    $text = (& $Exe @arguments) -join "`n"
    $got = $LASTEXITCODE
    $why = $null
    if ($got -ne $code) { $why = "exit code $got, expected $code" }
    else {
        try { if (-not (& $test $text)) { $why = 'the answer is not the expected one' } }
        catch { $why = $_.Exception.Message }
    }
    if (-not $why) { Write-Host ("     ok    {0}" -f $what) -ForegroundColor DarkGray; return }
    $script:failed++
    Write-Host ("     FAIL  {0}: {1}" -f $what, $why) -ForegroundColor Red
    Write-Host ('           ' + $text.Substring(0, [Math]::Min(600, $text.Length)).Replace("`n", "`n           ")) -ForegroundColor DarkGray
}

# With the BOM Windows PowerShell 5.1 writes, as a user's own script would.
function ArgumentFile([hashtable]$arguments) {
    $path = Join-Path $work ([guid]::NewGuid().ToString('N') + '.json')
    [System.IO.File]::WriteAllText($path, ($arguments | ConvertTo-Json), (New-Object System.Text.UTF8Encoding $true))
    return $path
}

try {
    $skeleton = Join-Path $repo 'scripts\aixml-skeletons\find-by-key.xml'

    Check '--tools lists the tools' 0 @('--tools') {
        param($text) $text -match '(?m)^lvai_generate_vi\b' }

    Check '--describe-tool names the arguments' 0 @('--describe-tool', 'lvai_generate_vi') {
        param($text) ($text | ConvertFrom-Json).arguments.properties.aiXmlFilePath }

    Check '--call answers with a file of arguments' 0 @('--call', 'lvai_check_aixml', '--args', (ArgumentFile @{ aiXmlFilePath = $skeleton })) {
        param($text) ($text | ConvertFrom-Json).ok -eq $true }

    Check 'an unknown argument is refused with exit code 2' 2 @('--call', 'lvai_check_aixml', '--args', (ArgumentFile @{ nonsense = 1 })) {
        param($text) ($text | ConvertFrom-Json).errorKind -eq 'badArguments' }

    if (Test-Path -LiteralPath (Join-Path $PyLabview 'python.exe')) {
        $vi = Join-Path $work 'Smoke.vi'
        Check '--call generates a VI' 0 @('--call', 'lvai_generate_vi', '--args', (ArgumentFile @{ aiXmlFilePath = $skeleton; viPath = $vi })) {
            param($text) ($text | ConvertFrom-Json).ok -eq $true -and (Test-Path -LiteralPath $vi) }
    } else {
        Write-Host ("     skip  --call generates a VI: no pylabview bundle at {0}" -f $PyLabview) -ForegroundColor Yellow
    }
} finally {
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $before[$name]) }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

if ($script:failed -gt 0) {
    Write-Host ("  FAIL: {0} command-line check(s) failed - push aborted." -f $script:failed) -ForegroundColor Red
    exit 1
}
Write-Host '  PASS: the command line answers.' -ForegroundColor Green
exit 0
