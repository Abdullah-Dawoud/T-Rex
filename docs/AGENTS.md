# Agents

An **agent adapter** connects T-Rex to one AI agent through that agent's documented non-interactive interface. T-Rex never runs arbitrary commands: each adapter builds a fixed command line, sends the prompt on stdin (never as an argument), and reads the agent's structured output.

## Supported agents

| Agent | Adapter | Interface used | Can | Stability | Where data goes |
| --- | --- | --- | --- | --- | --- |
| Codex CLI (OpenAI) | `codex` | `codex exec --json -o <file> -` | read, edit (only when allowed: `workspace-write` sandbox), commands, review, tests, planning, MCP, skills | Stable | OpenAI cloud |
| Antigravity CLI (Google) | `antigravity` | `agy --input-format stream-json --output-format stream-json --sandbox` | read, edit, commands, web, browser, review, tests, planning, images, documents, skills | Stable | Google cloud |
| Claude Code (Anthropic) | `claude-code` | `claude -p --output-format stream-json` | read, edit (`acceptEdits`), commands, web, review, tests, planning, MCP, skills | Beta | Anthropic cloud |
| Gemini CLI (Google) | `gemini-cli` | `gemini --output-format json --approval-mode …` | read, edit, commands, web, review, planning, documents | Beta | Google cloud |
| OpenCode | `opencode` | `opencode run --format json [--model provider/model] [--auto \| --agent plan] [--file …]`, prompt on stdin | read, edit (`--auto`; read-only turns use its built-in `plan` agent), commands, web, review, tests, planning, documents | Beta (run for real with its free model) | Depends on the model: `ollama/…` stays on this computer, `opencode/…` goes to OpenCode Zen, others to that provider |
| Ollama | `ollama` | `http://127.0.0.1:11434/api/chat` (or `OLLAMA_HOST`) | text answers, planning, review; with a tool-capable model also list, read and edit project files (no commands) | Beta | This computer; models named `…:cloud` / `…-cloud` run on Ollama's servers and are shown as cloud |

**Ollama and files.** A model that reports the `tools` capability gets four tools that T-Rex runs itself: `list_files`, `read_file`, `write_file` and `replace_text`. They stay inside the project folder, do not follow links, and do not open hidden files, `node_modules`, `*.pem` or `*.key`. Writing tools are offered only when the run may change files. There is no delete or command tool. For these runs T-Rex asks Ollama for a 16,384-token context (or the context window you set). Small models make mistakes: check the changed files.

"Stable" adapters were run against the real agents during T-Rex's own testing (see the local report `reports/trex-product-maturity.md`, which is not in the repository). "Beta" adapters follow the tools' documented flags and pass T-Rex's protocol tests with simulated agents, but were not exercised with a real signed-in account here (Ollama was exercised with a real local model).

Evaluated and not integrated yet: GitHub Copilot CLI and Aider (their non-interactive modes print plain text, so T-Rex cannot reliably tell steps, results and failures apart), Cursor Agent CLI and Qwen Code (not evaluated in depth). They appear under *Other tools* with **Learn more** and **Request integration**. Editors (VS Code, Cursor, Windsurf, Antigravity IDE, Zed and others) get **Open project** and **Use as preferred editor**; T-Rex only starts them with the folder or file, it does not control them.

Codex can optionally be pointed at another OpenAI-compatible endpoint (**Routing & Providers**): Ollama or LM Studio on this computer, OmniRoute, OpenRouter or your own. T-Rex passes it with `-c model_provider=…` (Responses API) and the key, if any, only as an environment variable. Nothing is routed through a provider until you pick it for Codex.

T-Rex can install Codex, Claude Code, Gemini CLI and OpenCode from their official npm packages after you confirm, shows the official instructions for Antigravity and Ollama, and opens each agent's own sign-in. It never sees passwords, never installs during the first-run scan, and never changes an agent's own configuration. Sources, sign-in checks and model discovery per agent: [AGENT_INSTALLATION.md](AGENT_INSTALLATION.md).

### What each adapter restricts

T-Rex does not narrow the agents on its own: it never passes a deny list, and the kind of request (chat, question, plan, build or review) never moves an agent to a read-only or no-shell mode. It passes each agent's own permission flags for the access level (Settings, per agent; Full under Full Access):

| Level | Codex | Antigravity | Claude Code | Gemini CLI |
| --- | --- | --- | --- | --- |
| Standard | `--sandbox workspace-write` | agy's default mode, session allow rules for its file tools and the shared command list | `--permission-mode acceptEdits`, the shared command list pre-approved | `--approval-mode auto_edit` |
| Extended | `--sandbox workspace-write` with network | `--mode auto`, any command | `acceptEdits`, any command pre-approved | `auto_edit` |
| Full (and Full Access) | `--sandbox danger-full-access`, connected tools approved | `--mode auto`, any command | `--permission-mode bypassPermissions` | `--approval-mode yolo` |

A switch the user turned off reaches the agent as that agent's own setting, at every level:

