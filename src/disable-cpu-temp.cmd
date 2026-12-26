@echo off
rem Removes the CPU temperature helper and its scheduled task. The PawnIO driver stays.
set "D=%~dp0sensor"
echo Please click Yes on the Windows prompt...
powershell -NoProfile -Command "Start-Process powershell -Verb RunAs -WindowStyle Hidden -Wait -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File \"' + $env:D + '\uninstall.ps1\"')"
if exist "%ProgramFiles%\DeskShelf\DeskShelfSensor.exe" (echo Not removed: the Windows prompt was not accepted.) else (echo Removed.)
pause
