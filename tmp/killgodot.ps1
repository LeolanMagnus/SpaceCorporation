Get-CimInstance Win32_Process -Filter "Name like 'Godot%'" | ForEach-Object {
  Write-Output ("killing " + $_.ProcessId + " " + $_.Name)
  try { Stop-Process -Id $_.ProcessId -Force -ErrorAction Stop } catch { Write-Output ("fail: " + $_.Exception.Message) }
}
Write-Output "done"
