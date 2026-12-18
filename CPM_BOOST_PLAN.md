# VoxClick — High-CPM Execution Plan

## Goal
Double to triple real-world **actions/clicks per minute (CPM)** and cut perceived reaction time in **VoxClick** using adaptive timing, batched action planning, and native Windows input—with 100% original VoxClick architecture.

---

## Execution Steps

### 1. Adaptive Screen-Change Wait (Instant ~2x CPM)
- **Current:** Fixed settle wait after each step in the vision loop.
- **Change:** Capture a fast thumbnail hash right before and after each action; poll every `80ms` and proceed the moment the screen visibly changes (with a `1200ms` max cap).
- **Result:** Cuts wasted wait time between steps by 50–70%.

### 2. Multi-Action Batching per AI Call
- **Current:** 1 AI request executes 1 action (`CLICK`, `TYPE`, or `KEY`).
- **Change:** Allow the planner to return a short ordered queue of 2–4 deterministic steps (e.g., *click input → paste text → press Enter*) inside a single JSON response.
- **Result:** Executes multi-step sequences in 1 network round-trip (~3x faster CPM).

### 3. Pre-Captured JPEG Buffer & Native Input
- Reuse the `ImageCodecInfo` JPEG encoder and fast `Bilinear` downscale path (already in `AppState.cs`).
- Route all key/text/scroll actions directly through `NativeInput` (`SendInput`) with zero shell spawning.

### 4. Local Telemetry & Verification
- Record per-step `t_capture`, `t_model`, `t_dispatch`, and `t_settle` via `LatencyTrace.cs`.
- Verify with `dotnet build Freefall.Windows.csproj -c Release -r win-x64 --no-restore` (`0 Error(s)`).

---

## Git Commit Guidelines
- Keep all docs, code comments, and commit messages written strictly for **VoxClick** (no references to external repos or comparisons).
