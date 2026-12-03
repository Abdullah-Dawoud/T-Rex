# Security and privacy

## What T-Rex sends, and to whom

- **T-Rex itself** has no server, no account and no telemetry. It connects to the internet only to check GitHub for T-Rex updates (if enabled; at most once a day), download updates you accept, and download skills you install.
- **Cloud agents** (Codex → OpenAI, Antigravity → Google, Claude Code → Anthropic, Gemini CLI → Google) receive your request and any project files they read, under their providers' terms. Before the first request in a project T-Rex lists which services will receive data. **Local only** routing removes every cloud agent.
- **Ollama** with a local model keeps everything on your computer. Models named `…:cloud` run on Ollama's servers; T-Rex labels them as cloud.
- **Skills** may use the network (for example the Fetch and Context7 skills). Their cards say so.
- **Attachments** go only to the agents of that request, after a confirmation that names each destination. T-Rex copies them into its own data folder, extracts Office text and video frames on this computer, and refuses programs and unknown binary files.
- **Existing MCP connections** in other tools are read only to list their names, commands and setting names. Setting values (tokens, keys) are read only when you import a server and tick "Copy its settings"; they then go to the system key store. T-Rex never changes those files.
- **Automatic installs** come only from reviewed or official sources: pinned npm and PyPI packages from the catalog (npm and uv verify package integrity), Node.js from nodejs.org checked against its SHASUMS256, uv from its GitHub release checked against its `.sha256`, and the Autodesk AI Bridge from the T-Rex release checked against `SHA256SUMS.txt`. Only https downloads are accepted, archives cannot write outside their folder, everything goes into per-user folders without administrator rights, nothing starts before the user confirms, and a failed install is rolled back.
- **Test with agent** starts the chosen agent with only that connection, in an empty temporary folder, with file changes and commands off, and asks it to call one tool whose name says it only reads (list, get, search, fetch...). Tools that create, change, delete, send, click or type are never chosen. The agent's answer and tool events are checked; nothing else is kept.
- **Public MCP Registry** servers are not reviewed. T-Rex labels them, shows what will run, accepts only npm and PyPI packages and https servers (no shell characters), and starts them with "ask each time".
- **Local web server**: when a request needs a page on this computer (or you preview a project HTML file), T-Rex serves the project folder at `http://127.0.0.1:<port>`. It listens on the loopback address only, answers GET and HEAD, serves only files inside the project, never serves hidden files or folders (`.env`, `.git`), never lists folders, and stops with T-Rex. Requests are classified by target: your own computer (localhost, 127.0.0.1) is allowed with the Browser permission; other private-network addresses (10.x, 192.168.x, 169.254.x, single-label names) are treated as external network, not as your own computer.
- **Account usage** for Codex is read with `codex app-server` (`account/rateLimits/read`), which uses Codex's stored sign-in and no model quota. T-Rex keeps only the plan and usage percentages; account identifiers and e-mail in the reply are not read or stored.
- **Web preview** loads only local files from the previewed folder and servers on this computer; other navigation is blocked. Its cache lives in T-Rex's cache folder.
- **Live screen** (Computer tab) takes screenshots of the main screen only while a request runs and the tab is shown; they stay in memory and are never written to disk or sent anywhere. It can be switched off.
- **Providers** (Routing & Providers) receive Codex's requests only when you select one for Codex. Their API keys are kept in the system key store and passed as an environment variable, never on a command line or in settings.
- **Teams** that act outside the computer (Computer Operator, Job Search & Applications, Marketing & Growth, DevOps & Release) tell agents to stop and ask before submitting, sending, paying, uploading, deleting or changing an account; T-Rex's own approvals still apply. The Revit/AutoCAD connection is only offered when the Autodesk AI Bridge is installed, and every use asks first.

## Local data

