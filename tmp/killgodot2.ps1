Write-Output "--- before ---"
Get-CimInstance Win32_Process -Filter "Name like 'Godot%'" | ForEach-Object { Write-Output ("{0} {1} PPID={2}" -f $_.ProcessId, $_.Name, $_.ParentProcessId) }
Stop-Process -Name 'Godot_v4.7.2-stable_mono_win64' -Force -ErrorAction SilentlyContinue
Stop-Process -Name 'Godot_v4.7.2-stable_mono_win64_console' -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 3
Write-Output "--- after ---"
$left = @(Get-CimInstance Win32_Process -Filter "Name like 'Godot%'")
Write-Output ("remaining=" + $left.Count)
$left | ForEach-Object { Write-Output ("{0} {1} PPID={2}" -f $_.ProcessId, $_.Name, $_.ParentProcessId) }
Write-Output "--- cpu load ---"
(Get-CimInstance Win32_Processor | Select-Object -First 1).LoadPercentage
