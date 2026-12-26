# Voice pipeline diagnosis

Date: 2026-12-24

Scope: the Windows push-to-talk path (C# GUI) and the Python voice loop
(`src/voxclick/audio/voice.py`). The report covers four problems:

1. The assistant does not understand commands.
2. The assistant is slow.
3. The assistant starts to listen, then stops on its own.
4. The user cannot see where a command fails.

The architecture did not change. Each change below removes one proven cause.

---

## 1. Stage-by-stage diagnosis

### Stage 1: Audio capture

**1.1 The live voice detector was less sensitive than the recorder.**

- Cause: `StreamingVoiceSession` built its VAD with default values
  (`MinThreshold=0.15`, `NoiseMargin=0.10`). The batch recorder uses
  `MinThreshold=0.07`. Quiet or distant speech did not pass the live
  threshold, so the turn ended before the words were complete.
- Evidence: `VoiceActivity.cs` defaults vs. the recorder settings; the GUI
  needed a loud "hello" to trigger.
- Fix: new `StreamingVadPolicy.Create(...)` in `VoiceActivity.cs`
  (`MinThreshold=0.07`, `NoiseMargin=0.06`, `MaxThreshold=0.35`,
  `InitialNoiseFloor=0.02`, `MinSpeechMs=120`, `MaxDurationMs=60000`). Both
  `StartAsync` paths now use it. The live path matches the recorder.

**1.2 The audio buffer held only 300 ms before speech started.**

- Cause: `OnMicChunk` kept the last 300 ms. The first syllable went missing
  when the VAD fired late, so the transcript lost the start of the command.
- Evidence: `_preSpeech` cap in `StreamingVoiceSession.OnMicChunk`.
- Fix: keep the last 12 s of audio, with a 15 s hard cap. The start of the
  command is always in the buffer.

### Stage 2: Speech recognition

**2.1 A VAD miss threw away real speech.**

- Cause: `Stop()` used `if (!_vadDetected) return;`. One missed VAD frame
  dropped an audible command, so the user saw nothing happen.
- Fix: `LocalFinalizePolicy.ShouldFinalize(waitForFinal, vadDetected,
  heardSpeech, peakLevel, bufferedBytes)` with `AudiblePeak = 0.07`. The
  turn is finalised when the VAD fired, when a partial arrived, or when the
  peak level is audible. A quiet buffer is skipped and logged as
  `local final skipped ...`.

**2.2 A second Whisper pass ran on silence.**

- Cause: after the stop, the code always transcribed again, even when the
  partial already held the full text.
- Fix: `LocalFinalizePolicy.CanReusePartialForStop(resultBytes, bufferBytes,
  textLength, silenceMs)` skips the second pass when the partial text is
  non-empty and only silence follows it. An empty partial now sets
  `_localResultBytes = 0`, so it cannot be reused by mistake.

**2.3 The end-of-turn timer restarted on every partial.**

- Cause: `OnInterim` called `MarkSpeechActivity()`. Each new partial reset
  the silence countdown, so with a fast local Whisper the session could
  stay open and feel slow.
- Fix: `OnInterim` now only sets `_heardSpeech = true`. The timer runs from
  the last audio activity, not from the last partial.

### Stage 3: Command handling

**3.1 A failed decider was silent.**

- Cause: `voice.py` `_addressed` caught the decider error and returned
  `None` with no log. A dead endpoint looked like "the assistant ignores me".
- Fix: new `trace` callback and `_stage()` in `VoiceController`. It logs
  `decide` and `decide_error` (with the exception class and the time). The
  final path logs `transcript`, `action`, `ignored`, `no_words`,
  `stt_error`; the partial path logs `stt_partial_error` and `partial`.
  `decision_errors` counts failures. `VoiceDecisionFailed` now carries the
  reason and `cli.py` prints it, then exits with code 3.

**3.2 The GUI did not build.**

- Cause: `AppState.cs` used `ghp` before it was assigned (CS0165) in the
  guide branch of the JSON parsing.
- Fix: `gwp`/`ghp` are declared and defaulted before the short-circuited
  `TryGetProperty` chain.

### Stage 4: Latency and visibility

**4.1 `Stop()` blocked for up to 12 s.**

- Cause: `Stop()` synchronously waited for the final Whisper pass
  (`LocalFinalizeTimeoutMs = 12000`). The UI froze after the user released
  the key.
- Fix: `StreamingVoiceSession.StopAsync(...)`. `CommandBoxWindow` awaits it
  in both stop paths. The worker loop did not change.

**4.2 A dead decider slowed every later action.**

- Cause: the safety gate asked the same unreachable decider again for every
  action, about 2 s each time (`local (decider failed: ConnectError)`).
- Fix: `SafetyGate.decider_unreachable` latches on the first "cannot be
  reached" error. Later checks go straight to the offline check, shown as
  `local (decider unreachable: ConnectError)`. A timeout does not latch: a slow
  answer may arrive later.

**4.3 A dead voice judge dropped the turn.**

- Cause: when the decider endpoint was down, the voice pipeline waited ~2.5 s
  and then dropped the transcript (fail closed, no task).
- Fix: `VoicePipeline.fallback_decider`. On a "cannot be reached" error the
  same words are judged by the offline decider, logged as `decide_fallback`,
  and that judge is used for the rest of the run. A timeout or a malformed
  answer still fails closed.

**4.4 The final-pass budget ignored the model.**

- Cause: one fixed 12 s wait, even with `base`, which needs about 1.7 s.
- Fix: `LocalFinalizePolicy.LocalTimeoutMsFor(model)`. `base`, `tiny` and
  turbo get 6 s; `small` and bigger keep 12 s.

**4.5 A spoken repair ate the domain before it.**

- Cause: `_REPAIR_MARKER_RE` consumed the separator in front of "scratch
  that", so the sentence dot of the earlier clause was lost and
  `"email example.com. Scratch that, send it to bob"` became
  `"send it to bob"`.
- Fix: the separator is matched by look-around, not consumed. The result is
  `"email example.com. send it to bob"`.

**4.6 Latency numbers were hidden unless a debug flag was set.**

- Cause: `LatencyTrace.Log` wrote the stage detail only when the env flag
  was set.
- Fix: the one-line summary always goes to `StartupLog`. The env flag now
  only adds per-stage detail.

---

## 2. How to check

### 2.1 See the stages

GUI: open the startup log. Each turn now prints one summary line with:

- audio received
- transcript produced
- command dispatched
- first token received
- action completed

Python: run the CLI voice loop. A stage printer writes to stderr:

```
audio rate=16000 chunk_bytes=6400
transcript stt_ms=412 words=3 text='open notepad'
decide p=0.98 ms=210 partial=False
action text='open notepad'
```

### 2.2 Run the tests

```
PYTHONPATH=src python -m pytest tests/test_voice_stages.py tests/test_voice.py -q
PYTHONPATH=src python -m pytest tests/test_safety_decider_fallback.py tests/test_voice_decision_errors.py -q
PYTHONPATH=src python -m ruff check src/voxclick/audio/voice.py src/voxclick/cli.py tests/test_voice_stages.py
dotnet test clients/windows-gui/Tests --filter LocalFinalizePolicyTests
dotnet test clients/windows-gui/Tests --filter "StreamingCommandsTests|VoiceActivityTests|LatencyHarnessTests|MicGuardrailTests|SpeedAuditTests"
```

### 2.3 Speak these 7 commands

Say them at normal volume, 30 cm from the mic. Release the key after the
last word.

| # | Say | Expect |
|---|-----|--------|
| 1 | "open notepad" | Notepad opens once. |
| 2 | "open notepad and type hello" | Notepad opens, text is typed. |
| 3 | "uh, what is on my screen" | A spoken answer, no action. |
| 4 | "open <a quiet, low-volume command>" | Same result as at normal volume. |
| 5 | "open notepad" then stay quiet 3 s | One turn only, no duplicate. |
| 6 | "hello" then stop in a noisy room | One turn, no double send. |
| 7 | "open notepad" with the decider endpoint down | Clear error message, exit code 3, no silent ignore. |

Check for each command: the transcript in the log matches what you said.
If not, the failure is in stage 1 or 2. If the transcript is right and no
action runs, the failure is in stage 3.

### 2.4 Latency targets

| Path | Target |
|------|--------|
| GUI local, `base` model, close key to transcript | ≤ 2.0 s (0 extra when the partial is reused) |
| Gemini Live, close key to transcript | ≤ 600 ms |
| Python voice, close to transcript, cloud STT | ≤ 400 ms |
| GUI local, close key to first action | ≤ 1.2 s |
| Planner, close key to first action | ≤ 3 s, first token ≤ 1.5 s |
| Second action, decider endpoint down | 0 ms of decider wait |

Measured on this machine with a synthetic WAV: `audio 57.5 ms` to `action
2360.4 ms`. A decider failure now logs `decide_error ConnectError ms=2306`,
then `decide_fallback`, then `action`, and the run exits 0. With the endpoint
down, only the first safety check pays about 2 s; the later ones cost 0 ms.

---

## 3. Remaining risks

- **Model size.** The `small` model takes about 7 s per pass; `base` takes
  about 1.7 s. Keep `base` for live use.
- **Final timeout.** `LocalFinalizeTimeoutMs = 12000` is still long. Lower
  it only after the reuse rule is proven on real audio.
- **VAD threshold.** `0.07` is more sensitive. In a loud room, a long noise
  burst can open a turn. Watch the `local final skipped` log line.
- **Buffer size.** 12 s of audio costs about 380 kB per turn at 16 kHz
  mono 16-bit. Acceptable.
- **Decider endpoint.** An unreachable endpoint now costs one failure, not
  one per decision: the voice judge and the safety gate both switch to the
  offline check for the rest of the run. The first turn still waits about
  2.3 s to find out.
- **Default model.** The GUI still prefers `small` (~7 s a pass). Pick `base`
  in Settings for live use; the code cannot choose it for you because the
  model may not be downloaded.
- **Known failures elsewhere.** Two tests fail in the full suite for reasons
  outside the voice path: `tests/test_doctor_ping.py` fails when
  `ANTHROPIC_API_KEY` is set in the shell, and
  `tests/test_scheduled_routines.py` does not get its "did not approve" line
  for a routine that sends mail. Both were like this before this work.
- **Not tested on hardware.** No real microphone, no real Whisper model and
  no real LLM ran in this check. The numbers above come from a synthetic
  tone through the fake STT. Verify on your machine with the 7 commands.
