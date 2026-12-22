@echo off
REM VoxClick for Windows - one-click launcher.
REM Starts the VoxClick GUI (WinUI 3) through its own .exe so Windows finds
REM the app resources. The GUI starts the Python brain and the Rust engine.
setlocal EnableDelayedExpansion

set "ROOT=%~dp0"
if "%ROOT:~-1%"=="\" set "ROOT=%ROOT:~0,-1%"
set "VOXCLICK_HOME=%ROOT%"

REM Load .env if present (API keys and other settings).
if exist "%ROOT%\.env" (
  for /f "usebackq tokens=1,* delims==" %%A in ("%ROOT%\.env") do (
    set "KEY=%%A"
    if not "!KEY!"=="" if not "!KEY:~0,1!"=="#" set "%%A=%%B"
  )
)

REM .NET 9 runtime: use the per-user install when the system one is older.
if exist "%USERPROFILE%\.dotnet\dotnet.exe" (
  set "DOTNET_ROOT=%USERPROFILE%\.dotnet"
  set "PATH=%USERPROFILE%\.dotnet;%PATH%"
)

REM Engine binary (screen capture, input, safety gate).
if exist "%ROOT%\clients\target\release\voxclick-windows.exe" (
  set "VOXCLICK_ENGINE=%ROOT%\clients\target\release\voxclick-windows.exe"
) else if exist "%ROOT%\clients\target\debug\voxclick-windows.exe" (
  set "VOXCLICK_ENGINE=%ROOT%\clients\target\debug\voxclick-windows.exe"
)

REM Pick a Python 3.11+ that can import the brain, unless VOXCLICK_PYTHON is set.
if not defined VOXCLICK_PYTHON (
  if exist "%ROOT%\..\brain\python\python.exe" set "VOXCLICK_PYTHON=%ROOT%\..\brain\python\python.exe"
)
if not defined VOXCLICK_PYTHON (
  for %%P in (python.exe python3.exe) do (
    if not defined VOXCLICK_PYTHON (
      for /f "delims=" %%F in ('where %%P 2^>nul') do (
        if not defined VOXCLICK_PYTHON (
          "%%F" -c "import sys; sys.exit(0 if sys.version_info >= (3, 11) else 1)" >nul 2>nul
          if not errorlevel 1 (
            set "PYTHONPATH=%ROOT%\src"
            "%%F" -c "import voxclick.server" >nul 2>nul
            if not errorlevel 1 set "VOXCLICK_PYTHON=%%F"
          )
        )
      )
    )
  )
)
if defined VOXCLICK_PYTHON (
  echo Using Python: %VOXCLICK_PYTHON%
) else (
  echo No Python with the VoxClick brain was found.
  echo Install Python 3.11 or newer and run: python -m pip install -e "%ROOT%"
)

REM Find the built GUI. The apphost .exe must be used, not "dotnet VoxClick.dll".
set "GUI_DIR="
for %%D in (
  "%ROOT%\clients\windows-gui\bin\Release\net9.0-windows10.0.22621.0\win-x64"
  "%ROOT%\clients\windows-gui\bin\x64\Release\net9.0-windows10.0.22621.0\win-x64"
  "%ROOT%\clients\windows-gui\bin\Release\net9.0-windows10.0.22621.0"
  "%ROOT%\clients\windows-gui\bin\x64\Release\net9.0-windows10.0.22621.0"
  "%ROOT%\clients\windows-gui\bin\publish"
) do (
  if not defined GUI_DIR if exist "%%~D\VoxClick.exe" set "GUI_DIR=%%~D"
)

if not defined GUI_DIR (
  echo VoxClick GUI not found. Build it first:
  echo   cd clients\windows-gui
  echo   dotnet build VoxClick.Windows.csproj -c Release -r win-x64
  pause
  exit /b 1
)

echo Starting VoxClick for Windows...
echo   Ctrl+Shift+Space: open command box
echo   Hold Ctrl+Space:  talk
echo.
start "" /D "%GUI_DIR%" "%GUI_DIR%\VoxClick.exe"
endlocal
