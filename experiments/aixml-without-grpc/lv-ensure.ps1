# Make sure a LabVIEW is running AND held by a keeper before a script asks COM for one.
# Dot-sourced by lv-com.ps1 and lv-save.ps1 ahead of their CreateInstance('LabVIEW.Application').
# Without it, a script that found no LabVIEW made COM START one, with no keeper; when the script
# released its last reference, that LabVIEW tried to quit, and JKI SDP.lvlibp:Start.vi (started
# with every LabVIEW on this station) turned the quit into a modal "Abort Running VIs" that every
# later COM call waited behind - a whole selftest run timed out that way on 2026-12-10.
#   - no LabVIEW at all: lv-restart.ps1 (empties LVAutoSave, starts LabVIEW, waits for its COM
#     server, starts a keeper) - nothing is stopped, since nothing runs;
#   - LabVIEW running, no keeper: a keeper is started, and the caller waits until it is attached.
# A LabVIEW the user started by hand never quits on a COM release; a keeper beside it is harmless.
$lvEnsureHere = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not (Get-Process LabVIEW -ErrorAction SilentlyContinue)) {
    $r = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $lvEnsureHere 'lv-restart.ps1')
    if ($LASTEXITCODE -ne 0) { "LV-ENSURE: no LabVIEW, and lv-restart.ps1 failed: $r"; exit 1 }
    "LV-ENSURE: no LabVIEW was running - $r"
} elseif (-not (Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" |
                Where-Object { $_.CommandLine -like '*lv-keeper*' })) {
    $ready = Join-Path $env:TEMP ('lv-keeper-ready-' + [guid]::NewGuid().ToString('N') + '.txt')
    Start-Process powershell -WindowStyle Hidden -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass',
        '-File', (Join-Path $lvEnsureHere 'lv-keeper.ps1'), '-Minutes', '600', '-ReadyFile', $ready) | Out-Null
    $deadline = (Get-Date).AddSeconds(30)
    while (-not (Test-Path $ready) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    if (-not (Test-Path $ready)) { 'LV-ENSURE: the keeper did not attach within 30 s'; exit 1 }
    Remove-Item $ready -ErrorAction SilentlyContinue
    'LV-ENSURE: LabVIEW had no keeper - one is attached now'
}
