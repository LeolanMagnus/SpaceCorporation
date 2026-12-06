$procs = @(Get-CimInstance Win32_Process -Filter "Name like 'Godot%'")
Write-Output ("found=" + $procs.Count)
foreach ($p in $procs) {
  $o = Invoke-CimMethod -InputObject $p -MethodName GetOwner
  Write-Output ("PID=" + $p.ProcessId + " owner=" + $o.Domain + "\" + $o.User + " creation=" + $p.CreationDate)
}
