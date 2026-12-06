$path = Join-Path $env:APPDATA 'Godot\app_userdata\SpaceCorporation\logs\godot.log'
try {
  $fs = [System.IO.File]::Open($path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Write, [System.IO.FileShare]::ReadWrite)
  $fs.SetLength(0)
  $fs.Close()
  Write-Output "truncated OK"
} catch {
  Write-Output ("truncate failed: " + $_.Exception.Message)
}
$d = Join-Path $env:APPDATA 'Godot\app_userdata\SpaceCorporation\logs'
Get-ChildItem $d -Force | ForEach-Object { Write-Output ("file: " + $_.Name + " len=" + $_.Length) }
$free = (Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='C:'").FreeSpace
Write-Output ("C free bytes: " + $free)
