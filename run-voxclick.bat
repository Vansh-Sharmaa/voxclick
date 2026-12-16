@echo off
REM VoxClick for Windows - one-click launcher.
REM Starts the Freefall GUI (WinUI 3) through its own .exe so Windows finds
REM the app resources. The GUI starts the Python brain and the Rust engine.
setlocal EnableDelayedExpansion

set "ROOT=%~dp0"
if "%ROOT:~-1%"=="\" set "ROOT=%ROOT:~0,-1%"
set "FREEFALL_HOME=%ROOT%"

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
if exist "%ROOT%\clients\target\release\freefall-windows.exe" (
  set "FREEFALL_ENGINE=%ROOT%\clients\target\release\freefall-windows.exe"
) else if exist "%ROOT%\clients\target\debug\freefall-windows.exe" (
  set "FREEFALL_ENGINE=%ROOT%\clients\target\debug\freefall-windows.exe"
)

REM Pick a Python 3.11+ that can import the brain, unless FREEFALL_PYTHON is set.
if not defined FREEFALL_PYTHON (
  if exist "%ROOT%\..\brain\python\python.exe" set "FREEFALL_PYTHON=%ROOT%\..\brain\python\python.exe"
)
if not defined FREEFALL_PYTHON (
  for %%P in (python.exe python3.exe) do (
    if not defined FREEFALL_PYTHON (
      for /f "delims=" %%F in ('where %%P 2^>nul') do (
        if not defined FREEFALL_PYTHON (
          "%%F" -c "import sys; sys.exit(0 if sys.version_info >= (3, 11) else 1)" >nul 2>nul
          if not errorlevel 1 (
            set "PYTHONPATH=%ROOT%\src"
            "%%F" -c "import freefall.server" >nul 2>nul
            if not errorlevel 1 set "FREEFALL_PYTHON=%%F"
          )
        )
      )
    )
  )
)
if defined FREEFALL_PYTHON (
  echo Using Python: %FREEFALL_PYTHON%
) else (
  echo No Python with the freefall brain was found.
  echo Install Python 3.11 or newer and run: python -m pip install -e "%ROOT%"
)

REM Find the built GUI. The apphost .exe must be used, not "dotnet Freefall.dll".
set "GUI_DIR="
for %%D in (
  "%ROOT%\clients\windows-gui\bin\Release\net9.0-windows10.0.22621.0\win-x64"
  "%ROOT%\clients\windows-gui\bin\Release\net9.0-windows10.0.22621.0"
  "%ROOT%\clients\windows-gui\bin\publish"
) do (
  if not defined GUI_DIR if exist "%%~D\Freefall.exe" set "GUI_DIR=%%~D"
)

if not defined GUI_DIR (
  echo Freefall GUI not found. Build it first:
  echo   cd clients\windows-gui
  echo   dotnet build Freefall.Windows.csproj -c Release -r win-x64
  pause
  exit /b 1
)

echo Starting VoxClick for Windows...
echo   Ctrl+Shift+Space: open command box
echo   Hold Ctrl+Space:  talk
echo.
start "" /D "%GUI_DIR%" "%GUI_DIR%\Freefall.exe"
endlocal
