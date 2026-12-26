# Run elevated. Removes the CPU temperature helper and its logon task.
Unregister-ScheduledTask -TaskName 'DeskShelf Sensors' -Confirm:$false -ErrorAction SilentlyContinue
Get-Process DeskShelfSensor -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 1
Remove-Item "$env:ProgramFiles\DeskShelf\DeskShelfSensor.exe", "$env:ProgramFiles\DeskShelf\IntelMSR.bin" -Force -ErrorAction SilentlyContinue
Remove-Item "$env:ProgramFiles\DeskShelf" -ErrorAction SilentlyContinue
