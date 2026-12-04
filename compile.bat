@echo off
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if exist "%CSC%" goto :have
set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
:have
if exist "%CSC%" goto :cscok
echo csc.exe not found. Need .NET Framework 4.
exit /b 1
:cscok
if exist "QRCoder.dll" goto :dllok
if exist "..\QRCoder.dll" copy /y "..\QRCoder.dll" "QRCoder.dll" >nul
:dllok
if exist "V2RayManager.ico" goto :icook
if exist "..\V2RayManager.ico" copy /y "..\V2RayManager.ico" "V2RayManager.ico" >nul
:icook
"%CSC%" /nologo /t:winexe /out:"V2RayManager.build.exe" /win32icon:V2RayManager.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:QRCoder.dll V2RayManager.cs ClashShare.cs TrafficStats.cs AccessMonitor.cs Autostart.cs RequestCounts.cs
if errorlevel 1 goto :fail
echo Compile succeeded: %~dp0V2RayManager.build.exe
echo Close V2Ray Manager and the hidden subscription process, then copy this file to ..\V2RayManager.exe
exit /b 0
:fail
echo Compile failed.
exit /b 1
