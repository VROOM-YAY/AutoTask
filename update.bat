@echo off
rem Rebuilds AutoTask.exe and "AutoTask Setup.exe", then updates the installed copy of AutoTask.
rem Just double-click it after changing the code.
setlocal
cd /d "%~dp0"

echo Building...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
if errorlevel 1 (
    echo.
    echo Build failed. Nothing was installed.
    pause
    exit /b 1
)

rem Remove the old hyphenated installer so only the current one is left in dist.
if exist "dist\AutoTask-Setup.exe" del /f /q "dist\AutoTask-Setup.exe"

echo.
echo Updating the installed AutoTask...
"dist\AutoTask Setup.exe" /S
if errorlevel 1 (
    echo Install failed.
    pause
    exit /b 1
)

echo.
echo Done. AutoTask is built and updated.
pause
