$procs = @(Get-CimInstance Win32_Process -Filter "Name like 'Godot%'")
Write-Output ("found=" + $procs.Count)
foreach ($p in $procs) {
  Write-Output ("kill PID=" + $p.ProcessId)
  taskkill /F /T /PID $p.ProcessId 2>&1 | Out-Null
}
Start-Sleep -Seconds 4
$left = @(Get-CimInstance Win32_Process -Filter "Name like 'Godot%'")
Write-Output ("remaining=" + $left.Count)
$left | ForEach-Object { Write-Output ("still: " + $_.ProcessId + " " + $_.Name) }
$d = Join-Path $env:APPDATA 'Godot\app_userdata\SpaceCorporation\logs'
Get-ChildItem $d -Force | ForEach-Object { Write-Output ("file: " + $_.Name + " " + $_.Length) }
Write-Output ("C free GB: {0:N2}" -f (Get-PSDrive C).Free/1GB)