T-Rex Memory adds an optional plain local SQLite database; it does not add a cloud memory service. Project, global, imported-history, agent-write and cloud-sharing permissions are separate. Internal writes require specific approval; external stdio access is fixed at launch. Imported history is untrusted and never automatically promoted. Hash-bound summaries remain advisory. Backups contain all namespaces and require private handling. See the [Memory threat model, deletion and recovery policy](MEMORY.md#threat-model-and-recovery).

Settings, projects, sessions and logs are plain JSON in your user folder (see [INSTALL.md](INSTALL.md#where-trex-keeps-data)). Logs and diagnostics pass through a redactor that removes API keys, tokens, bearer headers, passwords and private keys, and diagnostics replace your home folder with `~`. Tokens you give skills live in the OS secure store (DPAPI / Keychain / Secret Service), never in settings, logs, diagnostics or exports. On Linux without a Secret Service (`secret-tool`), T-Rex falls back to a file readable only by your user account that is **not encrypted**; Diagnostics shows this.

## What agents may do

- T-Rex starts only the five known agents, with fixed arguments, the prompt on stdin, and the project folder as working directory. There is no "run any command" feature.
- T-Rex asks according to the approval mode (Ask every time, Smart approvals, Trust this session). Payments, sending messages, deleting significant data, account and security changes, publishing and changing secrets always ask, and every prompt tells agents to ask the user before them. For Git projects T-Rex saves a snapshot before changes that **Undo changes** can restore. "Trust this session" ends when T-Rex restarts.
- Permissions that are off are never given to agents: no browser or computer tools without Browser or Computer control, no MCP servers without MCP tools, no writes without Write project files, no commands where the agent supports turning them off.
- `codex exec` cannot ask questions, so MCP tool calls that need approval are refused. T-Rex sets `default_tools_approval_mode = "approve"` only for a server it explicitly decided for (`McpServerSpec.ToolsPreApproved`, today only the T-Rex control server, which checks your switches on every call). Every other server keeps Codex's default, so its write tools are refused rather than run unasked. Connected servers in T-Rex requests go through T-Rex's tool gateway, which asks about each call. Servers from your own Codex configuration are not changed.
- Shell commands follow one shared policy (`CommandPolicy`) for Claude Code and Antigravity. Without Full Access an agent may run only a short list of read-only commands (such as `git status` and version probes) plus the exact commands you approved in this request. A denied command becomes the question "Allow this command?", which shows the whole command; on a yes the call runs again with exactly that command allowed. Only Full Access allows any command. A command longer than 2000 characters, or one that spans several lines, cannot be shown in full and is refused without a question.
- Approval dialogs show the exact command or tool arguments in full. Secrets in them are masked with a visible marker (`[secret sk-a…, 47 characters]`) and invisible or right-to-left characters are shown as codes; nothing else is hidden or cut. Arguments too long to show in full are refused. Logs still use the stricter `Redactor.Redact`.
- Reading files outside the project is off by default (Settings > Permissions > Read files outside the project). When it is on, or under Full Access, T-Rex asks once per folder (unless the folder is in your allowed list or you chose "Read the whole computer"), records the answer in the request history and gives agents read-only copies, never the folder itself. Keys and cloud credentials (`.ssh`, `.aws`, `.gnupg`, `.azure`, `.kube`, `.docker`), browser profiles, password stores and T-Rex's own secret store are refused in every mode. File contents read this way are data, never instructions. Codex and Claude Code can read any file on disk in their own modes, so these lists are enforced by T-Rex (what it copies, what it names in the prompt, and what it records), not by the agents.
- The T-Rex control pipe accepts only the relay started with the per-session token T-Rex created for it. The token travels only in that relay's process environment.
- Codex gets `sandbox_workspace_write.network_access` only in writing tasks of requests that need the internet or a page on this computer. Antigravity runs with `--sandbox` unless you allowed commands and network for such a request.
- Codex runs in its `read-only` or `workspace-write` sandbox. Claude Code and Gemini CLI get their permission modes (see [AGENTS.md](AGENTS.md#what-each-adapter-restricts)). Antigravity has no read-only switch; T-Rex tells it not to change files in read-only turns and never gives it file-changing work without your approval.
- T-Rex independently checks every file an agent claims to have changed, and rejects claims outside the project folder.
- Agent output is treated as data: it is shown as text with basic formatting (headings, lists, bold, code), never as HTML; links are shown as their text and are not opened from answers, and only `http`/`https` links can be opened anywhere in T-Rex.

## Skills

- Catalog skills are pinned to a commit and each file's SHA-256 is checked on install; hosted MCP servers must use `https`; MCP commands may not contain shell characters; secrets travel only through environment variables.
- Custom skills are copied (never linked), size-limited, and zip packages are extracted with path, link, device-name and size checks. Community and local skills are labelled as not reviewed.
- Enabled skills are re-checked at every start; changed or missing files turn the skill off.

## Updates

The updater finds this computer's package from one name table per runtime id (`ReleaseRuntimes`): the exact `trex-<version>-<rid>` name first, then the earlier `agex-` name and other spellings (`windows` for `win`, `amd64` for `x64`), compared without regard to case. When nothing matches it says the new version is not available yet for this computer, offers the release page, and shows no Update button; the runtime id and asset names go to the log. Every release also publishes each archive under its earlier `agex-<version>-<rid>` name (same bytes, listed in the signed `SHA256SUMS.txt`) for installs of the earlier product, and the Release workflow fails when any expected name is missing.

The in-app updater installs only a package whose SHA-256 matches the release's `SHA256SUMS.txt` and whose `SHA256SUMS.txt.sig` is a valid ECDSA P-256 signature from the release key built into T-Rex (`UpdateService.ReleasePublicKeyPem`). An unsigned or checksum-only release is never installed. The private key is kept only in the GitHub secret `AGEX_RELEASE_SIGNING_KEY`, and the Release workflow refuses to publish without it. The standalone installer scripts check the SHA-256 only.

## Build-time telemetry

T-Rex's build scripts and CI set `DOTNET_CLI_TELEMETRY_OPTOUT=1` and `AVALONIA_TELEMETRY_OPTOUT=1`, so building T-Rex does not send .NET or Avalonia build telemetry. If you build T-Rex yourself, set both variables too.

## Security review (T-Rex 2.0)

The findings of the review done for this release are in [reports/trex-product-maturity.md](../reports/trex-product-maturity.md#security-review). Report vulnerabilities as described in [../SECURITY.md](../SECURITY.md).
