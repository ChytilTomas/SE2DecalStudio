@echo off
rem Double-click to start Space Engineers 2 (Steam) with SE2 Decal Studio from this folder.
rem A plugin is unsigned code with full access to your PC: only run it if you trust the source.
rem   launch.cmd -Check    only shows what would be started
if not exist "%~dp0launch.ps1" (
    echo Please extract the whole ZIP into a folder first, then start launch.cmd there.
    pause
    exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0launch.ps1" %*
if errorlevel 1 (
    pause
    exit /b 1
)
