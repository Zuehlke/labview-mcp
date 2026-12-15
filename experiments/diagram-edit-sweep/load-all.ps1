# Run load.ps1 over a whole list; when LabVIEW dies, note the file, start LabVIEW again with
# `LabVIEWMCP --ensure-labview` and go on after it. Every file that ended LabVIEW is in crashes.txt.
#
#   powershell -File load-all.ps1 <list.txt> <out.jsonl> <LabVIEWMCP.exe>
param([string]$List, [string]$Out, [string]$Exe)

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$ps32 = "$env:WINDIR\SysWOW64\WindowsPowerShell\v1.0\powershell.exe"
$crashes = Join-Path (Split-Path -Parent $Out) "crashes.txt"
$total = @(Get-Content -LiteralPath $List -Encoding UTF8).Count
$start = 0
while ($start -lt $total) {
    if (-not (Get-Process LabVIEW -ErrorAction SilentlyContinue)) { & $Exe --ensure-labview | Out-Null; Start-Sleep -Seconds 5 }
    & $ps32 -ExecutionPolicy Bypass -File (Join-Path $here "load.ps1") $List $Out $start
    $code = $LASTEXITCODE
    $done = @(Get-Content -LiteralPath $Out -Encoding UTF8)
    $last = $done[-1] | ConvertFrom-Json
    if ($code -eq 0) { break }
    if ($code -eq 3) {
        # the VI that was loading when LabVIEW went: the line written with labviewGone, or the
        # one after the last line that has a state
        if ($last.state -eq "labviewGone") {
            # found gone BEFORE this file was asked for: the file before it ended LabVIEW after
            # answering; this one is loaded again after the restart
            $prev = $done[-2] | ConvertFrom-Json
            "$($prev.i)`t$($prev.path)`tafterAnswer" | Add-Content -LiteralPath $crashes -Encoding UTF8
            $start = [int]$last.i
        } else {
            "$($last.i)`t$($last.path)" | Add-Content -LiteralPath $crashes -Encoding UTF8
            $start = [int]$last.i + 1
        }
        Start-Sleep -Seconds 3
        continue
    }
    Write-Error "load.ps1 ended with $code"; exit $code
}
