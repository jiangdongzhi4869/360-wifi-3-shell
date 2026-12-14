@echo off
setlocal
cd /d "%~dp0"

set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
set CSC64=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe

if not exist "%CSC%" (
  echo [ERROR] .NET Framework 4.x csc.exe not found: %CSC%
  exit /b 1
)
if not exist "%CSC64%" (
  echo [ERROR] .NET Framework 4.x x64 csc.exe not found: %CSC64%
  exit /b 1
)

echo [1/3] Build x86 shell...
"%CSC%" -nologo -target:winexe -platform:x86 -optimize+ -r:System.ServiceProcess.dll -win32icon:360WiFi3Shell.ico -out:360WiFi3Shell.exe -win32manifest:app.manifest Program.cs AssemblyInfo.cs
if errorlevel 1 exit /b 1

echo [2/3] Build x64 ICS helper...
"%CSC64%" -nologo -target:exe -platform:x64 -optimize+ -r:System.ServiceProcess.dll -out:IcsHelper64.exe IcsHelper64.cs
if errorlevel 1 exit /b 1

echo [3/3] Copy app.config...
copy /Y app.config 360WiFi3Shell.exe.config >nul

echo.
echo Build OK: 360WiFi3Shell.exe + IcsHelper64.exe
echo Copy runtime files (see runtime\README.md) next to the exe.
endlocal
