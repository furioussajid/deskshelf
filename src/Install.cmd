@echo off
rem Copies DeskShelf to %USERPROFILE%\AppLauncher\_app, starts it with Windows and opens it. No admin rights needed.
rem DESKSHELF_ROOT installs a test copy elsewhere, without the startup shortcut.
setlocal
set "ROOT=%USERPROFILE%"
if defined DESKSHELF_ROOT set "ROOT=%DESKSHELF_ROOT%"
set "DEST=%ROOT%\AppLauncher\_app"
if not exist "%~dp0files\DeskShelf.exe" (
  echo Extract the whole zip first, then run Install.cmd from the extracted folder.
  pause
  exit /b 1
)
if not defined DESKSHELF_ROOT taskkill /im DeskShelf.exe /f >nul 2>&1
if not defined DESKSHELF_ROOT ping -n 2 127.0.0.1 >nul
xcopy "%~dp0files" "%DEST%" /e /i /y /q >nul
if errorlevel 1 (
  echo Copying to "%DEST%" failed.
  pause
  exit /b 1
)
if defined DESKSHELF_ROOT exit /b 0
powershell -NoProfile -Command "$s=(New-Object -ComObject WScript.Shell).CreateShortcut([Environment]::GetFolderPath('Startup')+'\DeskShelf.lnk'); $s.TargetPath=$env:DEST+'\DeskShelf.exe'; $s.WorkingDirectory=$env:DEST; $s.Save()"
start "" "%DEST%\DeskShelf.exe"
echo DeskShelf is installed and running. Open it with Ctrl+Alt+Space.
pause
