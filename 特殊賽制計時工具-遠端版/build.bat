@echo off
setlocal

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if exist "%CSC%" goto BUILD
set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if exist "%CSC%" goto BUILD

echo [ERROR] csc.exe not found. .NET Framework 4.x is required.
pause
exit /b 1

:BUILD
if not exist bin mkdir bin
"%CSC%" /nologo /target:exe /out:bin\XhTiming.exe /r:System.dll /r:System.Core.dll src\Core.cs src\Formats.cs src\Config.cs src\Output.cs src\Demo.cs src\SelfTest.cs src\SettingsStore.cs src\WebServer.cs src\Mqtt.cs src\Program.cs
if errorlevel 1 goto FAIL

echo.
echo [BUILD OK] bin\XhTiming.exe
pause
exit /b 0

:FAIL
echo.
echo [BUILD FAILED]
pause
exit /b 1