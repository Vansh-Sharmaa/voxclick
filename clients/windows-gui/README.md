# VoxClick for Windows - GUI Application

The Windows GUI client: a native WinUI 3 / Windows App SDK application with system tray, popover command box, onboarding, settings, and overlay companion — matching the macOS app experience.

```
VoxClick.exe [--doctor] [--self-test <dir>]
```

The app runs in the system tray. Click the tray icon or press **Ctrl+Shift+Space** to open the command box. Hold **Ctrl+Space** to talk.

## Diagnostics

Run `VoxClick.exe --doctor` from PowerShell or Command Prompt for a JSON report of the detected model configuration, Python runtime, local brain control endpoint, and Windows engine binary. The report is written to the console when one is available, or to `%LOCALAPPDATA%\VoxClick\doctor.json` when launched without a console. The command exits with status 1 when the selected model configuration is unusable or a required runtime binary cannot be found. It does not print API key values.

## Architecture

- **WinUI 3 / Windows App SDK 1.7** — Native Windows UI, no Electron
- **System tray** — Hidden window with `Shell_NotifyIcon` for tray icon
- **Mica backdrop** — Modern Windows 11 materials
- **Overlay window** — Transparent, click-through, topmost window for buddy companion and drawings
- **Python brain** — Launches `python -m voxclick.cli serve` as a child process, communicates over loopback WebSocket
- **Credential Manager** — Stores API keys securely in Windows Credential Manager
- **Single instance** — Global mutex ensures only one instance runs

## Project Structure

```
clients/windows-gui/
├── VoxClick.Windows.csproj      # MSBuild project (WinUI 3)
├── app.manifest                 # DPI awareness, Windows 10/11 compatibility
├── build-gui.ps1                # Build script
├── src/
│   ├── Program.cs               # Entry point, single instance, DI setup, startup log
│   ├── App.xaml/.cs             # Application class, resources, theme
│   ├── AppState.cs              # Central state (settings, runtime, bindings)
│   ├── AppPaths.cs              # One writable data directory, with a fallback
│   ├── SettingsManager.cs       # Registry settings, file fallback
│   ├── BrainLaunch.cs           # Brain URL, provider info, key accounts, vendor:model
│   ├── BrainRuntime.cs          # Which Python runs the brain (bundled, named, PATH)
│   ├── BrainProcessManager.cs   # Start the brain, wait for it, report what it printed
│   ├── EngineProcessManager.cs  # Start `voxclick-windows.exe --serve`, read engine.json
│   ├── EngineClient.cs          # Newline-delimited JSON to the engine, events back
│   ├── ClientStateProbe.cs      # Frontmost app and focus for the engine's `state` lines
│   ├── Disclosure.cs            # Data sharing disclosure text
│   ├── CredentialManager.cs     # Windows Credential Manager (DPAPI)
│   ├── MemoryStore.cs           # Per-app notes memory (JSON file)
│   ├── SystemTrayManager.cs     # Tray icon, context menu, hotkeys
│   ├── OverlayManager.cs        # Transparent overlay for buddy/drawings
│   ├── OnboardingManager.cs     # Onboarding flow coordinator
│   ├── CommandBoxWindow.cs      # Popover-style command input
│   ├── ConfirmWindow.cs         # Confirmation prompts from the engine
│   ├── SettingsWindow.cs        # Tabbed settings (7 tabs)
│   ├── OnboardingWindow.cs      # 7-step onboarding flow
│   ├── VoiceAudio.cs            # Microphone capture and playback
│   ├── Speech.cs                # System speech synthesis
│   └── WinUICompat.cs           # Window sizing/visibility helpers
```

The GUI is presentation only. Everything safety-critical (screen capture, input
injection, UI Automation, the stop and confirmation rules) lives in the Rust
engine, `voxclick-windows.exe --serve`, which the GUI starts and talks to.

## Features

### System Tray
- Monochrome tray mark that inverts for light/dark taskbars and reflects idle/active/error states
- Tooltip shows what's being shared and to whom
- Left-click: open command box
- Right-click: context menu (Open, Settings, Quit)

### Command Box (Popover)
- Text input with Enter to send
- Mode selector: Dry-run / Background / Drive / Guide
- Buddy status indicator (idle/listening/thinking/working/waiting/error/done)
- Recent tasks list
- Status bar: connection state + what's being shared

### Settings (7 Tabs)
1. **General** — Launch at login, daily updates, buddy visibility, speed, drawings
2. **Models** — Provider picker (OpenRouter, OpenAI, Anthropic, Gemini, DeepSeek, Vercel, Ollama, LM Studio, vLLM, ChatGPT, Demo), model selector, API key status
3. **Voice** — Local/cloud STT, language, TTS on/off, voice selection, rate, local model downloads
4. **Safety** — Confirmations on/off, countdown, Drive mode consent, pointer tolerance
5. **Privacy** — Full screen vs Private mode (single app), per-app notes, disclosure review
6. **Shortcuts** — Talk (hold), Open command box, Extra stop key, conflict warnings
7. **Advanced** — Brain URL, Pointer lane (Dexter), Live model provider, reset settings

