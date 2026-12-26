# Relaunches enabled startup apps that are not running (e.g. after a cancelled shutdown closed them).
# Respects Task Manager's enabled/disabled startup state. Skips Edge auto-launch.
$ErrorActionPreference = 'SilentlyContinue'
function Enabled($approvedKey, $name) {
  $v = (Get-ItemProperty $approvedKey -Name $name -EA 0).$name
  return -not ($v -is [byte[]] -and ($v[0] % 2) -eq 1)
}
function Split-Cmd($cmd) {
  $cmd = [Environment]::ExpandEnvironmentVariables($cmd.Trim())
  if ($cmd -match '^"([^"]+)"\s*(.*)$') { return @($Matches[1], $Matches[2]) }
  if ($cmd -match '^(.+?\.exe)\s*(.*)$') { return @($Matches[1], $Matches[2]) }
  return @($cmd, '')
}
$running = @(Get-Process | % { try { $_.Path } catch {} } | ? { $_ })
$start = New-Object System.Collections.Generic.List[object]

foreach ($hive in 'HKCU', 'HKLM') {
  $run = "${hive}:\Software\Microsoft\Windows\CurrentVersion\Run"
  $appr = "${hive}:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"
  $p = Get-ItemProperty $run
  if (-not $p) { continue }
  foreach ($prop in $p.PSObject.Properties) {
    if ($prop.Name -like 'PS*' -or -not $prop.Value -or $prop.Name -like 'MicrosoftEdgeAutoLaunch*') { continue }
    if (-not (Enabled $appr $prop.Name)) { continue }
    $start.Add((Split-Cmd $prop.Value))
  }
}
$folders = @(
  @([Environment]::GetFolderPath('Startup'), 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder'),
  @("$env:ProgramData\Microsoft\Windows\Start Menu\Programs\StartUp", 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder')
)
$ws = New-Object -ComObject WScript.Shell
foreach ($f in $folders) {
  Get-ChildItem $f[0] -File | ? { $_.Extension -in '.lnk', '.exe', '.url' } | % {
    if (-not (Enabled $f[1] $_.Name)) { return }
    $target = if ($_.Extension -eq '.lnk') { $ws.CreateShortcut($_.FullName).TargetPath } else { $_.FullName }
    $start.Add(@($_.FullName, '', $target))
  }
}
foreach ($s in $start) {
  $exe = $s[0]; $check = if ($s.Count -gt 2 -and $s[2]) { $s[2] } else { $exe }
  if ($check -like '*.exe' -and ($running -contains $check)) { continue }
  if ($check -match 'Update\.exe$' -and $s[1] -match '--processStart\s+"?([^" ]+)') { if (Get-Process ([IO.Path]::GetFileNameWithoutExtension($Matches[1]))) { continue } }
  if (-not (Test-Path $exe)) { continue }
  if ($s[1]) { Start-Process $exe -ArgumentList $s[1] } else { Start-Process $exe }
}
Get-ScheduledTask | ? { $_.State -eq 'Ready' -and $_.TaskPath -notlike '\Microsoft\*' -and ($_.Triggers | ? { $_.CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger' }) } | % {
  $exe = ($_.Actions | select -First 1).Execute
  if ($exe -and ($running -notcontains $exe)) { Start-ScheduledTask -TaskPath $_.TaskPath -TaskName $_.TaskName }
}
