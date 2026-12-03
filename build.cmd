@echo off
rem Builds CutefishSetup.exe with the C# compiler that ships with Windows (.NET Framework 4.x, WPF).
setlocal EnableDelayedExpansion
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
rem Boot menu theme files, embedded as grub-theme.<name>
set THEME=
for %%f in (src\linux\grub-theme\*) do set THEME=!THEME! /resource:%%f,grub-theme.%%~nxf
"%FW%\csc.exe" /nologo /codepage:65001 /nowarn:0649,0414 /target:winexe /optimize+ /platform:anycpu ^
  /out:CutefishSetup.exe ^
  /win32manifest:src\app.manifest /win32icon:src\app.ico ^
  /r:"%FW%\WPF\PresentationFramework.dll" /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\WindowsBase.dll" ^
  /r:System.Xaml.dll /r:System.Core.dll ^
  /resource:src\MainWindow.xaml,MainWindow.xaml /resource:src\app.ico,app.ico ^
  /resource:src\linux\install.sh,install.sh ^
  /resource:src\linux\hook.sh,hook.sh !THEME! ^
  src\Core.cs src\Ui.cs
if errorlevel 1 (echo BUILD FAILED & exit /b 1)
echo Built %CD%\CutefishSetup.exe
