@echo off
setlocal
title XhTiming - Settings
cd /d "%~dp0"

if not exist "bin\XhTiming.exe" goto NOEXE

bin\XhTiming.exe --web %*

echo.
echo [Program exited]
pause
exit /b 0

:NOEXE
echo.
echo [ERROR] bin\XhTiming.exe not found. Run build.bat first.
echo.
pause
exit /b 1