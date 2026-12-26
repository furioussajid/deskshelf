@echo off
rem Installs the CPU temperature helper (Intel only). Needs the PawnIO driver and one admin prompt.
if not exist "%ProgramFiles%\PawnIO\PawnIOLib.dll" (
  echo Install the PawnIO driver first: https://pawnio.eu
  pause
  exit /b 1
)
echo Please click Yes on the Windows prompt...
set "D=%~dp0sensor"
if exist "%D%\install.log" del "%D%\install.log"
powershell -NoProfile -Command "Start-Process powershell -Verb RunAs -WindowStyle Hidden -Wait -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File \"' + $env:D + '\install.ps1\" -Src \"' + $env:D + '\"')"
if exist "%D%\install.log" (type "%D%\install.log") else (echo Not installed: the Windows prompt was not accepted.)
pause
