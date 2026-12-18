# VoxClick — Real-Time Zero-Pause Execution Plan

## Goal
Execute actions **while the user is still speaking** (no waiting for a 5-second timer or end-of-sentence pause), so *"open Brave and search..."* starts opening Brave the moment *"open Brave"* is spoken.

---

## Architecture: Streaming Audio + Incremental Clause Execution

```mermaid
flowchart LR
    M["Live Mic PCM (250ms chunks)"] --> S["Streaming STT / Gemini Live WebSocket"]
    S --> C{"Complete Clause Detected?"}
    C -->|"open Brave..."| E["Execute Immediately (Async)"]
    C -->|"Partial / Still Speaking"| S
    E --> N["Next Clause ('and search...')"]
```

### 1. Continuous 250ms PCM Audio Chunks (No 5s Recording Buffer)
- **Replace** `mciSendString` 5-second file recording with `waveInOpen` / `AudioGraph` streaming 16kHz PCM chunks every **250ms** in memory.
- **Benefit:** Zero disk I/O and zero waiting for a fixed timer.

### 2. Streaming Transcription + Clause Boundary Detection
- Stream audio chunks over **Gemini Live WebSocket** (or local `whisper.cpp` / `System.Speech` continuous recognition `SpeechRecognized` events).
- As partial/final clauses arrive (split on `"and"`, `"then"`, or a short 350ms micro-pause):
  - **Clause 1** (*"open Brave"*) dispatches **immediately** while the user is still saying **Clause 2** (*"and play ASAP Rocky"*).
  - **Clause 2** queues behind Clause 1 and executes as soon as Clause 1's window/app is ready.

### 3. Voice Activity Detection (VAD) End-of-Turn
- Track RMS audio energy on each 250ms chunk.
- Automatically stop the active turn after **600ms of silence** (instead of waiting 5 seconds), so short commands fire in <1 second.

### 4. Instant Barge-In
- If the user speaks a new command while an action is running, cancel the remaining queue via `CancellationTokenSource` and execute the new intent.
