# Hold one COM reference to LabVIEW for as long as this process lives.
# A LabVIEW started BY COM (LabVIEW.exe /Automation) tries to shut down when its last COM
# client disconnects, and if anything is still loaded it asks "Abort Running VIs" - a modal
# that every later COM Run then waits behind. One long-lived client keeps it from ever
# reaching that point. -ReadyFile is written once the reference is held (lv-ensure.ps1 waits
# for it before its caller may release its own).
param([int]$Minutes = 240, [string]$ReadyFile = '')
$lv = [Activator]::CreateInstance([Type]::GetTypeFromProgID('LabVIEW.Application'))
'keeper attached'
if ($ReadyFile) { Set-Content -Path $ReadyFile -Value 'attached' -Encoding ascii }
Start-Sleep -Seconds ($Minutes * 60)
