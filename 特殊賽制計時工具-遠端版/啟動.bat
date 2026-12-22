@echo off
setlocal
title XhTiming
cd /d "%~dp0"

if not exist "bin\XhTiming.exe" goto NOEXE

echo ================================================
echo   XhTiming - Orienteering Timing
echo   Config: %~dp0race.ini
echo ================================================
echo.

bin\XhTiming.exe %*
if "%errorlevel%"=="99" exit /b 0

echo.
echo [Program exited]
pause
exit /b 0

:NOEXE
echo.
echo [ERROR] bin\XhTiming.exe not found.
echo Please run build.bat first.
echo.
pause
exit /b 1