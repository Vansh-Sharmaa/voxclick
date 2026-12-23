<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/VoxClick-logo-dark.png">
    <source media="(prefers-color-scheme: light)" srcset="assets/VoxClick-logo-light.png">
    <img src="assets/VoxClick-logo-light.png" alt="VoxClick" width="320">
  </picture>
</h1>

<p align="center">
  <a href="https://github.com/Vansh-Sharmaa/voxclick/actions/workflows/ci.yml"><img src="https://github.com/Vansh-Sharmaa/voxclick/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="License: MIT"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6?logo=windows" alt="Windows 10 or 11">
  <img src="https://img.shields.io/badge/macOS-14%2B-black?logo=apple" alt="macOS 14 or later">
</p>

<h3 align="center">The best open-source alternative to OpenAI Skydive for Windows</h3>

<p align="center">
  <strong>VoxClick</strong> is a free AI desktop agent for Windows (and macOS). Tell it what to do by voice or text. It can open apps, point to buttons, click, scroll, and type across windows, with instant local OCR clicking, natural-language shortcuts, and parameterized workflows. Use ChatGPT, stream your screen with Gemini Live, or run offline with Ollama and Whisper.
</p>

<h1 align="center">VoxClick</h1>

<p align="center"><b>Open-source alternative to OpenAI Skydive for Windows. Talk or type, it clicks.</b></p>

<p align="center">
  <img src="assets/VoxClick-hook-talk-small.gif" alt="VoxClick in motion: you say what you want, and the VoxClick companion flies to the right spot on screen and does it." width="420">
</p>

VoxClick is a voice and screen agent for Windows, macOS and Linux that works with any model: OpenAI, Anthropic, Google Gemini, OpenRouter or a model running on your own machine. It streams your screen and your voice, starts acting while you are still talking, and hands quick judgments to a fast decision model so the big model only plans.

## Windows app (VoxClick: OpenAI Skydive Alternative for Windows)

VoxClick is an open-source, free alternative to OpenAI Skydive for Windows, running as a native WinUI 3 app. It lives in the system tray, opens a command box with <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Space</kbd>, and talks while you hold <kbd>Ctrl</kbd>+<kbd>Space</kbd>.

