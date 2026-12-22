@echo off
setlocal
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\connect-opencode-free.ps1"
echo.
echo If VoxClick is already open, the setting was applied live when possible.
echo Otherwise restart VoxClick and OpenCode (Free) will be selected.
pause
