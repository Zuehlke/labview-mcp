# Load every VI in a list in the running LabVIEW over ActiveX and record its ExecState, one JSON
# line per VI, flushed before the next: if LabVIEW vanishes, the last line names the VI before the
# one that killed it. Attaches only - LabVIEW must be running (it is never started here).
#
#   powershell -File load.ps1 <list.txt> <out.jsonl> [<start line>]
#
# Part of the diagram-edit stress sweep (sweep.py, 2026-12-15).
param([string]$List, [string]$Out, [int]$Start = 0)

# Run it in the 32-bit PowerShell (SysWOW64) for a 32-bit LabVIEW: the COM server context follows
# the client's bitness. LabVIEW is not in the running object table, so New-Object attaches; a
# LabVIEW it STARTED instead is killed again and the run stops.
$before = @(Get-Process LabVIEW -ErrorAction SilentlyContinue | ForEach-Object Id)
if ($before.Count -ne 1) { Write-Error "expected one running LabVIEW, found $($before.Count)"; exit 2 }
$lv = New-Object -ComObject LabVIEW.Application
$started = @(Get-Process LabVIEW | ForEach-Object Id | Where-Object { $before -notcontains $_ })
if ($started.Count -gt 0) { $started | ForEach-Object { Stop-Process -Id $_ -Force }; Write-Error "COM started a second LabVIEW"; exit 2 }
# PowerShell's own COM binder fails on LabVIEW's type info (NullReferenceException in
# GetTypeAttrForTypeInfo): call by name through IDispatch, as the server does
function Invoke-Com($o, $name, $flags, $argv) {
    [System.__ComObject].InvokeMember($name, $flags, $null, $o, $argv)
}
$M = [Reflection.BindingFlags]::InvokeMethod
$G = [Reflection.BindingFlags]::GetProperty
$paths = @(Get-Content -LiteralPath $List -Encoding UTF8)
$pid0 = $before[0]
for ($i = $Start; $i -lt $paths.Count; $i++) {
    $p = ([string]$paths[$i]).Replace([char]47, [char]92)
    $rec = [ordered]@{ i = $i; path = $p }
    if (-not (Get-Process -Id $pid0 -ErrorAction SilentlyContinue)) {
        $rec.state = "labviewGone"
        ($rec | ConvertTo-Json -Compress) | Add-Content -LiteralPath $Out -Encoding UTF8
        exit 3
    }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $vi = Invoke-Com $lv "GetVIReference" $M @($p, "", $false, 0)
        $rec.state = [int](Invoke-Com $vi "ExecState" $G @())
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($vi)
    } catch {
        $rec.state = -1
        $rec.error = $_.Exception.Message
        # an RPC failure IS LabVIEW going away, even while its process still exits: the check of
        # the process alone came a few files late (2026-12-15: a crash on file 249 was charged to
        # file 254, an unedited copy)
        $m = $rec.error
        if ($m -match "0x800706BE|0x800706BA|remote procedure call|RPC server" -or
            -not (Get-Process -Id $pid0 -ErrorAction SilentlyContinue)) { $rec.labviewGone = $true }
    }
    $rec.ms = $sw.ElapsedMilliseconds
    ($rec | ConvertTo-Json -Compress) | Add-Content -LiteralPath $Out -Encoding UTF8
    if ($rec.labviewGone) { exit 3 }
}
exit 0