**Requirements:** Windows 10 (build 19041 or later) or Windows 11, the [.NET 9 runtime](https://dotnet.microsoft.com/download/dotnet/9.0), Python 3.11 or newer, and the Rust engine.

1. Install the Python brain once (from this folder):

   ```bat
   python -m pip install -e .
   ```

2. Build the Rust engine and the GUI:

   ```bat
   cargo build --release --locked --manifest-path clients\Cargo.toml -p voxclick-windows
   dotnet build clients\windows-gui\VoxClick.Windows.csproj -c Release -r win-x64
   ```

3. Start the app by double-clicking **`run-voxclick.bat`**.

On first launch, onboarding walks you through picking a model and pasting a key (stored in Windows Credential Manager). Pick **Demo** to try it with no key and no network. The brain and the engine are started for you; the app lives in the tray after that.

| In the app | What it does |
| --- | --- |
| Command box | Type or speak a request. Switch between Dry-run, Background, Drive and Guide. |
| Settings (7 tabs) | General, Models, Voice, Safety, Privacy, Shortcuts and Advanced. |
| Overlay companion | Shows where VoxClick will act and draws guide labels, circles and arrows. |
| Hotkeys | <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Space</kbd> opens the box, hold <kbd>Ctrl</kbd>+<kbd>Space</kbd> to talk, <kbd>Esc</kbd> twice stops everything. |

See [clients/windows-gui/README.md](clients/windows-gui/README.md) for the architecture, and [clients/windows/README.md](clients/windows/README.md) for the engine, the end-to-end test and the MSI packaging.

## Install

macOS 14 or later. Windows and Linux are in preview: a Windows MSI (not signed yet) and a Linux AppImage are on the [releases page](https://github.com/Vansh-Sharmaa/voxclick/releases).

<p>
  <a href="https://github.com/Vansh-Sharmaa/voxclick/releases/latest/download/VoxClick-macOS.dmg"><img src="https://img.shields.io/badge/Download-VoxClick%20for%20macOS-black?style=for-the-badge&logo=apple" alt="Download VoxClick for macOS (DMG)"></a>
</p>

One line in Terminal (checks the SHA-256 before it installs anything, no sudo):

```bash
curl -fsSL https://vansh-sharmaa.github.io/voxclick/install.sh | sh
```

Homebrew is not published yet. Use the one-line installer or the DMG above.

From source (needs the Command Line Tools, `xcode-select --install`, no Xcode, and Python 3.11+ or [uv](https://docs.astral.sh/uv/)):

```bash
git clone https://github.com/Vansh-Sharmaa/voxclick && cd VoxClick
make app                      # Python brain in .venv + VoxClick.app, one command
open app/build/VoxClick.app
```

**First open of the DMG.** VoxClick is not signed with an Apple Developer ID yet, so macOS blocks the first open:

1. Drag VoxClick to Applications and open it once. macOS says it cannot check it.
2. Open System Settings > Privacy & Security and click **Open Anyway** (on macOS 14 you can instead right-click the app and choose **Open**).

Once is enough. The one-line installer skips this step: it checks the download against the release's `SHA256SUMS` first and only then clears the quarantine flag on VoxClick.app.

The app starts its own brain. Onboarding asks for three permissions, lets you pick a model and paste its key (saved in your login Keychain), tells you plainly what it will send and to whom (see [What leaves your computer](#what-leaves-your-computer)), then runs a **dry run**: VoxClick plans steps on your real screen and shows where it would act, and clicks nothing. No key yet? Pick **Demo**, a scripted model that needs no key and no network.

To try the same demo from the command line, run `VoxClick run --provider fake:demo --decider local --text hi`. If the demo's usual click falls outside the screenshot, it uses the center instead.

Terminal only, no app:

```bash
make demo                     # scripted dry run, no key needed
make doctor                   # what is missing, and how to fix it, in plain words
```

To test provider access, run `VoxClick doctor --ping`. This sends a short text request to each
supported provider with a key and may incur charges. It uses your configured model for a matching
text provider and defaults for the others. To test just one model, use
`VoxClick doctor --ping --ping-spec gemini:YOUR_MODEL_ID`. A ping that returns no text within
20 tokens is inconclusive about model access and appears as a failed check.

## How it works

<p align="center">
  <img src="assets/VoxClick-feature-how-it-works.png" alt="How VoxClick works: the screen stream and voice feed a planner model that writes one command per line, a fast decision model answers quick questions, each line passes a safety gate and goes to the executor on your Mac, and fresh frames flow back. Esc twice stops everything; touching the mouse or keyboard pauses it.">
</p>

```mermaid
flowchart LR
    S[Screen stream<br/>change-gated, timestamped] --> P
    V[Voice<br/>partial transcripts] --> D
    D{Decision model<br/>for me? done? risky?} --> P
    P[Planner model<br/>one command per line] -->|each line as it is written| G
    D --> G
    G[Safety gate<br/>rules, risk, confirmation] --> E[Executor<br/>mouse and keyboard]
    E --> M[Your Mac]
    M -->|fresh frames| S
    U[You: Esc twice,<br/>mouse or keyboard] -.->|stop or pause| E
```

## Features

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/VoxClick-readme-hero-dark.png">
    <source media="(prefers-color-scheme: light)" srcset="assets/VoxClick-readme-hero-light.png">
    <img src="assets/VoxClick-readme-hero-light.png" alt="Talk, it clicks. A spoken request, &quot;Find Jev in Directory&quot;, and the VoxClick cursor moving to the search field of a contacts app on a Mac.">
  </picture>
</p>

- **Native macOS app.** A menu-bar app with push to talk (hold the talk shortcut, ⌃Space by default), an on-screen companion that shows where it is about to act, and four input modes: Dry-run, Background (works inside another app while your pointer stays put), Drive, and Guide (explains, points and draws, never acts). See [The macOS app](#the-macos-app).
- **Spoken replies, off by default.** Answers are written on screen. Turn on Speak replies (Settings > Voice) and every reply is spoken as it arrives, on your Mac with no key and no network. An OpenAI voice is optional. The talk shortcut (⌃Space by default) or Esc stops it at once.
- **Any model.** One `vendor:model` string picks the planner: OpenAI, Anthropic, Gemini, OpenRouter, Ollama, LM Studio, vLLM or any OpenAI-compatible server. Or your ChatGPT plan, with no API key, through the Codex CLI you already signed in with. No vendor SDKs; every adapter is a thin HTTP client.
- **Continuous screen.** ScreenCaptureKit capture that only sends changed frames, downscaled and timestamped. Retina and multi-display aware. Hide any app from capture with `--exclude-app <bundle id>`.
- **Voice in.** Live microphone or a WAV file. Partial transcripts are checked while you speak, and the agent starts as soon as the request is complete.
- **Voice that stays on your Mac.** `--stt whisper-local` (Settings > Voice > "Voice stays on this Mac") turns speech into text on a local Whisper server on 127.0.0.1; other hosts, redirects and proxies are refused. See [Voice that stays on your Mac](#voice-that-stays-on-your-mac).
- **Speak your language.** `--stt-language es` (or fr, de, pt-BR, ar, hi, zh, ja, ko, ru ...) goes to speech-to-text and tells the planner how to read you; commands stay English.
- **Instant commands, no model.** "Scroll down", "next tab", "zoom in", "press cmd+t", "click", "type hello", "open Safari", and "again" or "a little more" after a scroll run in about a millisecond with no model call and no key, through the same safety gate and mode as everything else. Anything else goes to the model. See [Command grammar](#command-grammar).
- **Commands run as they stream.** The planner writes one command per line (`click`, `type`, `press`, `drag`, `scroll`, ...) and each line runs the moment it is complete.
- **Fast decision model.** Bounded questions (is this speech for me, is the step done, is this action risky, is the plan stale) go to a typed decision backend: OpenAI Decisions, structured output from any provider, TypeSafe, or an offline heuristic.
- **Realtime and computer-use models.** OpenAI Realtime, Gemini Live and Gemini Computer Use are supported providers.
- **Live mode (preview).** An always-on voice and screen session: one realtime model hears you, watches the screen and acts through tools while you talk. See [Live mode](#live-mode-preview).
- **Six clocks.** Every action logs observation, transport, inference, dispatch, app response and feedback time to local JSONL. `VoxClick replay` prints the table; `VoxClick bench` measures capture and provider latency.
- **MCP server.** `VoxClick mcp` lets other agents (Claude Code, Codex, Cursor) watch the screen, start tasks and send commands through the same safety gate. See [Use it from other agents](#use-it-from-other-agents-mcp).
- **Brain server.** `VoxClick serve` runs the planner, decision model, safety gate and task list behind a local WebSocket. The macOS app streams frames and audio to it.
- **Out of your way.** The app acts in Background mode by default and asks only before sending, deleting, paying or entering a password. Esc twice stops everything. The command line stays dry-run unless you pass `--live`. See [Safety](#safety).

## Command line

`make app` (or `make brain-only` to skip the app) puts the `VoxClick` command in `.venv`. To install by hand instead:

```bash
python3 -m venv .venv
source .venv/bin/activate
pip install -e ".[dev]"            # add ,voice for the microphone: ".[dev,voice]"
```

Grant Screen Recording, Accessibility and Input Monitoring to the terminal you run it from, then check your setup. `doctor` shows permissions, which API keys it can see (names only, never values), the selected model and whether its key is available (here, and in the app), and which models answer, then lists what to fix in plain words, with the exact System Settings page to open:

```bash
VoxClick doctor
```

Dry run on your real screen. It prints the commands and the OS events they would cause, and injects nothing:

```bash
export OPENROUTER_API_KEY=...       # and OPENAI_API_KEY for the decision model
VoxClick run --dry-run --text "search for Jev in the browser" \
  --provider openrouter:anthropic/claude-haiku-5.5 --decider openai:gpt-6-luna
```

When the dry run looks right, go live. VoxClick asks you to confirm first. Press **Esc twice** within one second to stop everything; touching the mouse or keyboard pauses the agent.

```bash
VoxClick run --live --text "search for Jev in the browser" \
  --provider openrouter:anthropic/claude-haiku-5.5 --decider openai:gpt-6-luna
```

Talk instead of typing:

```bash
VoxClick run --voice --provider gemini:gemini-3.1-flash-lite           # microphone
VoxClick run --voice-file hello.wav --provider gemini:gemini-3.1-flash-lite
VoxClick run --voice-file hola.wav --stt whisper-local --stt-language es   # voice stays on this Mac (below)
VoxClick replay runs/                                                  # timing table of the last run
```

### Voice that stays on your Mac

`--stt whisper-local` (in the app: Settings > Voice > "Voice stays on this Mac") turns speech into text on a Whisper server on this Mac. VoxClick sends the audio only to a literal loopback address (127.0.0.1 or ::1), never follows a redirect, ignores proxy settings for this call and sends no key. Live mode is refused while it is on, because Live streams the microphone to its model. The text of your request still goes to the model you picked. No model is bundled; install the server once (tested with whisper.cpp v1.9.5, commit `d1be6fde11ac6e0407606b4e42fe72d34add8037`):

```bash
git clone --depth 1 --branch v1.9.5 https://github.com/ggml-org/whisper.cpp
cmake -S whisper.cpp -B whisper.cpp/build -DCMAKE_BUILD_TYPE=Release -DWHISPER_BUILD_SERVER=ON -DWHISPER_SDL2=OFF -DWHISPER_CURL=OFF
cmake --build whisper.cpp/build -j 8 --target whisper-server
curl -L --fail -o whisper.cpp/models/ggml-base.bin \
  https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base.bin
shasum -a 256 whisper.cpp/models/ggml-base.bin   # 60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe
whisper.cpp/build/bin/whisper-server --host 127.0.0.1 --port 8178 \
  --inference-path /v1/audio/transcriptions -l auto -m whisper.cpp/models/ggml-base.bin
VoxClick doctor --stt whisper-local --stt-language es   # does the local server answer?
```

Use a multilingual model (not `.en`) for other languages, and `-l auto` (the server's own default is English). Another port: `VOXCLICK_WHISPER_LOCAL_BASE_URL=http://127.0.0.1:PORT/v1`. `--stt-language` takes an ISO 639-1 code (`es`, `fr`, `de`, `pt-BR`, `ar`, `hi`, `zh`, `ja`, `ko`, `ru` ...).

Per-app notes are instructions the model follows in one app only. They are sent with a request only while that app is the target app or in front, never for other apps, and they never turn confirmations off. Up to 10 apps, 5 notes each; stored in `~/.voxclick/app-notes.json`. In the app: Settings > Privacy > Notes for one app, which lists the apps that are running under the names your Mac gives them (so on a French Mac, Mail is Courrier). Set `app_notes = false` in the config to never send them:

```bash
VoxClick notes add Mail "Sign emails with 'Best, Sam'"
VoxClick notes                                                         # list them
VoxClick notes remove Mail                                             # or: VoxClick notes clear
```

## Live mode (preview)

Live mode keeps one realtime multimodal model connected: it hears you continuously, sees the screen as it changes (about one frame per second while you talk, fewer when idle) and acts through tool calls while you are still speaking. It is separate from the `--live` flag, which only turns off dry-run.

- **Tools.** `act` runs command lines, `find` resolves a described target from the target app's accessibility tree first and falls back to a grounding model, `check` asks the decision model whether something is done, `say` shows text in the speech bubble, and `task` hands longer multi-step work to the regular planner.
- **Same safety.** Every action goes through the same gate as the rest of VoxClick: confirmation for sends, deletes, payments and credentials, the Dry-run, Background and Drive modes, and Esc twice. Raw coordinates are only accepted near something `find` returned.
- **Privacy.** Live streams your voice and the whole screen to the Live model while it is on. In Private mode only the app you pick is captured and read: accessibility lookups read that app only and anything outside its windows is masked out of the frames. Password field values are never read in either mode.
- **Providers.** `live_provider` in `VoxClick.toml`: `gemini-live:<model>` (default) or `openai-realtime:<model>`. `qwen:<model>` (Qwen Omni realtime) is experimental and untested: the CLI can use it, the app never offers it. `fake:fixture` runs offline for tests.

Turn it on with **Live** in the app's popover, or headless with `app/build/VoxClick-client connect --target-app FixtureApp --mode background --live`. `VoxClick bench live` compares Live mode with the planner loop on `FixtureApp`. It reports the runs, success rate, and median and p95 latencies. For the first action it also splits the time into capture to model response, model response to input posted, and posted to result back. Add `--clients headless,overlay` to run the same requests with the companion overlay the app shows. Every run, failures included, goes to `results.json`.

Live mode is a preview. Results with real models are still being measured, and the OpenAI Realtime backend has not been run against the live API yet.

## The macOS app

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/VoxClick-app-popover-dark.png">
    <source media="(prefers-color-scheme: light)" srcset="assets/VoxClick-app-popover-light.png">
    <img src="assets/VoxClick-app-popover-light.png" alt="The VoxClick menu-bar popover: a field to ask VoxClick to do something with a Control-Space hint, the Dry-run, Background and Drive mode switch, and a running task, Search for Jev, with its finished steps, a Press Search step waiting 3 seconds, and a Stop button." width="360">
  </picture>
  <img src="assets/VoxClick-app-onboarding-light.png" alt="VoxClick onboarding, step 4 of 6: Pick a model, with a provider menu, the model name, a field to paste the key into the Keychain, and a link to use the Demo model instead." width="440">
</p>

VoxClick for Mac is a menu-bar app in `app/` (Swift, macOS 14 or later). It captures the screen, streams it with your voice to the VoxClick brain, and runs the brain's commands. Build it with the Command Line Tools; Xcode is not needed.

```bash
make app                             # .venv brain + app/build/VoxClick.app, ad-hoc signed
make app-debug                       # same with a faster debug build
```

Every ad-hoc build has a new signature, and macOS ties Screen Recording, Accessibility, Input Monitoring and Microphone to it, so after a rebuild those permissions quietly stop working (System Settings still shows them on, for the old build). If you rebuild often, use `make app-stable`: it creates a self-signed signing identity in its own keychain on the first run (`app/scripts/local-identity.sh`) and signs every later build with it, so the permissions you grant once are kept. The identity stays on your Mac and is not a Developer ID. Switching an existing install from ad-hoc to `make app-stable` needs one last round of granting.

When nothing answers at the brain URL (`ws://127.0.0.1:8765/v1/session` by default), the app starts the brain from this folder's `.venv` (or with `uv run`) using the model you picked, and stops it when you quit. The key you paste in onboarding or Settings is stored in your login Keychain and handed only to that brain process, as its environment: never over the network, never to files or logs. Saving a key or picking another model restarts that brain, so a pasted key works right away. If something is missing, the popover says what to run. The brain's log is `~/Library/Logs/VoxClick/brain.log`.

To run the brain yourself (another port, a remote machine, your own keys from the environment), start it first and the app uses it as is, or turn off "Start the brain automatically" in Settings. Keys saved in the app are not sent to a brain you started; export them before `VoxClick serve`:

```bash
VoxClick serve --provider openrouter:anthropic/claude-haiku-5.5 --decider openai:gpt-6-luna
```

**Talk: hold ⌃Space** (Control and Space) from any app, and let go when you are done. The default is ⌃⇧Space (Control+Shift+Space) on a Mac with more than one keyboard layout, because macOS switches the input source on ⌃Space there. Or type in the popover. The shortcut is shown on the last onboarding screen, under the popover's ask field and in Settings > Shortcuts. Before you have a model key, try an instant command such as "scroll down" from the onboarding dry run.

If short push-to-talk clips are transcribed in the wrong language, add an ISO 639-1 language code (such as `fr` for French or `zh` for Chinese) at the top level of the brain's `~/.config/voxclick/config.toml`:

```toml
stt_language = "fr"
```

Restart the brain for the change to take effect (quit and reopen the app if it starts the brain for you). For a brain you start yourself, you can also set `VOXCLICK_STT_LANGUAGE=fr`. The code goes to speech-to-text (OpenAI, Groq, a compatible server, whisper-local or Gemini) and tells the planner how to read you; Live mode detects the language itself. Leave it unset or empty to keep automatic language detection.

The on-device Canary model uses this setting for English (`en`), French (`fr`), German (`de`) and Spanish (`es`). With `auto` or another language, Canary keeps its usual language preference. On-device Parakeet and Whisper still detect the language themselves.

**Voice that feels like an assistant.** Three brain settings make spoken sessions calmer. Put them at the top level of `~/.config/voxclick/config.toml` (or set the matching `VOXCLICK_*` environment variable) and restart the brain:

```toml
# Only act on speech that begins with one of these phrases (comma-separated).
# Leave empty if the Windows app's hands-free listener is on: it already gates
# listening ("hey vox", "hey voxclick", "hey jarvis") and strips the phrase, so
# a brain-side gate on top of it would reject the command that follows.
wake_word = "hey voxclick, hey vox"

# Reply language, independent of stt_language. Command lines stay English;
# say/answer lines follow this code. With a script language, a reply written in
# a look-alike script is corrected on the next turn instead of being dropped.
language = "hi"

# Short, plain, speakable say lines: no markdown, lists, links or code.
voice_profile = "conversation"
```

`wake_word` and the language lock cannot be set from a `./voxclick.toml` that ships in a cloned checkout. Before planning, transcripts are also checked for empty audio, noise tags and word counts that are impossible for a clip of that length; your dictation vocabulary is used both as a transcription hint and as a guard against the transcriber echoing it back. In the Windows app, Settings > Voice has a **Conversation voice** toggle, and the command box's Activity panel shows a live, labelled feed of the agent's recent steps above the task list.

**Doing several things at once.** Four additions to the brain cover compound requests:

- **Chained instant commands.** "open Brave and open GitHub" splits into two instant commands and runs with zero model calls. Connectors inside quotes and phrases that are not real commands stay on the planner path.
- **Typed plans** (opt-in). Set `plans = true` in the config or pass `--plans` to `run` / `serve`. The planner may emit one `plan [...]` line whose steps carry an `id`, a command `line`, optional `depends_on`, and a role (`navigator`, `operator`, `verifier`, `reporter`). A bounded scheduler runs independent steps in parallel, serializes input steps, retries only safe steps, and skips dependants when a step fails. Every step still goes through the normal safety gate. `plans` cannot be enabled from a cloned repo's `voxclick.toml`.
- **Reminders.** Say "remind me in 5 minutes", "remind me at 6", "tomorrow at 9", or "every day at 8", or use `voxclick remind add "buy milk" "at 18:00"` / `list` / `remove`. Reminders are stored in `~/.voxclick/schedules.json` and spoken by the app session when due. Repeating reminders roll forward instead of being marked done.
- **Restart recovery.** Typed plan steps are journalled to `runs/recovery.jsonl`. After a crash, `voxclick recover list` shows what happened and `voxclick recover run <run_id>` replays only the safe, unfinished steps once. Side-effecting steps (clicks, typing, launches) are never replayed. `recover run` is a dry run unless you pass `--live`.

Approval presets are available as `approval_mode = "smart" | "every" | "never"` (or `--approval`), with tests covering all three.

**Permissions.** Onboarding walks you through each one and opens the right System Settings page.

| Permission | Why |
|---|---|
| Screen Recording | frames for the model |
| Accessibility | pressing buttons, focusing fields and inserting text; posting input; noticing when you touch the mouse or keyboard |
| Microphone | push to talk, open only while the talk shortcut (⌃Space by default) is held |
| Input Monitoring | only if macOS refuses the listen-only input tap without it |

If screen capture cannot start, the overlay says why. Check Screen Recording for VoxClick under System Settings > Privacy & Security; after granting it, quit and reopen VoxClick, since macOS applies the permission only to a new launch. In Private mode, select an app and keep its window visible on the current desktop, then reconnect. Private mode never falls back to sharing your whole display.

**Four modes.** Pick one in the popover.

<p align="center">
  <img src="assets/VoxClick-feature-modes.png" alt="Three modes. Dry-run shows what it would do and clicks nothing. Background works inside the target app and your pointer never moves. Drive uses your real mouse and keyboard, and you move to take over. Esc twice stops everything.">
</p>

| Mode | What it does | Your pointer | When you touch the mouse or keyboard |
|---|---|---|---|
| Dry-run | Plans the input and shows the companion at the target. Posts nothing. | untouched | the current command stops |
| Background (app default) | Acts in the app it is working on through Accessibility (press, focus, insert text), else sends input to that app only. Another app can stay in front. | never moves | nothing: keep working in other apps |
| Drive | Uses the real mouse and keyboard, like a person. Needs "Allow Drive mode" in Settings. | moves | you take over: the command stops and held keys and buttons are released |
| Guide | Answers "how do I...?" out loud, then flies the companion to the right spot with a label and can circle, highlight or draw an arrow. Never clicks or types: the app refuses every acting command in this mode. | never moves | nothing: you are meant to follow along |

In Drive and Dry-run, moving the mouse or typing can interrupt a request while the model is still planning. Use the confirmation prompt normally when VoxClick asks for approval.

In every mode, **Esc twice** within one second stops everything. Actions that need your confirmation show a countdown pill with Cancel and Now:

<p align="center">
  <img src="assets/VoxClick-app-confirm-light.png" alt="A confirmation pill over a Directory window: Press Search in 30 seconds, with Cancel and Now buttons, while the paused VoxClick companion waits on the Search button." width="600">
</p>

The companion shows what VoxClick is doing at a glance:

<p align="center">
  <img src="assets/VoxClick-app-states-dark.png" alt="The VoxClick companion in seven states: Idle follows your cursor, Listening shows rings that follow your voice, Thinking shimmers, Working flies and leaves a trail, Paused is amber and still, Error shakes once with a plain message, Done has landed and verified.">
</p>

In Background mode, VoxClick checks that Cmd+A selected the entire text field before replacing its contents.

Background mode is tested end to end against `FixtureApp`, a small test app in the package: VoxClick typed into its search field and pressed Search, the result label read back "Results for Jev" through Accessibility, and the frontmost app stayed the same.

For scripts and CI there is a headless client with the same stack and no UI:

```bash
app/build/VoxClick-client doctor           # permissions, displays, keyboard layout
app/build/VoxClick-client connect --brain ws://127.0.0.1:8765 --mode background --target-app FixtureApp
```

Swift tests run offline (no capture, no microphone, no posted input; one test starts the brain from `.venv` on a free local port when it exists):

```bash
cd app && ./scripts/test.sh                # use this rather than plain `swift test` with only the Command Line Tools
```

## Use it from other agents (MCP)

**One-paste setup for a coding agent.** Paste this into Claude Code, Codex, Cursor or any agent that can run shell commands:

```text
Read https://raw.githubusercontent.com/Vansh-Sharmaa/voxclick/main/skills/voxclick/SKILL.md and set up VoxClick for me. Install the CLI if needed, run `voxclick doctor --json`, and add the `voxclick` stdio entry from `voxclick mcp --print-config` without modifying existing providers, keys or environment variables.
```

The skill is also in this repo at [`skills/voxclick/SKILL.md`](skills/voxclick/SKILL.md). To see the exact JSON for each client (with the resolved executable path), run `voxclick mcp --print-config`; add `--client cursor`, `--client codex` or `--client claude-code` for a single snippet.

`voxclick mcp` serves MCP over stdio. For HTTP, set `VOXCLICK_MCP_TOKEN` to a random secret generated with `openssl rand -hex 32`, start `voxclick mcp --http 127.0.0.1:8766`, and send `Authorization: Bearer <token>` on every request to `http://127.0.0.1:8766/mcp`. Put your provider keys in the environment the server starts in. If a client cannot find `voxclick`, use the full path from `command -v voxclick`.

Claude Code:

```bash
claude mcp add voxclick -- voxclick mcp
```

Codex (`~/.codex/config.toml`):

```toml
[mcp_servers.voxclick]
command = "voxclick"
args = ["mcp"]
```

Cursor (`.cursor/mcp.json`):

```json
{ "mcpServers": { "voxclick": { "command": "voxclick", "args": ["mcp"] } } }
```

Tools:

| Tool | What it does |
|---|---|
| `voxclick_observe` | Latest screen frame plus label, mode and tasks |
| `voxclick_run_task` | Start a task (`text`, `mode`, optional `provider` and `decider`); returns a task id |
| `voxclick_task_status`, `voxclick_tasks` | Follow one task or list them |
| `voxclick_act` | Send command lines, validated and passed through the safety gate |
| `voxclick_decide` | Ask the decision model typed questions about the current frame |
| `voxclick_point` | Hand one mouse step (`Click the "Apply" button`) to the optional pointer lane |
| `voxclick_stop` | Stop the planner and cancel pending commands |
| `voxclick_set_mode` | Switch between `dry-run`, `background`, `drive` and `guide` while idle |

Run `voxclick serve` with the app connected and the MCP server drives the app through the same brain. With no app connected, it captures the screen itself and runs in dry-run only.

## Use any model

| Provider string | Uses |
|---|---|
| `openai:<model>` | OpenAI Responses API, streamed |
| `openai-realtime:<model>` | OpenAI Realtime over WebSocket |
| `anthropic:<model>` | Anthropic Messages API, streamed |
| `gemini:<model>` | Google Gemini, streamed |
| `gemini-live:<model>` | Gemini Live API (audio and frames in) |
| `gemini-computer-use:<model>` | Gemini Computer Use, actions converted to commands |
| `openrouter:<model id>` | any model on OpenRouter, e.g. `openrouter:anthropic/claude-haiku-5.5` |
| `deepseek:<model>` | DeepSeek Chat Completions, streamed with thinking off, e.g. `deepseek:deepseek-flash` (`deepseek-v4-pro` cannot read images) |
| `ollama:<model>`, `lmstudio:<model>`, `vllm:<model>`, `openai-compatible:<model>` | local or self-hosted servers |
| `chatgpt:` or `chatgpt:<model>` | your ChatGPT plan, no API key: runs the Codex CLI you installed and signed in with (`codex login`), locked down (no shell, apps, web search or MCP servers, read-only, ephemeral) to one tool that returns command lines. In the app: Settings > Models > Use my ChatGPT plan |

Decision models (`--decider`): `openai:gpt-6-luna` (OpenAI Decisions API), `structured:<provider string>` (JSON answers from any provider above), `jev` (TypeSafe), `jev:openrouter:typesafe/jev-1.14` (Jev through OpenRouter's Decisions API, same OpenRouter key as the planner), `nemotron` (NVIDIA Nemotron 3.5 Decision 8B on your own vLLM or SGLang server, no key, text only: frames are not sent, the safety gate keeps its offline check as a floor, a malformed or empty reply asks instead of running, and Live mode's `check` tool and MCP `decide` do not work; `VOXCLICK_NEMOTRON_BASE_URL`, default `http://127.0.0.1:8000/v1`), `local` (offline heuristics, used when no key is set).

With `run --voice`, VoxClick keeps listening if speech-to-text fails or the decision model cannot tell whether you were addressing it. While waiting for the first request, it reports each kind of failure once and points you to `--stt` or `--decider`.

With `run --voice-file`, the decision model checks whether you were addressing VoxClick. If the model gives no answer, VoxClick skips that utterance and keeps listening. When the file ends without an accepted request, the command exits with code 3 if transcription or a decision failed, or code 1 for silence or background speech alone.

Speech-to-text (`--stt`) for push to talk: `openai:gpt-4o-mini-transcribe` by default, `deepseek:asr`, `gemini:<model>`, or on this computer, with no key (table below). `VoxClick serve` and the app use `deepseek:asr` by themselves when DeepSeek is the model and no OpenAI key is set.

| Model | Download | Notes |
|---|---|---|
| `parakeet:v3` | 670 MB | recommended, 25 European languages |
| `canary:180m-flash` | 580 MB | English, French, German or Spanish, selected with `stt_language` or your system preference |
| `whisper:small` | 250 MB | 99 languages, weaker on single words |
| `whisper:turbo` | 1.1 GB | 99 languages, slow on Intel Macs |

In the app, download and pick one in Settings > Voice. From the command line: `VoxClick speech-model install parakeet:v3`, then `VoxClick serve --stt parakeet:v3`. The speech engine (ONNX Runtime, about 121 MB) comes with VoxClick.dmg; a source install adds it when its Python is 3.12 or 3.13 (`make app`, or `pip install -e '.[local-stt]'`). Nothing installs Python packages later: Settings > Voice only downloads the model. While a model here is in use, your voice stays on this Mac and Live mode stays off. Files come from Hugging Face, pinned to a revision and checked by SHA-256; a copy already downloaded by Handy is reused. After that, transcription is offline. Parakeet and Canary are by NVIDIA (CC BY 4.0), Whisper by OpenAI; the ONNX files are by istupakov and onnx-community.

To remove a downloaded model, run `VoxClick speech-model remove <model>`, for example `VoxClick speech-model remove parakeet:v3`. If Windows says a file is in use, close the program using the model and retry. The command prints `missing` once the model folder is gone.

Keys are read from environment variables (`OPENAI_API_KEY`, `ANTHROPIC_API_KEY`, `GEMINI_API_KEY`, `OPENROUTER_API_KEY`, `DEEPSEEK_API_KEY`, ...) at call time and never written to disk. Use another variable name with `--key-env anthropic=MY_CLAUDE_KEY`. See `.env.example`.

Pointer lane (optional): with `VOXCLICK_POINTER=dexter` and `VOXCLICK_DEXTER_URL=ws://host:port/ws` pointing at a running Dexter-1 server, the planner can write `point "Click the \"Apply\" button"` and a small pointer model finds the target. The clicks, scrolls and drags it returns go through the same safety gate and modes. It only sees frames of the one app the client targets. On an M1 Pro (MLX) a step takes about 0.95 s; a 4090-class GPU is built for about 0.13 s. `VoxClick doctor` checks the connection. The instruction text and the app's frames go to that server: for a remote one use `wss://` or an SSH tunnel and set `DEXTER_SERVER_KEY` (server) and `VOXCLICK_DEXTER_KEY` (VoxClick); `ws://` to another host is refused unless `VOXCLICK_DEXTER_ALLOW_CLEARTEXT=1`.

## Why it feels fast

- **Continuous screen, not screenshot turns.** Frames stream in as the screen changes, so the planner always sees a recent picture without waiting for a capture step.
- **Commands dispatched line by line.** The first click runs while the model is still writing the second line.
- **Quick judgments on a decision model.** Yes/no and pick-one questions go to a model built for them instead of the planner. On one screenshot, five typed judgments took 736 ms on the OpenAI Decisions API versus 2,619 ms to first text on the Responses API (single run, not a benchmark).
- **Risk checks overlap with streaming.** Each command is assessed as soon as its line arrives, so safety does not wait for the whole reply.

Measured from the end of speech to feedback, the first action and the first answer: [BENCHMARKS.md](BENCHMARKS.md). The benchmark runs offline with no model or network (`make bench-speed`), and the page is rendered from the committed raw runs.

## VoxClick compared

<p align="center">
  <img src="assets/VoxClick-feature-compare.png" alt="VoxClick compared with the two products in the table below on open source, models, platforms and price. VoxClick: MIT, any model, macOS, free apart from your model usage.">
</p>

| | VoxClick | OpenAI Skydive | HeyClicky |
|---|---|---|---|
| Open source | Yes, MIT | No | No (an old MIT snapshot exists) |
| Models | Any: OpenAI, Anthropic, Gemini, OpenRouter, local | OpenAI only | Chosen by the vendor |
| Platforms | macOS; Windows and Linux in preview | macOS | macOS and Windows |
| Price | Free, you pay your model usage | ChatGPT Pro, from $100 a month | Free tier, $20 and $100 plans |

Details for other products as of December 2026.

## Command grammar

```
move X Y            click X Y [left|right|middle] [xN]     double X Y
drag X1 Y1 X2 Y2    scroll X Y DX DY                        type "text"
press KEY[+KEY]     hold KEY | release KEY                  wait MS
hold mouse [left|right|middle] | release mouse
inspect X Y W H     say "short spoken reply"                done "summary"
task add "..." | task activate ID | task done ID | note "..."
point "Click the \"Apply\" button"   (pointer lane, when configured)
press #N            type #N "text"      focus #N             (accessibility element N)
open "Safari"       open "Downloads"                        (open an app or a folder)
open "https://example.com"   open "mailto:hello@example.com"  (Mac app, web page or mail draft)
point X Y ["label"] | point #N ["label"]                     (Guide mode: show, never act)
circle X Y R        arrow X1 Y1 X2 Y2   highlight X Y W H    clear   (ink on the overlay)
```

**Instant commands.** These requests skip the model: the brain matches them first and sends the lines above through the same safety gate and mode.

| Say or type | Runs |
|---|---|
| scroll up / down [N], scroll down a bit | `scroll` at the pointer (push to talk) or the screen centre |
| next tab, previous tab | `press control+tab`, `press control+shift+tab` |
| zoom in, zoom out | `press cmd+=`, `press cmd+-` |
| press cmd+t, press return | `press ...` |
| click, double click, right click | at the pointer when you release the talk shortcut (⌃Space by default) |
| type hello, type "see you at 5, ok" | `type "..."` (quote text that reads like a task) |
| open Safari, open the Downloads folder | `open "..."`: Background opens without taking focus, Drive brings it forward, Dry-run only checks the name |
| open example.com, open github.com/trending | The Mac app adds `https://` to a bare domain and opens it in the default browser. Private mode requires the shared browser. |
| open mailto:hello@example.com?subject=Hello%20there | Start a draft in the default mail app. Only `subject` and `body` are supported. Private mode refuses mail drafts. |
| again, a little more | repeats the last scroll (or half of it) within 15 seconds |

Coordinates are screenshot pixels; the executor maps them to screen points. When the app limits itself to one target app, each turn also lists that app's accessibility elements as `#N`, and the model can act on an element by its number instead of guessing pixels. The app checks the element again right before acting and refuses if it changed.

For models that use a 0–1000 grid, Guide scales each point of a pen or marker stroke to the screenshot. It clips the bounds of boxes, highlights, ellipses and eraser marks to the frame. If both ends of a line or arrow land on one pixel, Guide rejects it.

## What leaves your computer

While VoxClick runs, it streams your screen to the model you pick, like other screen agents. The first time, one screen says so before any frame is sent: "VoxClick sends your screen, your voice and the text of the app you are using to <provider>, while it is running." You accept it once. While it is connected, the menu bar shows what goes where: "Screen → OpenAI" while it works for you, "Shared with OpenAI when you ask" while idle, and "OpenRouter (Google model)" when a router passes your request on.

| What | Whole screen (default) | Private mode (one app) |
|---|---|---|
| Screen frames | Every window on the display you use | That app's windows only, the rest black |
| Voice | While you hold the talk shortcut (⌃Space by default), or always while Live is on | Same |
| Accessibility text | The app being acted on; never password fields | That app only; never password fields |

| Who gets it | What | How often |
|---|---|---|
| Your model (OpenRouter, OpenAI, Anthropic, Google, DeepSeek) | Newest frame, task, accessibility text, your notes for the app in use | Once per planning turn |
| Live model (Google by default, or OpenAI) | Voice and screen | While Live is on: about 1 frame a second while you talk |
| DeepSeek, if it is your model, no OpenAI key is saved and no speech model on this Mac is selected | Push-to-talk audio | Per push to talk |
| OpenAI, if its key is saved | Push-to-talk audio, unless a speech model on this Mac is selected; the action and frame for the safety check | Per push to talk; per click or typed text |

A local model keeps it all on your Mac. Settings > Privacy switches between the whole screen and Private mode.

## Safety

VoxClick acts for you and stays out of your way, and you can always stop it:

- **Background by default in the app.** It acts in your apps while your pointer stays put. Dry-run (plans, posts nothing) and Drive (real mouse and keyboard, its own opt-in in Settings) are one click away. The command line stays dry-run unless you pass `--live` and confirm.
- **Asks only before what you cannot undo.** Sending a message or email, deleting, purchases and payments, and entering credentials ask first. Everything else runs without a prompt. Settings > Safety turns confirmations off entirely.
- **Esc twice stops everything.** Press it twice within one second; held keys are released. `--live` refuses to start if it cannot listen for this.
- **Your input wins.** In the CLI and in the app's Drive and Dry-run modes, moving the mouse or typing stops the agent. In Background mode you keep working in other apps while it acts, and Esc twice still stops it. With a gamepad, head pointer or other assistive pointer, set Settings > Safety > Pointer tolerance to Assistive: pointer drift no longer counts as taking over, while a deliberate move, a click or a key still does.
- **Passwords stay out.** Password and secure field values are never read or sent.
- **No telemetry.** Timing logs stay on your machine under `runs/`. Frames go only to the model providers you choose; use a local model if that is not acceptable.
- **MCP stays local.** HTTP binds to `127.0.0.1` and requires a bearer token. Anyone with the token can use the same brain and see screen images. Share it only with trusted clients.

Report vulnerabilities privately; see [SECURITY.md](SECURITY.md). For full data handling and third-party license details, see [PRIVACY.md](PRIVACY.md) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Uninstall

To completely remove VoxClick on Windows:

1. **Exit the tray app**: Right-click the VoxClick icon in the system tray and choose **Quit** (or close any running `VoxClick.exe` / `VoxClick-windows.exe` / `python` brain processes).
2. **Uninstall the app**: If installed via the MSI, uninstall **VoxClick** from **Windows Settings > Apps > Installed apps**. If running from source, delete the cloned repository folder and run `pip uninstall voxclick` if installed into a Python environment.
3. **Remove startup registration** (if "Start VoxClick at login" was enabled): Delete the `VoxClick` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` in Registry Editor (the MSI removes this automatically).
4. **Remove stored API keys**: Open **Windows Credential Manager > Windows Credentials** and delete any entries starting with `VoxClick/`.
5. **Delete local data & settings**:
   - `%LOCALAPPDATA%\VoxClick` (app settings fallback, logs, downloaded speech models)
   - `%APPDATA%\VoxClick` (if present)
   - `%USERPROFILE%\.voxclick` and `%USERPROFILE%\.config\voxclick` (memory, schedules, workflows, app notes, config)
   - Registry key `HKCU\Software\VoxClick` (app preferences)

## FAQ

**Do I need an API key?** Not to try it: the Demo model is scripted and runs offline, and a local model through Ollama needs no key. For real work, one OpenRouter key gives you most models; OpenAI, Anthropic and Gemini keys work directly.

**Where do my keys go?** The app keeps them in your login Keychain and passes the ones the brain needs (your model's key, the Live model's key, and OpenAI's for voice) to the brain it starts, as environment variables of that one process. A brain you start yourself, and the command line, read your environment instead. Keys are never written to files or logs, and provider errors that echo a key back are scrubbed before they are shown or logged.

**What leaves my Mac?** Your whole screen while VoxClick runs (or one app's windows in Private mode), your voice while you hold the talk shortcut (⌃Space by default) or while Live is on, and the text of the app you are using, sent to the providers you picked. See [What leaves your computer](#what-leaves-your-computer). There is no telemetry. Pick a local model if nothing should leave the machine.

**Will it take over my mouse?** Only in Drive mode, which you have to allow in Settings. Dry-run posts nothing, and Background acts in your apps while your pointer stays put. Esc twice stops everything in every mode.

**What does `network (cache write failed)` mean in `VoxClick models`?** The list is fresh, but VoxClick could not save it for offline use. Check that the `catalog` folder under your configured `data_dir` is writable, then retry with `--refresh`.

**Do I need Xcode?** No. The Command Line Tools build and test everything.

**The app says it cannot find its brain.** Run `make app` in the VoxClick folder (it records where the brain lives), then click Retry. `make doctor` explains anything else that is missing.

**Windows or Linux?** In preview. VoxClick runs on macOS 14 or later, and v0.2.0 adds a Windows preview (an MSI installer, not signed yet) and a Linux preview (an AppImage for X11 and Wayland), on the [releases page](https://github.com/Vansh-Sharmaa/voxclick/releases). Both still need more testing on real machines, so expect rough edges and please report what you find.

## Roadmap

- Signed and notarized app downloads, so you do not need to build the app yourself.
- MCP server: more tools and remote brains.
- More providers and decision backends.
- Published latency benchmarks across models.

## Contributing

Pull requests are welcome. Tests run offline with no network and no real input. Read [CONTRIBUTING.md](CONTRIBUTING.md) for setup and the rules that keep this safe to run on people's machines.

```bash
make test                     # Python tests, then Swift tests (CI runs the same on macOS)
```

## License

MIT. See [LICENSE](LICENSE).

The optional pointer lane talks to [Dexter-1 0.8B](https://huggingface.co/SteelmanLabs/Dexter-1-0.8B) by Steelman Labs, whose model and [server code](https://github.com/Steelman-Labs/dexter) are licensed under Apache 2.0. Neither is bundled; you run the server yourself.
