# Agent Controller — Claude Code & OpenAI Codex

Zero-dependency standalone Windows desktop app (`AgentController.exe`) and companion CLI (`agentctl.exe`) for controlling both **Claude Code** and **OpenAI Codex** (CLIs and desktop apps) from one place — by you interactively or by Antigravity programmatically.

Built using Windows' built-in `.NET Framework 4.8` compiler (`csc.exe`), WPF, UI Automation, and Win32 `SendInput`. No Node.js, Python, or extra runtime installs required.

## Quick Start

Download prebuilt `AgentController.exe` and `agentctl.exe` from the [GitHub Releases](https://github.com/jtpsinc/windows-agent-controller/releases) page (or build locally with `build.ps1`), then:

1. Double-click `Launch-AgentController.cmd` (or `AgentController.exe`).
2. The top header bar shows live status badges for:
   - **Claude CLI** (`claude`)
   - **Codex CLI** (`codex`)
   - **Claude App** (Claude Desktop window)
   - **Codex App** (OpenAI Codex / ChatGPT Desktop window)
   - **Local API** (`http://127.0.0.1:47821`)
3. If a CLI isn't detected automatically, set its path in **Settings & API**.

## Tabs in the Desktop App

- **Chats & Activity**: Live dashboard showing what every Claude Code & OpenAI Codex chat is currently working on across managed CLI jobs, local session logs (`%USERPROFILE%\.claude\projects` and `%USERPROFILE%\.codex\sessions`), and open desktop app windows. Includes auto-refresh (5s), agent/source filters, recent step timeline, and one-click `Resume in CLI Runner`, `Focus Desktop App`, `Stop`, and `Copy Summary`.
- **CLI Runner**: Run `claude`, `codex`, or **Both (Side-by-Side)** in parallel. Supports working folder picker, recent folders, model override, permission/sandbox presets, session continuation (`--continue` or explicit `Session ID`), live current-activity header, raw JSON/stderr toggle, `Ctrl+Enter` to run, and full process-tree cancellation (`Stop`). Prompts are streamed over UTF-8 stdin (never mangled by Windows `.cmd` escaping).
- **Desktop Apps**: Launch, focus, send `New Chat` (`Ctrl+N`), send `Esc` (stop), send prompts via UI Automation + clipboard paste + `SendInput`, read visible window text, and inspect UI controls for Claude Desktop, OpenAI Codex/ChatGPT Desktop, or any open window.
- **History & Jobs**: Inspect all jobs started from the GUI, `agentctl.exe`, or local API. Reload a prompt, copy a session/thread ID, or stop running jobs.
- **Settings & API**: Override executable paths or window title filters, configure the loopback API (`127.0.0.1:47821`) and bearer token, and copy ready-made CLI/API commands.

## Companion CLI (`agentctl.exe`)

When `AgentController.exe` is running, `agentctl.exe` automatically routes commands through the GUI's local loopback API so runs appear live in **History & Jobs**. When the GUI is closed (or with `--direct`), it runs directly in-process.

```powershell
# Check detected CLIs, desktop apps, and API status
.\agentctl.exe status --json

# See what every Claude & Codex chat is currently working on
.\agentctl.exe chats
.\agentctl.exe chats --agent claude --json

# Run Claude Code & OpenAI Codex in parallel
.\agentctl.exe cli --target both --cwd "C:\path\to\project" --prompt "Review this repo" --json

# Run a single agent with safety mode / resume
.\agentctl.exe cli --target claude --mode acceptEdits --continue --prompt "Fix the failing test"
.\agentctl.exe cli --target codex --sandbox workspace-write --prompt "Add unit tests"

# Control desktop apps
.\agentctl.exe desktop list
.\agentctl.exe desktop launch --target claude
.\agentctl.exe desktop send --target claude --prompt "Summarize this file"
.\agentctl.exe desktop read --target codex --json
.\agentctl.exe desktop hotkey --target claude --action new_chat
.\agentctl.exe desktop inspect --target codex
```

## Local HTTP REST API

Bound strictly to `127.0.0.1:47821` (loopback only). Cross-origin browser requests (`Origin` header) are rejected with `403`, and all endpoints except `/api/health` require `X-AgentController-Token` (or `Authorization: Bearer <token>`) matching `data\api_token.txt`.

Settings keeps the token hidden. Quick Commands uses `<your-api-token>` as a placeholder. Use **Copy token** only when you need the real value, and keep it out of screenshots and shared commands. If it was shared, choose **Regenerate** and update clients that use it.

- `GET /api/health`
- `GET /api/status`
- `GET /api/chats?agent=claude|codex&limit=40&includeDesktop=true|false`
- `GET /api/jobs`
- `GET /api/jobs/{id}`
- `POST /api/jobs/{id}/stop`
- `POST /api/cli/run`
- `GET /api/desktop/windows`
- `POST /api/desktop/launch`
- `POST /api/desktop/focus`
- `POST /api/desktop/send`
- `POST /api/desktop/read`
- `POST /api/desktop/hotkey`
- `POST /api/desktop/inspect`

## Rebuilding

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

## Running Verification Tests

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\run_tests.ps1
```

## Desktop Automation Tips

- Keep the target desktop window visible (not minimized on another locked desktop).
- If an app updates its layout and prompts don't land in the input box, click **Inspect UI** on the **Desktop Apps** tab to see the exposed UI Automation controls.
- For headless/automated runs, the CLI tools (`claude` and `codex`) are far more reliable than desktop GUI automation.

## License

Licensed under the [MIT License](LICENSE).
