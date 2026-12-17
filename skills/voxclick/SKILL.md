---
name: voxclick
description: Install VoxClick, check desktop/model readiness with doctor --json, and wire VoxClick's MCP server into Claude Code, Codex, or Cursor without changing existing provider settings.
---

# VoxClick setup and MCP integration

VoxClick is a free, open-source (MIT) voice and screen agent for Windows, macOS and Linux.
This skill installs the Python brain, verifies readiness, and prints a non-destructive
stdio MCP configuration for a coding agent. It never overwrites existing provider keys,
base URLs, or MCP servers.

## 1. Install the CLI

From a checkout of the repository:

```bash
python -m pip install -e .
```

On macOS, the one-line installer also works:

```bash
curl -fsSL https://vansh-sharmaa.github.io/voxclick/install.sh | sh
```

Verify the command resolves (the package installs the `freefall` console script; some
builds also expose `VoxClick`):

```bash
command -v freefall || command -v VoxClick
```

## 2. Check readiness

Run the JSON diagnostic so missing dependencies are parseable:

```bash
freefall doctor --json
```

The report is a single JSON object:

| Field | Meaning |
| --- | --- |
| `ok` | `true` when `fixes` is empty |
| `permissions` | screen capture / input / microphone status |
| `displays` | monitors and cursor position, or an `error` |
| `keys` | per-vendor key presence and the env var name only (never values) |
| `local_servers` | Ollama / LM Studio / vLLM reachability |
| `configured` | provider, decider and STT specs |
| `brain` | whether `127.0.0.1:8765` is running |
| `pointer`, `voice`, `chatgpt_plan` | per-lane checks with optional `fix` |
| `fixes` | ordered list of things to fix |

If `ok` is `false`, apply each entry in `fixes` in order. A no-key demo run works with
`freefall run --text "open the Downloads folder"` (dry-run by default).

## 3. Print the MCP config

```bash
freefall mcp --print-config
```

This prints a JSON object with the resolved executable path and ready-to-merge snippets
under `clients`:

- **Claude Code / Cursor**: use `clients.claude-code` or `clients.cursor` — paste the
  `mcpServers.voxclick` entry into `.mcp.json` or `.cursor/mcp.json`
- **Codex**: use `clients.codex` — add the `[mcp_servers.voxclick]` table to
  `~/.codex/config.toml`

Print just one client's object to merge:

```bash
freefall mcp --print-config --client cursor
freefall mcp --print-config --client codex
freefall mcp --print-config --client claude-code
```

Rules when editing host configs:

- Keep existing providers, models, credentials and other MCP servers untouched.
- Never overwrite global variables such as `OPENAI_BASE_URL` or `ANTHROPIC_BASE_URL`.
- Use the resolved absolute `command` path printed by `--print-config`, so paths with
  spaces work.

## 4. What the MCP server exposes

`freefall mcp` serves stdio by default. Tools:

| Tool | Purpose |
| --- | --- |
| `freefall_observe` | Latest screen frame plus label, mode and tasks |
| `freefall_run_task` | Start a task (`text`, `mode`, optional provider/decider) |
| `freefall_task_status`, `freefall_tasks` | Follow one task or list them |
| `freefall_act` | Send command lines through the safety gate |
| `freefall_decide` | Ask the decision model about the current frame |
| `freefall_point` | One pointer step through the optional pointer lane |
| `freefall_stop` | Stop the planner and cancel pending commands |
| `freefall_set_mode` | Switch `dry-run`, `background`, `drive`, `guide` while idle |

For HTTP, set a random `FREEFALL_MCP_TOKEN` (32+ printable ASCII characters), run
`freefall mcp --http 127.0.0.1:8766`, and send `Authorization: Bearer <token>`.

## 5. Safety behavior

- Every command line (from the planner or from `freefall_act`) passes the same safety
  gate: confirmation before sending, deleting, paying or entering credentials.
- MCP calls cannot clear a confirmation prompt or flip the approval mode.
- `Esc` twice stops everything; touching the mouse or keyboard pauses execution.
- Approval presets: `smart` (default), `every` (ask before every action) and `never`
  (no prompts, but deny rules and quit/close shortcuts still ask). Set with
  `--approval` or `approval_mode` in the config file.

## 6. Useful commands

```bash
freefall run --text "open the Downloads folder"     # dry-run by default
freefall run --text "..." --live --yes-live         # real input
freefall bench --json -n 5                          # capture latency JSON
freefall workflow list --json                       # saved workflows
freefall speech-model status                        # on-device speech model state
```
