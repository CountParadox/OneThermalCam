@echo off
rem Builds ThermalView.exe with the C# compiler that comes with Windows. Nothing to install.
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist out mkdir out
"%CSC%" /nologo /optimize+ /warn:4 /target:winexe /platform:anycpu /win32manifest:src\app.manifest /out:out\ThermalView.exe src\*.cs || exit /b 1
"%CSC%" /nologo /optimize+ /warn:4 /target:exe /platform:anycpu /main:ThermalView.Checks /out:out\Checks.exe src\*.cs checks\*.cs || exit /b 1
echo Built out\ThermalView.exe
