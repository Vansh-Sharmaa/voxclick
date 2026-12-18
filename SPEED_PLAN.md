# VoxClick — Maximum Speed & Reliability Plan

## 1. Eliminate Process & Network Overhead (<15ms Local Execution)
- **Native Win32 `SendInput` for `KEY` and `TYPE`:** Replace `powershell.exe` (`SendKeys` / `Set-Clipboard`) spawns in `AppState.cs` with direct `SendInput` P/Invoke (**<1ms** vs ~400ms).
- **Persistent Warm `HttpClient`:** Reuse one static `HttpClient` warmed at startup to eliminate TLS handshake overhead (~300–500ms saved per call).
- **In-Memory App Index Cache:** Cache Start Menu `.lnk` and `Get-StartApps` once at startup for **<1ms** app launching.

## 2. Cut Vision & Voice Latency by 2x–3x
- **Single-Call Audio + 720p JPEG + UIA Grounding:** Send `audio/wav` + `1280×720` JPEG (~80 KB, down from ~3 MB PNG) + clickable UIA elements in **one** `gemini-3.1-flash-lite` request.
- **Strict JSON Schema (`responseMimeType: "application/json"`):** Eliminate regex/newline parsing failures.
- **SSE Token Streaming:** Stream `REPLY:` to `VoiceOverlayWindow` as soon as the first tokens arrive.

## 3. Smarter Screen Capture & Loop Control
- **Persistent Hidden `VoiceOverlayWindow`:** Show/hide a single pre-created overlay (0ms window creation lag) and exclude it from `CopyFromScreen` snapshots.
- **DPI-Aware Coordinate Scaling:** Scale `(rx, ry)` by `bounds.Width / imageWidth` and `bounds.Height / imageHeight` for exact clicks at 125% / 150% Windows scaling.
- **Active Window Context (`GetForegroundWindow`):** Pass `<Title> (<ProcessName>)` to Gemini so it knows the active app immediately.
- **Loop-Stuck Detection + Instant Barge-In:** Detect repeated no-op clicks and cancel active loops immediately via `CancellationTokenSource` when `Ctrl+Space` is pressed.
