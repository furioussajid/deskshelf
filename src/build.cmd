@echo off
rem Builds DeskShelf.exe and the CPU temperature helper into ..\dist with the C# compiler that ships with Windows.
setlocal
set "F=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set "OUT=%~dp0..\dist\DeskShelf"
if not exist "%OUT%\files\sensor" mkdir "%OUT%\files\sensor"
"%F%\csc.exe" /nologo /codepage:65001 /target:winexe /optimize /win32icon:"%~dp0deskshelf.ico" /out:"%OUT%\files\DeskShelf.exe" /r:"%F%\WPF\PresentationFramework.dll" /r:"%F%\WPF\PresentationCore.dll" /r:"%F%\WPF\WindowsBase.dll" /r:"%F%\System.Xaml.dll" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.CSharp.dll /r:System.Core.dll "%~dp0DeskShelf.cs" || exit /b 1
"%F%\csc.exe" /nologo /codepage:65001 /target:winexe /optimize /out:"%OUT%\files\sensor\DeskShelfSensor.exe" /r:System.Core.dll "%~dp0sensor\DeskShelfSensor.cs" || exit /b 1
copy /y "%~dp0sensor\IntelMSR.bin" "%OUT%\files\sensor" >nul || exit /b 1
copy /y "%~dp0sensor\IntelMSR-LICENSE.txt" "%OUT%\files\sensor" >nul || exit /b 1
copy /y "%~dp0sensor\install.ps1" "%OUT%\files\sensor" >nul || exit /b 1
copy /y "%~dp0sensor\uninstall.ps1" "%OUT%\files\sensor" >nul || exit /b 1
copy /y "%~dp0enable-cpu-temp.cmd" "%OUT%\files" >nul || exit /b 1
copy /y "%~dp0disable-cpu-temp.cmd" "%OUT%\files" >nul || exit /b 1
copy /y "%~dp0restore-startup.ps1" "%OUT%\files" >nul || exit /b 1
copy /y "%~dp0Install.cmd" "%OUT%" >nul || exit /b 1
copy /y "%~dp0Uninstall.cmd" "%OUT%" >nul || exit /b 1
copy /y "%~dp0..\LICENSE" "%OUT%" >nul || exit /b 1
echo Built: %OUT%
