@echo off
REM VoxClick for Windows - one-click launcher.
REM Loads .env if present (for 9router / OpenAI-compatible / API keys) and starts VoxClick.
setlocal EnableDelayedExpansion

set "ROOT=%~dp0"
set "DOTNET=C:\Users\XALTA\.dotnet\dotnet.exe"
set "DOTNET_ROOT=C:\Users\XALTA\.dotnet"
set "FREEFALL_PYTHON=C:\Users\XALTA\AppData\Local\Python\bin\python.exe"
set "FREEFALL_HOME=%ROOT%."
set "FREEFALL_ENGINE=%ROOT%clients\target\release\freefall-windows.exe"
set "PATH=%DOTNET_ROOT%;%PATH%"

if exist "%ROOT%.env" (
  for /f "usebackq tokens=1,* delims==" %%A in ("%ROOT%.env") do (
    set "KEY=%%A"
    if not "!KEY!"=="" if not "!KEY:~0,1!"=="#" (
      set "%%A=%%B"
    )
  )
)

set "GUI_DLL=%ROOT%clients\windows-gui\bin\Release\net9.0-windows10.0.22621.0\Freefall.dll"
set "GUI_EXE=%ROOT%clients\windows-gui\bin\Release\net9.0-windows10.0.22621.0\Freefall.exe"

if not exist "%GUI_DLL%" (
  echo GUI build not found. Build it first:
  echo   cd clients\windows-gui ^&^& dotnet build Freefall.Windows.csproj -c Release -r win-x64
  exit /b 1
)

echo Starting VoxClick for Windows...
echo   Ctrl+Shift+Space: open command box
echo   Hold Ctrl+Space:  talk
echo.

if exist "%DOTNET%" (
  start "" "%DOTNET%" "%GUI_DLL%"
) else (
  start "" "%GUI_EXE%"
)
endlocal
