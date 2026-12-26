# Run elevated. Installs the DeskShelf CPU temperature helper as a logon task and checks that it reads plausible values.
param([string]$Src)
$log = Join-Path $Src 'install.log'; $ErrorActionPreference = 'Stop'
try {
  $dst = "$env:ProgramFiles\DeskShelf"; New-Item -ItemType Directory -Force $dst | Out-Null
  Get-Process DeskShelfSensor -EA SilentlyContinue | Stop-Process -Force; Start-Sleep -m 500
  foreach ($f in 'DeskShelfSensor.exe','IntelMSR.bin') { Copy-Item (Join-Path $Src $f) $dst -Force }
  $u = "$env:USERDOMAIN\$env:USERNAME"
  $a = New-ScheduledTaskAction -Execute "$dst\DeskShelfSensor.exe"
  $t = New-ScheduledTaskTrigger -AtLogOn -User $u
  $p = New-ScheduledTaskPrincipal -UserId $u -RunLevel Highest -LogonType Interactive
  $s = New-ScheduledTaskSettingsSet -ExecutionTimeLimit 0 -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -RestartCount 5 -RestartInterval (New-TimeSpan -Minutes 1)
  Register-ScheduledTask -TaskName 'DeskShelf Sensors' -Action $a -Trigger $t -Principal $p -Settings $s -Force | Out-Null
  Start-ScheduledTask 'DeskShelf Sensors'; Start-Sleep 4
  $m = [IO.MemoryMappedFiles.MemoryMappedFile]::OpenExisting('Local\DeskShelfSensor', 'Read'); $v = $m.CreateViewAccessor(0, 16, 'Read')
  $r = foreach ($i in 1..3) { $v.ReadDouble(8); Start-Sleep 1 }
  "helper: $($r -join ', ') C" | Out-File $log
  if (($r | Where-Object { $_ -gt 10 -and $_ -lt 110 }).Count -eq 3) {
    'OK' | Out-File $log -Append
  } else { 'FAILED: implausible reading. Is this an Intel CPU?' | Out-File $log -Append }
} catch { "FAILED: $_" | Out-File $log -Append }
