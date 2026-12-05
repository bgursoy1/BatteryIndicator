@echo off
rem Builds WirelessBattery.exe with the C# compiler that ships with Windows (.NET Framework 4.8). No installs needed.
setlocal
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set WM=%WINDIR%\System32\WinMetadata
if not exist bin mkdir bin
"%FW%\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /win32manifest:app.manifest /out:bin\WirelessBattery.exe ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll ^
  /r:"%FW%\System.Runtime.dll" /r:"%FW%\System.Runtime.WindowsRuntime.dll" /r:"%FW%\System.Runtime.InteropServices.WindowsRuntime.dll" ^
  /r:"%WM%\Windows.Foundation.winmd" /r:"%WM%\Windows.Devices.winmd" /r:"%WM%\Windows.Storage.winmd" ^
  /r:"%WM%\Windows.Gaming.winmd" /r:"%WM%\Windows.System.winmd" ^
  src\*.cs
if errorlevel 1 exit /b 1
echo Built bin\WirelessBattery.exe