### Onboarding (7 Steps)
1. **Welcome** — What VoxClick does
2. **Permissions** — Screen capture, microphone, input injection (auto on Windows)
3. **Models** — Pick provider/model, paste API key, or choose Demo/ChatGPT/Local
4. **Voice** — Local/cloud STT, language, speak replies
5. **Shortcuts** — Show defaults, allow changes
6. **Disclosure** — What data goes where, accept to continue
7. **Done** — Quick start examples

### Overlay Companion
- Transparent, click-through, topmost window covering all monitors
- Buddy follows cursor or stays at target location
- State colors: gray (idle), orange (listening), blue (thinking), green (working), yellow (waiting), red (error)
- Guide mode drawings: lines, circles, arrows, highlights, clear

### Brain Integration
- Auto-starts `python -m voxclick.cli serve` on `ws://127.0.0.1:8765/v1/session`
- Picks the Python in this order: `VOXCLICK_PYTHON`, the one the MSI ships
  (`..\brain\python\python.exe`), then the first Python on PATH that can
  actually import the brain. A Python that cannot is skipped, not started.
- A source run finds the checkout by walking up for `src/voxclick`, or from
  `VOXCLICK_HOME`; a bundled Python needs neither.
- Reads API keys from Windows Credential Manager (`VoxClick/<KEY_NAME>`)
- Passes keys as environment variables to brain process only
- If the brain dies or never listens, the message says why and its last output
  goes to `%LOCALAPPDATA%\VoxClick\startup-error.log`
- Restarts brain on model/key changes
- Session protocol matches macOS app

## Building

```powershell
# Prerequisites: .NET 9 SDK, Windows 10 19045+ / Windows 11
pwsh clients/windows-gui/build-gui.ps1 -Configuration Release
```

Output: `clients/windows-gui/bin/Release/net9.0-windows10.0.22621.0/win-x64/VoxClick.exe`

## Packaging (MSI)

The MSI includes both CLI and GUI apps plus the bundled brain:

```powershell
pwsh clients/windows/packaging/build-msi.ps1 -PythonUrl <standalone-python-url> -PythonSha256 <sha256>
```

Output: `clients/windows/packaging/out/VoxClick-0.2.0-x64.msi`

Installs to `Program Files\VoxClick\`:
- `bin\voxclick-windows.exe` (CLI, on PATH)
- `gui\VoxClick.exe` (GUI, Start Menu shortcut)
- `brain\python\` (standalone CPython + brain)
- `voxclick-brain.cmd` (starts brain server)

## Development

```bash
# Run from source (requires .NET 9 SDK)
cd clients/windows-gui
dotnet run --project VoxClick.Windows.csproj
```

From a build output folder, point the app at a source checkout and an engine
binary when they are not where it looks by default:

```bat
set VOXCLICK_HOME=D:\voxclick\voxclick
set VOXCLICK_ENGINE=D:\voxclick\voxclick\clients\target\release\voxclick-windows.exe
```

## Differences from macOS App

| Feature | macOS (Swift/SwiftUI) | Windows (WinUI 3) |
|---------|----------------------|-------------------|
| Tray icon | `NSStatusItem` | `Shell_NotifyIcon` (Win32) |
| Popover | `NSPopover` | Custom `Window` (Mica) |
| Overlay | `NSWindow` (overlay) | Transparent `Window` (WS_EX_LAYERED) |
| Shortcuts | Carbon hotkeys | `RegisterHotKey` (Win32) |
| Keychain | macOS Keychain | Windows Credential Manager (DPAPI) |
| Settings | `UserDefaults` | Registry (`HKCU\Software\VoxClick`) |
| Brain launch | `.venv` Python | Standalone CPython in MSI / `python` in PATH |
| Build | `swift build` + `bundle.sh` | `dotnet build` + WiX MSI |

## What Works / What's TODO

✅ Working:
- System tray with status icon, tooltip, context menu and global hotkeys
- Command box with input, mode selector, buddy, recent tasks
- Full settings (7 tabs, all bindings)
- Onboarding flow (7 steps)
- Overlay companion with state colors and drawings
- Brain auto-launch with credential keys
- Engine session (`voxclick-windows.exe --serve`): capture, input, UI
  Automation, confirmations, stop and takeover live there
- Single instance enforcement
- DPI-aware, per-monitor

🔄 In Progress / TODO:
- `--self-test` (the flag is parsed, the run is not implemented on Windows yet)
- Local speech model downloads (ONNX Runtime)
- MSI build validation on a real Windows machine
- Code signing

## Testing

```powershell
dotnet test clients/windows-gui/VoxClick.Windows.Tests.csproj -c Release
```