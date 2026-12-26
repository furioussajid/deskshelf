@echo off
rem Stops DeskShelf and removes the program and its startup shortcut. Your launcher folders and settings stay.
setlocal
set "DEST=%USERPROFILE%\AppLauncher\_app"
if exist "%ProgramFiles%\DeskShelf\DeskShelfSensor.exe" (
  echo The CPU temperature helper is still installed. Run disable-cpu-temp.cmd in "%DEST%" first.
  pause
  exit /b 1
)
taskkill /im DeskShelf.exe /f >nul 2>&1
ping -n 2 127.0.0.1 >nul
powershell -NoProfile -Command "Remove-Item ([Environment]::GetFolderPath('Startup')+'\DeskShelf.lnk') -ErrorAction SilentlyContinue"
del "%DEST%\DeskShelf.exe" "%DEST%\enable-cpu-temp.cmd" "%DEST%\disable-cpu-temp.cmd" "%DEST%\restore-startup.ps1" >nul 2>&1
rmdir /s /q "%DEST%\sensor" >nul 2>&1
echo DeskShelf is removed. Your shortcuts are still in "%USERPROFILE%\AppLauncher"; delete that folder if you no longer want it.
pause