| Switch off | Codex | Antigravity | Claude Code | Gemini CLI | OpenCode |
| --- | --- | --- | --- | --- | --- |
| Write project files, a read-only project or department, or the agent's **Can change files** | `--sandbox read-only` | default mode, no file-tool allow rules | `--permission-mode default` (edits are refused in print mode) | `--approval-mode default` | `--agent plan` for a read-only turn; `edit` refused by `OPENCODE_PERMISSION` |
| Run commands (without Full Access) | `-c features.shell_tool=false` | default mode, no command allow rules | no command pre-approved, never `bypassPermissions` | never `yolo` | `OPENCODE_PERMISSION` rule `bash: {"*": "deny"}`, merged after the user's and the project's config, so no `opencode.json` can re-allow it |
| MCP tools (without Full Access) | no T-Rex servers; servers in Codex's own configuration unchanged | no T-Rex servers; its own configuration unchanged | `--strict-mcp-config`: no servers from Claude Code's own settings either | no T-Rex servers; its own configuration unchanged | no T-Rex servers; its own configuration unchanged |

A crash-recovery inspection is also read-only. It uses an agent that can enforce it (Codex `--sandbox read-only` with the shell off), so that recovery never replays a write.

### Usage and cost

T-Rex shows token counts and cost only as the agent reports them: Codex (tokens per turn), Antigravity (tokens per step), Claude Code (tokens and `total_cost_usd`), Gemini CLI (tokens per model), Ollama (prompt and output tokens, cost 0 for local models). Anything not reported is shown as "not reported"; T-Rex never estimates.

## Discovery

T-Rex looks for tools in this order: an explicit override (`TREX_<ID>_PATH`, for example `TREX_CODEX_PATH`), the commands on your PATH (on macOS/Linux also the PATH of your login shell, because apps started from the Dock or a menu get a shorter one), then known install folders. It never crawls the disk. Supported adapters get one bounded health check (`--version`, or `/api/version` for Ollama) and a quota-free sign-in check (`codex login status`, local markers for Claude Code and Gemini CLI; `agy models` only on request). Model lists come from the agents themselves (`codex debug models`, `agy models`, Ollama `/api/tags`) and are cached for 12 hours. No prompt is ever sent to a model for these checks. Versions of other tools come from file metadata or `package.json`.

The Agents page combines both checks into one state: Ready, Sign-in required, Not working, Not installed, Not available on this system, or Detected - not integrated, with only the actions that apply (Install, Sign in, Check sign-in, Test connection, Refresh models, Retry detection).

Statuses:

| Status | Meaning |
| --- | --- |
| Ready (`SUPPORTED`) | Adapter available, installed, health check passed. |
| Available (`AVAILABLE`) | Installed, not checked yet. |
| Not installed (`NOT_INSTALLED`) | Adapter available, tool not found. |
| Detected — not integrated (`DETECTED_UNSUPPORTED`) | Tool found; T-Rex has no adapter for it. |
| Not available on this system (`PLATFORM_UNSUPPORTED`) | The tool does not exist for this OS (for example Visual Studio on macOS). |
| Sign-in required (`AUTH_REQUIRED`) | Installed, but the agent reported it is not signed in. |
| Not working (`BROKEN`) | Installed, health check failed (the reason is shown). |
| Unknown | Not scanned yet. |

Detected, not integrated today: OpenCode, GitHub Copilot CLI, Cursor Agent CLI, Aider, Qwen Code; editors VS Code, Cursor, Windsurf, Antigravity IDE, Visual Studio (Windows only), JetBrains IDEs, Zed. Editors are never treated as agents; Projects offers "Open in <editor>" for VS Code, Cursor, Windsurf and Zed. Tools: Git, Node.js (npx), uv (uvx), Docker. MCP servers configured for Codex, Claude Desktop, VS Code, Cursor or Gemini CLI are listed by name only; their files are read, never changed.

## Health and fallback

If an agent fails to start or is not signed in, T-Rex stops using it for 5 minutes (two ordinary failures in a row do the same). Before a task starts, T-Rex checks the assigned agent; if it is unavailable, the task moves once to another enabled agent that can do it (an agent that can edit files, if the task changes files). A call that fails before doing meaningful work is retried once on another agent. Every switch is shown in the timeline and the result says whether it recovered.

## Leader

The leader plans and reviews. **Automatic** picks the first enabled agent that can plan, preferring agents that can read files. You can fix the leader in Agents → How work is shared. If the team holds only Ollama or other text-only agents, T-Rex skips planning, because small local models do not follow the planning protocol reliably. A change request then becomes one task for a tool-capable local model, with the usual write approval, Git snapshot and change list; any other request gets a direct answer.

## Adding an adapter

See [DEVELOPMENT.md](DEVELOPMENT.md#adding-an-agent-adapter). Add an adapter only for an agent with a documented, non-interactive interface that takes the prompt on stdin or through an API and returns a final result reliably.
