# Changelog

## 3.3.0

Agents remember the chat and use fewer tokens, you see everything that is running, and answers are easier to read.

**One request, one session**

- Ordinary work is planned, done and checked by one agent in one run instead of several that each start from nothing. In our test with a small file this took about half the tokens.
- An agent uses T-Rex's own tools directly, and waits inside its run for your yes or your answer. It no longer ends and starts again.
- A plan in an unexpected form no longer ends a request. T-Rex reads what it can, and otherwise the same agent does the work without a plan.

**Agents remember the chat**

- Every agent that works for you knows the earlier conversation: the last answer nearly whole, what you chose and the files that were made.
- A request you stopped leaves a record. Ask "did it download?" and the next agent knows what ran, how it ended and where things were installed, without starting over.
- "Yes" after an offer is a go-ahead, and "don't do anything yet" is a question.

**See what is running**

- Commands that are running show in the chat and in the Terminal, with their time, last line and a Stop button for that command alone.
- Files an agent downloads show on the Downloads page with size, speed and time left (Windows).
- A long download is no longer ended for being quiet. A program that does nothing still is.

**While an agent works**

- "Send now" gives your message to the agent that is working, and it stays in the chat where you sent it.
- Edit a message where it stands: the same chat goes on from there, and files made after it go back when T-Rex has a copy of them.

**Answers that are easy to read**

- Tables fit the window: they wrap or become cards, and never scroll sideways.
- Answers can show figures, steps, charts and cards.
- "Technical details" is now a short list of what was done, in plain words. A request that could not finish says why, and what to do.
- Changes shows your files. An installed library is one line with a link, not thousands of files.

**A library of free tools**

- Agents can search about 2,500 free tools, services and models, and 20 ready combinations of them. It costs nothing until it is searched, and the agent decides what to use.

**Spino**

- The words you say and the answer show live on the voice page and at the floating ball, and stay in view as they grow. The box for words is larger.
- Models that run on this computer with Ollama are called directly, with enough room for Spino's tools.
- An app that asks something before it closes, such as saving changes, is no longer reported as closed.

**Writing**

- Messages that mix right-to-left and left-to-right text keep the caret and the words in their place.

## 3.2.0

Spino builds inside programs directly, uses your connected services and reads the screen much faster; finished work is no longer called a failure.

**Sizes, and what this computer can do**

- Every tool, program, skill and agent says its size before it is installed: on its card, in the install dialog and to an agent that asks for it.
- T-Rex knows the processor, memory, graphics card and free space of the computer. It says whether a tool runs well, runs slowly, has no room or is too heavy, why, and which lighter tool does the job.
- An install that has no room is not started. One that is too heavy or slow asks first, with the lighter tool a press away.

**One place to find a skill or tool**

- An agent can say what it needs, before it plans or in the middle of the work, and gets at most six answers from every skill, connection and program here or in the library: the light, free and installed ones first.
- It can read one skill's instructions, or install a missing tool, in the middle of the work. Installing still goes through the one install dialog unless Full Access is on.
- Agents are told to use the smallest thing that does the job, and nothing extra for a small request.
- New in the library: yt-dlp, faster-whisper, MarkItDown, Docling, Trafilatura and OpenCLI.

**Models and agents**

- Model lists are read fresh in every agent. OpenCode 1 and OpenCode 2 both load the newest list, and T-Rex installs OpenCode 2.
- Agents shows when a newer version of an agent is out, with its size, and updates it with a press.
- Spino uses the same fresh list as the rest of T-Rex, and says when the model you chose is no longer offered.

**Work that was finished counts as finished**

- A step that goes on from a file an earlier step made is no longer called a failure. A file somebody else changed meanwhile is still noticed.
- An empty log or package marker no longer fails a step.
- A program an agent opened for you stays open when the agent is done. What it left running without a window still ends.
- A plan that says "none" where a list should be empty is taken as meant, instead of being made again.

**Spino**

- Models from OpenCode think briefly, as Claude and Codex already did, so they act sooner.
- When nothing is chosen, Spino takes a quick free model online instead of a small one on the computer that can't use its tools.
- A connection that drops before anything was done is started again and the request goes on by itself. A job that ends without a word is no longer called a failure.
- Revit: Spino builds inside it directly, as it already did in Blender. Walls, floors, roofs, doors, views and a realistic 3D view come from one step, with no menus, no mouse and no guessing. Each step is one Undo; a mistake changes nothing and says its line. A small helper is set up once, after your yes (Revit 2021 to 2027).
- Spino uses the services connected to T-Rex (MCP servers). It asks once before it uses a service, and again before anything is sent, deleted or paid.
- New in the library: Canva's and Higgsfield's own services, reached by signing in.
- Words an app only draws (Blender, Revit, games, pictures) are read with Windows' own text recognition, offline, and pressed exactly where they are. For what has no words, Spino looks at a picture of the window and presses the place in it.
- A window that doesn't answer no longer holds Spino up: it is noticed in milliseconds, where a look could wait nine seconds.
- A warning or an update window in the way is noticed at once, named with its buttons, and answered. What would discard work or delete still waits for you.
- Guides for Revit, Photoshop, Canva and Higgsfield.
- New in Settings, Spino: "Check Spino" tests everything it needs, says exactly what is wrong and gives a report to copy. It only looks; it presses and types nothing.

## 3.1.0

Spino is much faster and surer, model lists stay current, and leftovers of the earlier product are gone.

**Spino: speed**

- Several steps go in one call, and each result brings what changed on the screen: a job of many steps needs a few answers of the model, not one per step. The screen is read once, at the end of the chain.
- An agent Spino uses (Claude Code, Codex or OpenCode) stays running, so a request starts at once. Answers show and are heard as they are written.
- WhatsApp: a message or a look at a chat is one step. Spino takes the saved contact first, exactly as it is saved, else finds the person in WhatsApp.
- Apps that are a web page inside a Windows frame (WhatsApp among them) are read in milliseconds; each look used to hang for five seconds and bring nothing.
- A long command goes on by itself while Spino works on. Opening a program from a command no longer waits for that program to close.

**Spino: what it can do**

- Any program on the disk opens by name, also one that is not in the Start menu.
- Blender: Spino builds straight in its open window. It draws pictures and shapes on the page of a drawing app.
- Sound, brightness and dark mode change in one step, and windows open on or move to the screen you name.
- Files of a chat folder (PDF, Word, PowerPoint, Excel, text) are read without opening anything on the screen.
- New in Settings, Spino, Running: "How Spino works". Fastest works behind the scenes; the other lets you watch it use the mouse and keyboard.
- Spino has a pointer of its own. It stays where Spino works, on every screen, and your mouse stays yours.
- The commands Spino runs, with their output live, are in the Terminal of the side panel. The panel never opens for them by itself.

**Spino: safety**

- Closing the voice chat ends everything at once: the request, also one that is still starting, every command still running with all it started, and Spino's pointer.
- What you say while Spino works reaches it at its next step, also in the middle of a long command or a chain of steps.
- Before it writes a message, Spino checks that the right chat is open and keeps what you had typed there. Send sends exactly the message on the card.
- A chain of steps stops at the first one that failed, needs your yes or is not finished yet.
- Commands that delete ask first, key files are never read out, and code sent to Blender cannot reach files or the network.
- When a free service reaches its short limit, Spino waits it out or uses its backup model.

**T-Rex**

- New models appear at once: the lists are refreshed at start, when a list is opened, every few hours, and when an agent is updated. New ones carry a "New" mark for a week.
- One look for the agents' circles on both sides. Folders can be renamed, and take dropped files.
- The "Modified" mark stays on one line in the list of changes, and a card in Tools no longer has two "Details" buttons.

**Upgrading**

- Settings, chats, keys and projects stay.
- An install of the product T-Rex grew out of can no longer update itself. Install T-Rex once; it reads the data saved there.
- macOS asks for its permissions (microphone, files) once more, because the app has a new identifier.

## 3.0.0

T-Rex and Spino in one app, a new interface, and an install that is one file.

**Install**

- Windows: `T-Rex-Setup.exe`. Open it and T-Rex is installed and started. The one-line command is short now: `irm https://raw.githubusercontent.com/Abdullah-Dawoud/T-Rex/main/install.ps1 | iex`.
- The Windows package carries everything Spino needs (Python, its tools and the offline wake word model); nothing else has to be installed.
- T-Rex is listed in Windows' Installed apps and can be removed there. The first install adds a desktop shortcut.

**Spino**

- Spino is the second side of T-Rex: full control of the computer by voice or text. See [SPINO.md](SPINO.md).
- It works in its own window, on any screen, while you use yours; the real mouse is borrowed only when an app accepts nothing else.
- Forms are read and filled in one step, files and commands go through a hidden terminal, and results are checked on screen.
- Anything that sends, deletes or pushes waits for your yes; dangerous commands are always refused; passwords are never typed.
- Spino uses the browser and apps you already have. The side panel opens only when you ask for it.
- Its instructions to the model are a third shorter with every rule kept, so each step costs fewer tokens and starts sooner.
- Spino and T-Rex hand work to each other, and ask you first: Spino can offer a big job to the team, and an agent can offer Spino a step on the screen.

**Interface**

- One sidebar for both sides, with a switch at the top. Spino has no separate side panel any more.
- The sidebar's pages stand two to a row, so the chats get the room. Each chat is one line with its time, grouped by day.
- The sidebar, the side panel and the message box share the page's own colour.
- A finished answer comes first; its time, tokens and steps are one line under it that opens when you want it.
- Settings: one title per section, each group in its own card, and one row per agent.
- The side panel's browser searches or opens an address from the same box.
- Chats, the header, the composer, Settings, Tools, Skills, AI Team, Teams, Projects, Memory and Activity are laid out again: less repeated text, one place for each action.
- The graph fills the space it has, its legend is never cut, and the side panel's tabs always fit.
- The Tools page opens in about a second; a scan in progress used to redraw it for up to a minute.
- Right-to-left lines end on the correct side.

**Library**

- Nine small, free tools that work offline install in one step, at exact versions: ast-grep, fd, jq, DuckDB, Typst, Pandoc, uv, Ruff and Gitleaks. RTK and llmfit install in one step too.
- Five more engineering skills: frontend engineering, performance, code simplification, API design and observability.
- Search also looks at what a tool is for and what it works with, and shows matches in the name first.

**Teams and reliability**

- A long team job no longer stops with "Reported token budget exhausted" after a few tasks: tokens an agent rereads from its provider's cache are not counted as new.
- Chat files of Spino are locked while they are written, a failed sign-in check is not repeated in a loop, and an old update package is deleted after the update.

## 2.10.0

- The side panel, terminal and Preview tabs belong to each chat; the graph opens once when an agent makes a plan. One graph circle per agent per chat.
- Dictation uses the speech engine of Edge or Chrome on every system, so other languages work without Windows dictation settings. Enter while dictating finishes it and sends.
- When an agent is running and you send a message, T-Rex asks: send now or after it finishes.
- The agent drives the browser panel with its own tools (look, click, type, key, scroll) and a visible cursor shows what it is doing.
- Words of a request no longer choose tools, a browser, a program or computer control: the agent decides. The network switch is yours alone.
- The tool gateway stops a repeated identical call and asks for the final answer. A planner reply with no JSON is taken as its answer instead of paying for a repair call; the planner is told to plan only.
- Full Access is a switch of each chat: a trusted folder no longer turns it on in a new chat. A planner question that is only a permission request no longer ends the run.
- The Skills button counts only skills that can reach the agent, and a skill that cannot is reported.
- Agents that are not installed are not listed; Hermes is offered as a manual install.
- A new release shows a toast once per version and a button above Settings until installed; the check repeats every six hours while T-Rex is open.

- The built-in Whisper speech model is gone: it no longer ships in the app packages (190 MB smaller) and nothing is downloaded. Dictation uses the browser speech engine
  (see above); the microphone button is hidden when there is no microphone or no browser.
  Earlier entries below about the bundled model no longer apply.
- The skills strip and the skill tokens in the message box are gone; skills are still picked from the Skills button or with "/".
- Light in the graph runs only while something is being read or written: into the agent for a read, out of it for a write.
- Files and Changes work in a chat without a project and show the whole conversation, not only the last reply. A reply to a
  question records the files it wrote, and a file it names can be previewed. Skills are listed as active only when chosen or used.
- The graph folds four or more similar tools or files of one agent or task into a counted symbol that opens on press, draws what
  each symbol is inside it, and shows light moving along connections in use. A closed inspector stays closed until you press.
- Full Access reaches agents in a chat without a project, stays on that chat after a restart, and leaving a folder no longer ends it in
  every other chat. Turning it on during a run applies from the next agent call.
- An approval card shows every answer as a button, including "Always allow this command" (that exact line, kept in settings).
- A run cut off because T-Rex closed has a Continue button. Installed skills are open to every step as optional help.
- Sending while a task runs takes one press. Claude Code receives the message during its call; other agents get it with their next step.
- Agents and models can be changed while a task runs. Running steps finish; later steps use the new team.
- A request you stopped has a Continue button, and an agent card stays open while you change things in it.
- Agents get short, optional advice on working fast, and the planner is told it may combine several skills and tools for one step.
- The planner can now choose a hosted tool from T-Rex's catalog that needs no account (for example DeepWiki or Microsoft Learn)
  and is not installed yet. T-Rex asks first and names the address it connects to. Local only, a local-first team, or MCP or
  network switched off keeps these tools out. A tool that starts a program on this computer is never offered this way.
- Sculta is in the library: a 3D modeling program that builds watertight models from a short script and exports .glb, .step, .stl,
  .obj, .3mf, .svg or a four-view .png without Blender or a GPU. It arrives as three things that share one download: the program, its
  MCP server (four tools: eval, inspect, tx, export) and its agent skill. The npm package forma-3d is the same project under its
  former name and is now deprecated in favour of sculta-3d. Its licence is GPL-3.0-or-later, so T-Rex installs the published package
  and never copies its source into the app.
- The one-command install shows download progress, retries a dropped connection and resumes; Linux falls back to wget when curl is missing.

## 2.9.1

- A backup model missing from its agent's model list is not used, and T-Rex says so at startup.
- Agents are told the script a non-Latin request is written in, so it is not read as another language.
- T-Rex records which given skills show up in what the agent did, and says when a chosen skill left no trace.
- The test suites pass on a developer machine with the agents installed, the capability graph reads Windows paths on every system, and the release script reads zip archives on the Windows build machine.

## 2.9.0

- The planner is offered the whole library in every team mode, including skills from T-Rex's catalog that are not installed yet. A chosen catalog skill is installed after one question, from its pinned and checksummed source, and reaches the step that needs it.
- A dropped provider connection is retried on the same agent, a step waits for its only agent to come back instead of not starting, and when nobody on the team can continue T-Rex offers to enable another agent that is already set up.
- Work requests in more languages are planned instead of answered directly, and the prompts T-Rex adds for agents are shorter.
- Seven verified MCP servers were added to the catalog, and disconnecting a tool forgets its saved sign-in.
- Home shows compact agent circles, quieter live activity, and one line per plan step.

## 2.8.0

- A provider that answered and then failed is no longer reported as "could not start". The decision reads the stage and failure code the adapter records instead of an event that can arrive late, so an OpenCode run that answered and then hit a rate limit ends as Failed. A command line that never got a reply, and a provider that needs a sign-in, still end as "could not start". Codex, Gemini CLI, Claude Code and Hermes record no stage, so their runs keep the older, imprecise wording.
- A plain "You must sign in to continue" is recognised as a sign-in problem, and a 403 is no longer one.
- A run no longer reports itself complete when it wrote nothing, and an OpenCode run cannot report success its evidence does not support.
- The reader that collects a program's output measures its quiet window from the exit rather than from the last byte a reader observed. Correct by reading; the intermittent empty-output loss under load is not claimed as fixed.
- Installed skills reach Hermes, Gemini CLI and OpenCode, and each request records which skills went to which agent. The Skills strips read that record: the pre-run strip and the running strip, with mid-run switching off only and pinning unchanged.
- The project returns to the MIT License. This release is unsigned: no Windows certificate and no Apple Developer ID, and none is planned.

## 2.7.0

- The catalog checks can be run by hand from a terminal, and the catalog now says what a version pin means: the pin is the exact version
  T-Rex starts, not a floor, so a package that has published something newer is reported rather than failed. An entry fails only when its
  pinned version can no longer be installed, or when its licence or README no longer matches what the catalog records. Run them with
  `python3 tools/validate-mcp-catalog.py`, `python3 tools/audit-mcp-catalog.py` and `python3 tools/verify-mcp-catalog.py`, or with
  `python3 tools/check-catalogues.py` to run all three and print one pass or fail line. Nothing in the build calls them yet.
- Tools has a **Catalog** tab that gathers the free, open-source MCP servers T-Rex can set up, grouped by the program a person actually uses (Revit, AutoCAD, Blender, FreeCAD, Fusion 360, SOLIDWORKS, Inkscape, QGIS, Godot, Google Workspace (Gmail, Drive, Calendar, Docs), GitHub, Notion, browsers, Windows desktop, Jira, GitLab, Obsidian, PostgreSQL, SQLite, MySQL, MongoDB, Redis, Docker, Kubernetes, Terraform, PDF, Word, Excel, draw.io, files, Git, YouTube, and more). It reads both catalogs: 37 servers verified for this page, plus the free MCP entries the skill catalog already carried, each server shown once however many catalogs name it. Servers that need a paid plan or a key you buy stay in the skill catalog and are not offered here. Every entry this page adds is pinned to a package version and carries its repository commit, licence file and SHA-256; `tools/verify-mcp-catalog.py` re-checks them, and an entry that fails is dropped at load. Adding one is a single action: install, key, connect, test.
- Connecting a tool asks for every setting it declares in the same dialog, so a server that needs an address, a user and a token is still one action instead of one it cannot finish.
- Dictation uses the speech recognition the operating system already has where it covers the chosen language: on Windows, the built-in recognizer when one is installed for that language. Otherwise it uses the local Whisper model. The choice is automatic and has no setting.
- The speech model now ships inside the app instead of being downloaded on first use: the more accurate small model (190 MB on disk instead of 148 MB), so dictation works on a machine that has never been online. A copy of the old downloaded model is removed the first time dictation runs.
- Dictation starts in the chosen language instead of detecting it, which misread short phrases. Switching is one click in the dictation bar.
- Speech is cut into phrases before it is recognised, the recording is levelled before the silence check instead of after it, and recognition runs with beam search and a temperature fallback, so a doubtful phrase stops turning into an invented sentence.
- A speech model file of the wrong length is refused with a clear message instead of failing during recognition.

## 2.6.16

- The app is the same as 2.6.15. A test that could fail at random on Windows build machines is fixed.

## 2.6.15

- Ollama models with tool support can now list, read and edit files in the project, with the same write switches, approvals, snapshot and change list as other agents. They cannot run commands or delete files. Another agent still plans and takes over from failed work when the team has one.
- Ollama models now receive the skills you select.
- The Ollama app no longer has to be open: T-Rex starts the local Ollama server when it needs it.

## 2.6.14

- A switch you turn off (project writes, Run commands, Read files, MCP tools, Browser, Network) now reaches the agent or tool it describes, also during a run. Turning Full Access off ends it for the project and for background runs.
- Approvals show what they cover: script arguments and memory writes are shown before you answer, Enter answers "Don't allow", and a background request asks in its own chat.
- Secrets and files: each connected server keeps its own secret, the control bridge token stays out of project files, agent sign-in files are protected from outside reads, and preview and outside reads no longer follow links out of allowed folders. On macOS and Linux, T-Rex data and logs are readable only by you.
- Git projects: preparing a request, viewing a diff and the safety snapshot run no repository-configured program, filter or hook. Graphify and the skill scanner install from hash-pinned locks.
- Requests and recovery: clearer handling of failed or refused agents, plan limits, reviews and retries. Recovery modes do what they say, an allowed command continues the call instead of replaying it, and writes that need inspection are not forgotten.
- Stability and speed: large output, large files and oversized server responses no longer exhaust memory; progress saves, history search, project folder reads and several pages no longer slow the window down.
- Interface: many fixes on the Home, Teams, Skills, Connections, Memory, preview and terminal pages, including confirmations before deleting a team or uninstalling an integration, and messages where a button did nothing.
- Releases and installer: signing fails loudly when credentials are missing, publisher signatures are verified and listed, ARM64 smoke tests block a release, and PATH edits keep your variable references.

## 2.6.13

- Agents are no longer narrowed by T-Rex. Claude Code gets no `--disallowedTools` (file tools, `Task`/`Agent`, `Bash` or unapproved tool servers); Codex never runs in `read-only` or with `features.shell_tool=false`; Antigravity is never forced into `--sandbox` or `accept-edits`; Gemini CLI is never put in its asking mode. Chat, questions and plans are not read-only runs.
- Full Access grants shell commands, project writes, connected tool servers, network, the T-Rex control bridge and production tools without further switches, in every chat, question, plan and build, and runs every agent at its Full level (Codex `danger-full-access`, Claude Code `bypassPermissions`, Antigravity `--mode auto`, Gemini CLI `yolo`). Payments, credentials and publishing still ask. A missing production tool such as Blender is installed instead of stopping the request.
- Prompts give guidance instead of stating limits the agent does not have. The T-Rex workspace MCP is an extra next to the agent's own tools.
- The only read-only run is a crash-recovery inspection (Codex `--sandbox read-only`), so that recovery never replays a write.
- `trex` and `T-Rex` open the app: the installer always puts the install folder on the user PATH (`-NoPath` opts out); a release folder unpacked by hand adds itself on first start; `trex` finds the app in the install folder when it is not beside it, and otherwise prints how to reinstall. On macOS and Linux the installer links `trex` and `T-Rex` for custom locations too, replaces a stale link, and adds `~/.local/bin` to the shell profile when it is missing.

## 2.6.12

- Updates: "Restart to update" in Settings downloads and verifies the update, closes T-Rex, installs and starts the new version. The installer comes from the release being installed and is checked against the signed `SHA256SUMS.txt`; the script on disk is used only when a release has none. Desktop updates are enabled again.
- The installer writes a log (`logs/update-<version>.log`) and `update-result.json`. It keeps the previous version until the new one answers `trex version` and its window reports that it is ready; on any failure it puts the previous version back, starts it again, and T-Rex shows the failed step, the reason, the log path and the download page. A previous version that cannot be removed yet no longer fails the update; it is removed on a later start.
- The installer closes only processes running from the install folder (by exact path), says which process would not close, and broadcasts PATH changes so new terminals find `trex`. Only exact, owned T-Rex folders are removed from PATH.
- Installs made under the earlier name can update again, and move themselves to T-Rex's own folder.
- The update screen states what the signature check found ("Signature verified ...") instead of a fixed sentence; a release whose signature does not match is not offered.
- The same changes apply to `trex-install.sh` on macOS and Linux (log, result file, rollback, relaunch, health check).
- Agent access (Settings > Approvals and permissions): Codex, Claude Code and Antigravity each get a level, Standard (the default), Extended or Full. A higher level passes the agent's own documented permission flags (for example `--sandbox danger-full-access`, `--permission-mode bypassPermissions`, `--mode auto` without `--sandbox`) after a confirmation that names the exact flags. It applies only to calls that may change files, is recorded with its time in `access-grants.jsonl`, can be turned off at any time, and is shown in the request header while active. T-Rex's own tools keep their approvals: no flag that approves connected tool calls is used, and under Claude Code's bypass mode every connected server T-Rex has not approved is denied by name. When the agent refuses a level (for example an organization policy), T-Rex shows its reason and runs one level lower.
- The installer no longer depends on PowerShell commands that are missing when Windows PowerShell is started from PowerShell 7 (hashes and zip extraction use .NET), and the updater starts it without an inherited module path. On Linux and macOS, starting T-Rex again while it runs brings the open window forward reliably.
- CI: the Windows sign-in terminal test no longer times out: the terminal's shell setup no longer starts the C# compiler (`Add-Type`) and no longer scans every installed module.

## 2.6.11

- Catalog installs are pinned to exact content: pip uses `--require-hashes` with shipped requirements files, npm uses a shipped package-lock with `npm ci --ignore-scripts`, winget installs an exact version, and agent skills a full commit. The definition hash is a hash of what is installed, and an install fails on a mismatch.
- Shell commands follow one shared allowlist for Claude Code and Antigravity. Without Full Access only read-only commands and commands you approve run; a denied command is asked about, shown in full, and on a yes the call runs again. Claude Code no longer gets a bare `--allowedTools Bash`.
- Approvals show the whole command or tool arguments. Secrets are masked visibly and nothing else is cut; arguments too long to show are refused. More key formats are masked in logs (Stripe, GitLab, Google OAuth, Slack app, AWS session, Hugging Face, npm, PyPI, Groq, xAI, Perplexity, Replicate, OpenRouter, DigitalOcean, SendGrid, JWT).
- Reading files outside the project: a new permission (off by default), an allowed-folders list and a separate "Read the whole computer" choice. T-Rex asks once per folder, records the answer and gives agents read-only copies. Keys, credentials, browser profiles, password stores and T-Rex's secret store are always refused.
- Updates: the repository name is `Abdullah-Dawoud/T-rex` everywhere. The updater matches packages from one table per runtime id and says plainly when the new version is not yet available for this computer, with the download page.
- Sign-in: Claude Code's and Codex's sign-in, sign-in check and runs share one environment, so a sign-in is saved where it is read. T-Rex warns when `ANTHROPIC_API_KEY` overrides the Claude Code sign-in and offers an optional long-lived token (`claude setup-token`) kept only in the secure store.
- Codex approves MCP tools only for servers T-Rex explicitly decided for. The MCP tools switch also covers browser and computer tool servers. The control pipe requires a per-session token. The recovery page offers only the choices T-Rex honours.

## 2.6.10

- Connected tools are deny-by-default. A server's tool names and descriptions no longer decide whether a call is asked about (names such as `transferFunds`, `deleteRecord` or `t_7` used to run without a question). Only T-Rex's own resource reads and reviewed read-only tools of servers T-Rex created run without a question. Every other call asks with the exact server, tool, arguments and server fingerprint, and the approval is checked again just before the call. A repeated identical call reuses its recorded result; changed arguments ask again.
- The Full Access control bridge honours the Browser, Network and Run commands switches at every call and again at the operation. Opening an address on another computer needs Network. The terminal tool also needs the command policy and Full Access. Installs requested through the bridge need Network.
- Agents can no longer enable a skill (the `skill_enable` bridge tool is removed). Enabling a skill stays the user's choice in Skills.
- "Test with agent" calls a tool automatically only when it is on T-Rex's reviewed list; any other test call is shown to the user first.
- The one-command installers verify the ECDSA signature of `SHA256SUMS.txt` before trusting a checksum, like the in-app updater. An install to a custom folder no longer removes an older installation in the default folder.
- CI: the install check waits up to 40 minutes for the release packages, which take about 18 minutes to publish.

## 2.6.9

- Work share is removed: the slider, the per-agent share fields, the Custom routing preset and the share setting. Consumption and confidence decide routing. An old Custom preset is read as Automatic.
- Approvals: every action has one category (internal and reversible, external, irreversible, financial). Only the last three prompt; reversible work inside the project, such as reading or a file change T-Rex can undo, runs without a question (an explicit ask-every-time rule still applies). One approval object carries the category, a one-line summary and the exact action.
- Installs: one pipeline. A catalog install is silent under Full Access. An external install (a GitHub skill folder, or any other source) is never silent: one dialog shows what, the clickable repository link, the pinned commit or version, the SHA-256 content hash and what it may run, with Allow, Deny and Always allow for this project. Content is pinned and hashed before the dialog and checked again after the install (a mismatch is refused and removed). Each install is recorded with source, pin and hash, can be uninstalled and is audited. Agents can only request installs (tool_install, install_request); they cannot perform them.
- Auto and Full Access are two independent axes with one explanation each. Full Access is one policy object with an enumerated list of effects (routine approvals, shell commands, provider workspace mode, production runtimes, skill consent, catalog installs); every former scattered check asks it. Auto no longer grants skill consent, and Full Access never changes selection. Per-agent token and retry differences are adapter data instead of agent-id branches.
- Fallback chain: when an agent fails, is unavailable or has used up its consumption, its work moves on inside the configured team (Backup Leader for a Leader; Backup Workers, then the Backup Leader, then members for a worker) with no question. Every switch is logged with the reason and both agent ids. The "Use another agent?" prompt is gone. The only remaining question is "Enable one more agent?", asked when nobody on the team can take the work.
- Confidence and consumption: two sliders per agent, 10 to 100 in steps of 10 (confidence default 50, consumption default 100), globally with an optional per-project override that is shown as winning. Tasks are routed by confidence tier (above 70 hard, 50 to 70 moderate, 25 to 50 routine, below 25 filler) and by remaining consumption from the provider-reported quota. An agent whose quota is used up gets no more tasks; an unknown quota is shown as unknown. Counters (assigned, completed, failed, retried, average duration, tokens) and a measured success rate are shown beside the setting and never replace it.
- Selection: the planning model chooses skills and tools per task from the registered, enabled and permitted candidates. T-Rex only validates the choice, returns a structured error for an invalid one (two retries), and never substitutes a capability. The keyword trees (CapabilityTree, SkillRelevance) and the forced FFmpeg install check are removed. Team and department pins are suggestions.

## 2.6.8

- Every child process now has hard limits: it is stopped after 60 minutes in total, or after 10 minutes without any output. A tool call of an MCP server is stopped after 15 minutes. An infinite or oversized timeout is replaced by these limits.
- The sub-agent settings use one layout for every agent: a toggle and a model dropdown, each shown only when the agent supports it. An agent without native sub-agents shows one "Not supported" line.
- The title strip of the window moves the window when dragged, and a double-click maximizes or restores it.
- Text in buttons, single-line text boxes, combo boxes and badges is centered vertically.
- The changes table shows 5 files by default with a "Show more" button. Added lines are green and removed lines are red.
- The built-in 3D preview uses smooth shading, a sky and ground ambient light, key, fill and rim lights, and a studio reflection.

## 2.6.7

Includes everything in 2.6.5 and 2.6.6, which were tagged but not published.

- Agent handoffs and failovers are silent under Full Access or Automatic routing: the "Use another agent?" prompt no longer appears, and a backup agent takes over at once (up to three handoffs per request).
- A task whose declared output file (video, audio, document) exists, is non-empty and valid is marked completed even when the agent CLI exits with an error.
- Core programs are matched by their installed path and SHA-256 before approval, and an unclassified request always asks for approval.
- Child processes started by the default process runner receive only an allowlisted environment. The agent CLIs and Git keep the full environment, which is documented in code.
- Agent action buttons show the target host, and a label that names a different domain is rejected.
- One-click sign-in only opens known sign-in sites and falls back to opening the page when the agent does not report that it opened a browser.
- The 3D preview shows glTF, GLB and OBJ models upright, with studio lighting, higher detail, a wider zoom range and a double-click view reset.
- The install CI job waits for the release packages of the tagged version before it installs them.
- Memory and timing rules moved out of the request engine into their own classes, and remaining sync-over-async calls were removed.
- This release is published as a stable release.

## 2.6.4

- Greetings and short chat questions are answered by the fastest ready agent instead of always the Leader, and a greeting no longer announces a Leader change.
- Agent detection is reused for two minutes, and the model list is no longer re-read from disk when it is missing. Both removed repeated work that slowed every message and froze the window.
- Startup agent detection and sign-in follow-up run off the UI thread.
- One-click sign-in: for Claude Code and Codex, T-Rex runs the agent's browser sign-in in the background, opens the sign-in page, and finishes when the agent reports the account is ready. Other agents keep the terminal sign-in.
- When an agent's saved model is no longer available, its backup model is used instead of failing.
- The composer toolbar and Send button stay visible while dictating, and the chevron above the composer is removed.
- Fixed an unobserved exception from the looping pulse animation in the conversation list.

## 2.6.3

Includes everything in 2.6.2, which was tagged but not published.

- MCP servers built on .NET now start on macOS and Linux when .NET is installed outside its default folder: the .NET install location (DOTNET_ROOT) is passed to MCP servers. It is a folder path, not a secret.

## 2.6.2

### Security and stability cleanup

- Full Access and trusted folders cover routine work only: reads, project file changes and declared task access. Commands, scripts, network, sensitive and unclassified actions always ask, and a saved "ask every time" rule always wins.
- Core programs (Skill Security Scanner, Graphify) are recognized only by the exact executable T-Rex installed and the SHA-256 recorded at install, never by name.
- Approval checklist: every row shows its risk. "Approve all" covers routine items only; sensitive items keep their own card.
- File history: a file changed in two or more sessions is read from an indexed table (memory schema 4), only for files that exist in the project, and past agent text is quoted as data, not instructions.
- MCP servers receive only system and profile variables plus the variables they declare, not the whole user environment.
- Updates: T-Rex installs only releases signed with the T-Rex release key. Checksum-only releases are rejected, and the Release workflow refuses to publish without the signing key.
- Approvals in the request engine go through one `ApprovalCoordinator`; host policy is one `HostApprovalPolicy`.
- Memory context, code search and the knowledge graph are fully asynchronous. Background work runs through one logged helper.
- Agent action buttons: an agent can add a fenced `trex-action` block to its reply. T-Rex shows it as a native button: open an https page (after you confirm the host), install a reviewed catalog tool or skill, or open a T-Rex page. No action runs a command; invalid actions are dropped.
- Recovery: when a provider rejects an agent's main model, T-Rex retries on that agent's backup model and keeps using it for the rest of the request. With "Auto failover" on, another enabled agent takes over a failed agent's work without a prompt (at most 3 handoffs per agent; moving work from a local model to the cloud still asks).
- Auto team selection scores specific and ambiguous cues; one ambiguous word such as "script" or "edit" no longer forms a team. Team mode (Auto, General, Specific) is evaluated in one place per project.

## 2.6.1

### Full Access, core programs, skill chips and file history

- Full Access: when it is on, the agent may select, install and run any skill, tool or program with no approval prompt, including sensitive actions. A saved "ask every time" rule still applies.
- Approval checklist: when Full Access is off and several approvals are pending, they appear as one card with Approve all and Deny all.
- Core programs: the Skill Security Scanner and Graphify run without approval in every mode. The list is fixed and cannot be extended by settings or skills.
- Slash menu: a skill picked with `/` clears the typed text and appears as a removable chip next to file attachments.
- Memory: a file changed in two or more sessions is given to a new agent as one chronological history (when, which agent, what was done).
- The Memory page has its own memory-chip icon.

## 2.6.0

### Sidebar, dictation, sign-in and releases

- Sidebar: search is a button in the header row (no permanent search box), and a toggle collapses the sidebar to a 48 px icon rail on click only. Folder and Chats headers keep the title on the left and the chevron on the right.
- Dictation: speech is recognized locally with Whisper (with a language switch in the dictation bar). Audio is recorded as 16 kHz mono, silence around the speech is cut, and the multilingual `ggml-base.bin` model is downloaded once on first use. Pause and Done keep the bar intact and write the text into the message box.
- Sign-in: every agent's Sign in opens a visible, interactive terminal; the agent's status refreshes when the command ends.
- Roles: one Primary Leader and one Backup Leader; any number of Backup Workers, tried in priority order.
- Speed: the agent list no longer rebuilds on the UI thread, and a greeting runs in an empty scratch folder with the fast model of the same family.
- Releases: pushing a `v*` tag publishes `T-Rex-win-x64.zip`, `T-Rex-macos-arm64.tar.gz`, `T-Rex-macos-x64.tar.gz` and `T-Rex-linux-x64.tar.gz`.

## 2.5.5 (live control)

### Permissions, parallel chats and list overhaul

- Navigation rail: hover belongs to the whole rail, so the gaps between icons no longer collapse it. Closing waits 120 ms and checks the pointer again.
- Chat list: no status glyphs. A chat that is working shows one pulsing blue dot on the right; a `•••` button appears on hover with Pin, Unpin, Rename and Delete (the right-click menu still works).
- Full Access: the switch now says why it cannot turn on (safe mode, ask-every-time approvals, file changes off, read-only project) instead of doing nothing, and it also works in a chat without a project. Full Access or a trusted folder covers skill consent and turns on or installs a tool the request needs without a question.
- Auto and Build: a Build request with commands allowed now gives every provider command rights, including Antigravity's `command(*)` allow rule, so no agent stays in Ask mode and asks the user to switch.
- Folder trust: a folder that has not been answered shows one "Do you trust this folder?" card (Trust folder & enable full agent access, or Restricted mode). Trust is saved with the folder and agents inside it stop asking before routine writes and commands.
- Nothing is scanned while you type; skills and tools follow the submitted request only.
- Choice cards: an agent that asks in plain prose with two to six listed choices is turned into the structured choice card; the question contract tells every agent to use the card.
- Parallel chats: starting a new chat or opening another one while a request runs parks the run instead of blocking it. Parked runs keep working, show the running dot, keep their own approvals and questions out of other chats, and return to the front when opened. Skill choices and the mode now belong to one chat; a new chat starts clean.

### Interface and delivery overhaul

- Plan bar: the whole bar is one click target and the task list opens as a floating curtain over the Agents strip and chat, so nothing shifts.
- Scrollbars are hidden at rest and fade in only while the pointer is over the scrollable region. Wheel up scrolls sideways-only regions right, wheel down scrolls them left.
- Side panel: Graph and Preview toolbars are compact icon buttons with instant tooltips; margins, notes and the video control row shrink so the picture, canvas or document takes the room. The panel header has a Split button (two views one above the other, with a divider) and a Detach button (any number of views in their own windows, each leaving a placeholder with a way back). Opening the whole workspace in its own window now leaves the slim rail at the right edge.
- Activity: live and saved activity steps start collapsed; details open to the right of their row behind a guide line; detail text selects natively across blocks, and each row has Copy title / Copy title and details.
- Navigation: a 48 px icon rail that opens to labels over the page on hover (Settings and Downloads at the bottom). The conversation list groups chats in collapsible project folders with search, pin, rename and delete.
- Steering: sending a message during a run shows a Steer card (Steer, Queue for after, Cancel); the steered message and T-Rex's immediate reply appear in the chat stream.
- Delivery: test and temporary renders (`_tmp/`, `_test/`, `tmp`, `test*.mp4`, `*_test`) are tagged intermediate and never delivered. Before a media task is reported, the newest production file is checked with ffprobe (readable, non-zero length, video and audio streams, near the requested length) and bound as the primary deliverable; files that fail are shown as not delivered. Executor prompts tell agents to write scratch files under `_tmp/`.
- Windows: console windows opened by an agent's own helper programs are hidden while T-Rex owns the agent. The terminal theme background now matches the surface, which removes black blocks when typing or backspacing.

### Added

- Silent-call guard: an agent call that reports nothing for 10 minutes (a hung render or a command waiting for input) is stopped and resumed from the saved files by recovery or failover. Configurable in Settings > Execution (0 = off). Executor prompts now tell agents to time-limit commands, show progress and skip finished outputs (FFmpeg: `-nostdin -y -preset veryfast -progress pipe:1`).
- Live steering: a message sent during a run is delivered immediately. Status questions ("are you still working?") get real telemetry (task, agent, command, elapsed time, process CPU) without touching the run; other messages become live updates that every agent call starting afterwards receives.
- Pinned plan bar above the conversation as soon as the plan exists: done/total/left, the active task with a live timer, and a numbered list on click.
- Context window inspector (header pill or `/context`): multi-segment bar, itemized tokens (messages, tools, MCP, system prompt, skills, memory, deferred, autocompact buffer, free), expandable lists and a Compact Context button. Numbers are per conversation and estimated. Conversations compact automatically at the autocompact buffer.
- Slash menu (`/`): `/compact`, `/context`, `/clear`, `/plan`, `/status`, `/full-access` and every enabled skill.
- Full Access switch in the `+` menu with a persistent badge. Turning it on still asks for confirmation.
- Team · Auto shows one checklist of recommended free tools to install (installs without asking under Full Access).

### Fixed

- Stopping a run no longer locks the conversation into read-only. Cancelled or stalled calls keep their file evidence and never require inspection; a follow-up such as "resume from step 7" runs with full access.
- Skills, tips and tools are no longer matched against the text while it is typed.
- Sidebar and conversation list spacing follow one 4/8 px grid.

## 2.5.5 (output contracts and failover)

### Fixed

- Antigravity "finished without returning a result" (exit 0): the cause was a denied `write_file` call (`command(*)` does not cover file tools in every folder, for example under OneDrive). Full Access now also allows `write_file` and `edit_file` when the run may write, and a denied file tool is reported as a permission block.
- A clean exit with no reply text is a success when every declared output file was written during that run. Task verification still checks the files.
- Failover on any failure: a task that owns a bounded list of files moves to the next ready agent after an empty reply, timeout, network drop, permission block or provider error. The replacement receives a recovery handoff that lists the files already on disk.
- OpenCode: token usage is read from `opencode session export` when its JSON stream has no `step_finish` event, and a working status is shown.
- 3D is no longer treated as requested when the request only allows it conditionally ("if justified", "may", "optional").
- Executor prompt is a task contract: action, owned files, verification, and a reply is always required, even after writing files.

### Fixed (earlier in 2.5.5)

- Full Access now reaches every role and phase for Antigravity (planner, executor, reviewer, tester and the planning call): session allow rules `command(*)` and the T-Rex control tools. A first task can no longer be blocked on a directory listing while later tasks have shell rights.
- A run without Full Access now tells the agent that only the read-only probes run, so it uses its file tools instead of a denied shell command.

### Changed

- Internal prompts consolidated: one `PLANNING RULES` block for the leader, merged executor assignment rules, shorter media, control-bridge and skills text. Real file creation, 3D only when requested, local runtime use and verification rules are kept.

### Verification

- Core 1115 and Desktop 361 tests pass. A real Antigravity run with Full Access completed the brief and script tasks with no denied command.

## 2.5.4

### Fixed

- Antigravity now retries one process failure before tool work, after a health check. Error results are no longer accepted as successful replies. Process recovery leaves T-Rex project, model, skill, connection and conversation state intact.
- MCP validation accepts tool-only and resource-only servers. A failing optional resource list cannot hide working tools. Agent process failure does not mark a healthy server broken.
- Autodesk bridge host no longer advertises unsupported MCP resources. Connection checks require a connected application and an open document, and show the missing step. T-Rex distinguishes an installed app, a running app and a connected bridge.
- Explicit skill choices persist even when a skill was also suggested for the current message. Skills now opens with Active and Available lists, search and optional advanced controls.
- Home now shows a folded live work summary under the running request. Expand edited files, commands, tools, browser actions, tests and retries without leaving the chat; the details clear when the final answer arrives.

### Verification

- Tests cover gateway tool/resource modes, Autodesk readiness, forced Antigravity process termination, automatic retry and state after restart. A live Antigravity gateway tool call passed on Windows.

## 2.5.3

### Fixed

- Connection cards now lead with a real T-Rex connection. Opening a service website no longer makes an uninstalled connection look available or connected. CLI sign-in launches the correct executable, verifies the account, and then tests agent access.
- Home shows a live, compact execution feed and brings agent questions into view. Workspace shows a live plan, and Agent Room renders task dependencies and progress as a navigable graph.
- Agents shows measured current, daily and weekly token use across providers, with provider-reported quota only where available.
- Removed the obsolete Efficiency control and its hidden request effects. Settings migrate to schema 7 without that value.

### Verification

- Automated tests cover connection states, request neutrality after migration, usage aggregation and graph layout. Live third-party sign-in still requires an account-specific manual check.

## 2.5.2

### Fixed

- Connected MCP files and current documents can be listed and read through T-Rex's gateway, including resource-only servers and direct chat. Connection checks verify a real read before showing Connected.
- Manually selected skills persist across messages in the current project or projectless conversation.
- Failed agent processes are checked and recovered before later requests; sign-in failures remain visible until credentials are fixed.
- The right Workspace is available on every major page. Projects can stay open in separate windows with independent chats, drafts, selected agents, models and skills.
- OmniRoute models can be used through T-Rex Models or Codex; model and provider choices are available per project and in the request composer. Hermes now has an adapter; Kilo, Goose and Crush are detected honestly when installed.


## 2.5.1

### Fixed

- T-Rex now provides MCP connections to every enabled agent through native MCP support or its own capability gateway. The gateway keeps each server session open across tool calls and asks for approval before sensitive calls.
- Connection cards no longer restrict tools to named agents. They show Connected only after verification, and expired MCP checks return to Needs attention.
- CLI sign-in stays visible in a connection dialog, shows Waiting for sign-in, verifies account state, returns focus to T-Rex, and refreshes cards. Sign-in is checked again on startup and when T-Rex regains focus.
- Web pages that the embedded browser cannot open fall back to the system browser.


## 2.5.0

### Changed

- **Home is a chat first**: one reading column, a calm composer (**+** for attachments and options, Enter to send), and small chips only when they matter (mode, Team in use, skills for this message). The first screen offers a few starting points instead of setup cards. Technical detail (steps, task results, usage per agent) is folded under Details.
- **The workspace is optional and contextual**: a slim rail with a button per thing the work produced (Changes 3, Browser 1, Terminal 2, Preview), a compact or wide panel, an overlay on small windows, and More for Activity, Files and Connections. Agent pages load only when you open Browser; commands show as typed (`git log --oneline -3`) with their folder, output and exit code.
- **Skills follow the task, and your choice wins**: nothing for small talk, debugging and tests for bugs, review skills for reviews, the PDF skill for PDFs. Teams recommend skills and never limit them; the picker shows suggestions, the Team's recommendations and every installed skill. A skill you remove stays removed for that request.
- **Connected means usable**: a connection is Connected only after an agent received it and a read-only tool call through it worked (**Test with agent**, also run at the end of Install & Connect and of the Autodesk bridge setup). New states: Set up (not tested), Not available to your agents, Connection broken. Team checklists count a connection only when an enabled agent can use it.
- **Connections work without a project**: chat, questions and browser or web tasks run without a project folder, with the connections they need.
- Setup has four steps and asks in plain words what you want help with.

### Fixed

- A quick reply failed when the first agent failed: T-Rex now tries every other ready agent, skips agents that just failed, and signs the answer with the agent that gave it. An Antigravity error ended its run only at the timeout.
- Failures of an agent offered "Try another tool"; the actions are now Retry, Use another agent and Check agents.
- A planner without a browser (tools are given to task runs) reported browser work as blocked; the work now goes to an agent with the browser tool.
- "Do not change any files" was read as a request to change files, and a site named without http (example.com) as a page in the project.
- Files rewritten with the same text were listed as modified.
- T-Rex could not start when the workspace panel had been left open (a negative width before the first layout).
- The finished-request toast no longer covers the result on Home.

## 2.4.0

### Added

- **Install & Connect does the whole setup**: reviewed npm and PyPI MCP servers are installed at their pinned version into T-Rex's own folder (`tools/<id>/<version>`), started directly from there, and removed on Disconnect. A failed install leaves the previous version (or nothing) behind.
- **Install dependency**: when a connection needs Node.js or uv, T-Rex installs it from the official download (nodejs.org, astral-sh/uv releases) after showing where it comes from, checks the published SHA-256, puts it in T-Rex's folder for this user (no administrator rights, system PATH unchanged), then continues with the connection. Other tools (Git, Docker, CLIs) still open their official download page.
- **Update** on connected tools when the catalog pins a newer version; the old version stays until the new one is installed.
- **Autodesk AI Bridge, prebuilt**: the bridge source is now in `bridges/autodesk-ai-bridge`, built by CI and published with every release as `autodesk-ai-bridge-win-x64.zip` (host, Revit 2025-2027 add-ins, AutoCAD 2025+ plug-in; no Autodesk binaries). **Install & Connect** on Revit or AutoCAD finds the installed programs, downloads the package, checks it against the release checksums, installs the host and registers each plug-in for the current user, configures the connection, tests the host and shows each program as Installed or Connected. Failed installs roll back; Uninstall removes everything.
- Connection states follow one pattern: Not installed (Install & Connect), Needs another program (Install dependency), Sign-in required (Sign in or Add key), Installed but not connected (Connect), Connected (Test, Settings, Disconnect, and Update when available).
- `TREX_HIDE_TOOLS=node,uv` (diagnostics) makes T-Rex behave as if those tools were missing, to check the Install dependency path.

### Fixed

- A dialog opened right after another one closed (for example the next step of a wizard) could not be closed with its buttons.
- npm install scripts could run a different Node.js than the one installing the package.
- The Autodesk AI Bridge host now follows the MCP specification (id types, no `error` with `result`, protocol version, tool names without dots), and two of its own tests that had been failing unnoticed pass.

## 2.3.0

### Added

- **Fast chat and modes**: every message is classified first (no model call). Greetings and small talk get one short reply with no project scan, no plan and no skills; questions get one read-only answer that reads only the files it needs; "plan ..." writes a plan without changing anything; work requests go to the team as before. The composer has a mode button: **Auto** (default), **Ask**, **Plan**, **Build**. A plan's answer has **Build this plan**.
- **Home as a chat**: a conversation list (New chat, project switcher, recent conversations of this project or all projects, reopen); a message sent while a conversation is open continues it, and earlier turns stay on screen. Answers show headings, lists, bold and code. Chat, answers and plans show a typing line instead of a task board.
- **Capability routing**: before dispatch T-Rex works out what the request needs (read or change the project, commands, a browser, pages on this computer, computer control, files outside the project, the internet, other programs, connected tools) and which agents and tools really have it. Browser work goes to an agent with a built-in browser or to Codex/Claude Code with the Browser (Playwright) tool; the leader is told not to do such work while planning. A missing capability is named with its one-click fix (Enable browser, Enable computer control, Allow commands, Allow file changes, Connect required tool, Turn it on, Open Agents).
- **Local web**: when a request needs a page on this computer, T-Rex serves the project over `http://127.0.0.1:<port>` (loopback only, GET/HEAD, files inside the project only, never hidden files such as `.env`), so pages that use JavaScript modules work; the web preview uses the same server for project HTML files. Your own computer (localhost) is told apart from other private-network addresses.
- **Approval modes**: Ask every time (per task), Smart approvals (sensitive actions, changes that cannot be undone, and taking over the mouse and keyboard), Trust this session (until T-Rex restarts). Payments, sending messages, deleting significant data, account and security changes, publishing and changing secrets always ask. Approval dialogs offer "Trust this session".
- **Permissions** in plain words (Settings > Approvals and permissions, and the Approvals button in Home): read files, write project files, run commands, browser, computer control, network, MCP tools, external communication, destructive actions.
- **Model settings follow each agent**: the Agents page shows only settings the agent accepts: reasoning effort for Codex (per model when Codex reports it) and Antigravity (low, medium, high, max from `agy --help`); temperature and context window for Ollama; model only for Claude Code, Gemini CLI and OpenCode. Saved settings an agent cannot use are not sent.
- **Account usage**: Codex shows its plan and 5-hour and weekly usage (percent used, reset time, source, when checked) through `codex app-server`; no model quota is used and no account details are read. Other agents say "Usage not reported by this agent"; Ollama says local models have no quota.
- **Usage per request and history**: each answer shows "This request: N in · M out" with per-agent input, cached, output and reasoning tokens and any cost an agent reported (T-Rex keeps no price list). Sessions shows totals for Today, This week, This project or all sessions.
- **One-click MCP connections**: Connect on a reviewed MCP tool shows source, what runs, permissions, network use, account needs and which agents use it, then checks prerequisites, installs, stores the key, hands it to Codex and Claude Code, and tests it with the MCP handshake (initialize and tools/list; no tool is called). The Autodesk bridge has the same step list (programs found, bridge found, connect, test) and says plainly that the bridge itself has no public installer.
- `trex run --mode auto|ask|plan|build`.

### Changed

- Skills on Auto are sent only when they can matter for the request (for example no PDF or notebook skill for a game fix); skills you choose are always sent. Browser and computer tools are handed out by capability routing only.
- Leaders that can read files get a short file map (150 paths, no dates; 80 in Save tokens) instead of 300 entries with dates. Maximum quality and text-only leaders keep the full list.
- Codex gets network access inside its workspace-write sandbox only when the request needs the internet or a page on this computer. Antigravity's terminal sandbox is left off only when you allowed commands and network for such a request.
- "Allow agents to run commands" moved into the permissions (settings schema 5; your choice is kept).

### Fixed

- MCP tools handed to Codex were refused inside `codex exec` ("MCP tool call requires approval, but approval policy is never"). T-Rex now approves the tools of the servers it passes (after its own approvals), so the browser and other tools work.
- A web page opened from `file://` could not load its JavaScript modules, so local games and apps failed to start for agents and in the preview.
- The Browser tool saved screenshots and page snapshots into the project folder; they now go to T-Rex's temporary folder.
- Chat, questions and plans no longer scan and snapshot the whole project.

## 2.2.0

### Added

- **Connections** page: agents' tools, programs on this computer, web services and MCP servers in one place, each with one clear state (Connected, Available to connect, Installed but not connected, Not installed, Sign-in required, Needs another program, Not supported yet) and its next step (Connect, Official download, Sign in, Add key, Test, Settings, Disconnect, Open project, Use as preferred editor, Learn more). Filters for connected, needs attention, available and on this computer.
- **Found existing MCP connections**: servers already set up in Claude Code, Claude Desktop, Codex, Gemini CLI, Antigravity, VS Code, Cursor, Windsurf, OpenCode and project files are listed with Import into T-Rex, Use as-is and View details. Setting values stay in the source file unless the user imports them, and servers that match a reviewed catalog entry offer that pinned version instead.
- **Add connection**: search programs and services; for anything without a reviewed connection, search the public MCP Registry. Results are labelled "not reviewed", show exactly what will run, ask for required settings, and start with "ask each time".
- Program detection for Revit, AutoCAD, Navisworks, Bluebeam Revu, SketchUp, Blender, Figma, Chrome, Edge, Word, Excel, PowerPoint, LibreOffice, Obsidian, Docker, Git, GitHub CLI (with its own sign-in), Node.js, uv, Python and ffmpeg, each with an honest connection method (MCP, command line, files only, open project, or none yet).
- **Chat-first Home**: the conversation fills the page (your request, progress, the answer and a change summary); the composer sits at the bottom with compact Team, Skills, Efficiency and Agents menus; steps and tasks fold away. With no conversation, Home asks "What do you want to do?" and shows the chosen team's tools, readiness and example requests.
- **Skills per request**: Auto or your own choice for the next request, skill chips, profiles (Quick coding, Deep research, Save tokens, Architecture review, Marketing research, Local only, and your own), pin skills to a team, and (advanced) assign skills to particular agents. "Use now" on ready skills.
- **Changes** in the workspace panel: every created, modified, deleted or renamed file with lines added and removed, unified or side-by-side diffs (also for projects without Git), and a "Changes: N files +A -R" summary on each result. **Files** tab with a project tree that highlights changed files. **Connections** tab with the active team's recommended connections.
- **Smart tips** above the composer: connect a detected program the team needs, add the PDF skill for a PDF attachment, web research for research questions, code review and tests for code changes, Save tokens for large projects, Local-first when a local model is ready. At most two, each can be dismissed for good.
- Teams: each team lists the files it starts from, actions that always need your confirmation (also added to its brief) and paid tools it works alongside, based on O*NET task and technology data ([docs/internal/TEAM-RESEARCH.md](docs/internal/TEAM-RESEARCH.md)). Setup reads READY / TO SET UP / OPTIONAL, with programs and services, "Set up recommended" and "Use free alternative".
- Catalog: Figma Designs (Framelink), read-only, with a Figma token (57 entries).

### Fixed

- Connecting the Autodesk AI Bridge created the skill under a different id, so its connection never showed as connected.
- Dialogs keep their buttons visible on short windows (1366 x 768 at 125%).

## 2.1.0

### Added

- Workspace panel on the right of Home and the Agent Room: Activity, Files, Preview, Diff and Computer tabs; resizable, can be hidden (Ctrl/Cmd+J) or opened in its own window; width and state are remembered.
- Attachments: Attach button, drag and drop, pasted screenshots, chips with type and size. Office text extraction, zip listings and video details/frames on this computer; a per-agent delivery plan and "These files may be sent to …" confirmation; unsupported binaries are refused.
- Job teams (Teams page): 11 purpose-based teams with typical tasks, outputs, approval level, required/recommended/optional tools, x/y readiness and a setup checklist (Install, Connect, Official download, Connect Revit/AutoCAD or Learn how, Skip, Set up everything for free no-account skills). The team's brief and approval rules go into every prompt; read-only teams never let agents write; Local Private AI uses local models only.
- OpenCode adapter (beta): `opencode run --format json`, read-only turns through its `plan` agent, attachments with `--file`, model list from `opencode models` with local and free models first, sign-in with `opencode auth login`.
- Model picker facts from the agents' own data (local/cloud, free, sees images, tools, reasoning, context); Ollama capabilities and context length from `/api/show`; a refresh button next to each picker.
- Routing & Providers: optional OpenAI-compatible endpoints for Codex (Ollama or LM Studio on this computer, OmniRoute, OpenRouter, custom), with cost, privacy and key labels, API keys in the system key store, and model listing.
- Efficiency modes (Maximum quality, Balanced, Save tokens, Local-first), shown in each request's timeline. Save tokens made the leader's first prompt 69% shorter on a 250-file project.
- Skills: cost labels (LOCAL, FREE, FREE TIER, PAID, API KEY REQUIRED) and a Cost filter; Repomix, Serena and Windows-MCP; Efficiency, Automation and Routing & Providers categories; Token Saver pack (56 entries).
- Other tools are actionable: editors get Open project and Use as preferred editor (and Open in <editor> in the workspace panel); agents without an adapter get Learn more and Request integration.
- Embedded web preview (system web engine) for HTML files and local dev servers in the workspace panel, limited to the page's folder and this computer; other links open in the browser only on request.
- Live Computer view: a screenshot of the main screen every 2 seconds while a request runs (Windows and macOS; kept in memory only, can be switched off), the window in front, and the latest reported action, next to Pause, Resume, Take control and Stop.
- `TREX_HIGH_CONTRAST=1` previews the high-contrast theme without changing the system setting.

- Agent setup: every agent card shows one clear state (Ready, Sign-in required, Not working, Not installed, Not available on this system, Detected - not integrated) and only the actions that apply: Install, Install manually, Sign in, Check sign-in, Test connection, Refresh models, Retry detection.
- One-click install of Codex, Claude Code and Gemini CLI from their official npm packages after a confirmation that shows source, size, administrator rights and data destination; official instructions for Antigravity and Ollama.
- Sign in opens the agent's own sign-in in a terminal; T-Rex re-checks sign-in without using model quota (`codex login status`, local markers for Claude Code and Gemini CLI, `agy models` on request).
- Model discovery from the agents themselves (`codex debug models`, `agy models`, Ollama `/api/tags`), cached for 12 hours, and a model picker with Auto; custom model IDs under Advanced. A saved model that disappears falls back to Auto with a notice.
- `trex models [agent] [--refresh]`; `trex agents` shows install and sign-in state.
- Skills catalog expanded from 19 to 53 reviewed entries (36 instruction skills, 17 MCP tools), including Caveman, more Superpowers, Trail of Bits security skills, deploy skills, and Brave, Tavily, Firecrawl, Exa, Notion, Linear, Sentry, Supabase, Microsoft Learn, AWS, Cloudflare and DeepWiki tools.
- Skills page: search, filters (category, tier, trust, installed, agent, account, system), sorting, details view, nine packs, readiness per skill (Ready, Account required, Dependency missing, …), Add key / Test connection / Disconnect for account-based tools, and the tool's own sign-in for CLI-based ones.
- docs/AGENT_INSTALLATION.md.

### Changed

- Trust labels: Official, T-Rex Curated, Community, Local. Community skills start risky permissions at "Ask each time".
- The repository has a new name: git remote, installers, updater and README use it.
- One broken catalog entry is skipped instead of hiding the whole catalog.

### Fixed

- Batch files in folders with spaces (for example an nvm folder under "Author Software") failed to start; cmd.exe now gets its own quoting, and npm shims that only start a native program are run directly.
- An MCP tool whose key was missing was still given to agents and failed inside them; it is now left out until connected.

## 2.0.0

T-Rex is now a cross-platform desktop application (Windows, macOS, Linux) written in C# on .NET 10 with Avalonia. The Windows-only WPF app and PowerShell engine were replaced.

### Added

- Platform layer (`IPlatformService`) for Windows, macOS and Linux: data folders, program discovery (including the login-shell PATH on macOS/Linux), secure storage (DPAPI, Keychain, Secret Service), notifications, start with computer, opening files, folders and terminals.
- Desktop app: guided six-step first run, Home with timeline, Projects, Agents, Agent Room (filters, search, copy, expand, follow live), Sessions, Skills, Settings with Diagnostics; light, dark and high-contrast themes that follow the system, text size setting, keyboard shortcuts, command palette, macOS menu bar, safe mode, single instance.
- Agents: Claude Code, Gemini CLI and Ollama adapters (beta) besides Codex and Antigravity; status taxonomy (Ready, Not installed, Sign-in required, Not working, Not available on this system, Paused after errors, Unknown); teams and routing presets including Local only; privacy labels and data destinations; usage shown only when an agent reports it.
- Engine: leader plans with task dependencies and parallel work, one repair round, agent questions to the user, messages between agents, approval before file changes, Git snapshot and undo per request, independent verification of changed files, direct-answer mode for text-only teams.
- Skills: curated catalog of 19 skills (14 instruction skills pinned to commits with per-file SHA-256, 5 MCP servers), one-click install, custom skills from GitHub, zip or folder, permissions, trust levels, updates, compatibility checks, re-verification at start.
- Sessions: search, export, clone, continue, retry with another agent, retention settings, crash recovery.
- `trex` command: `run`, `doctor`, `agents`, `project`, `sessions`, `skills`, `update`, `repair`, `settings export|import`, `backup`, `uninstall`.
- Updates from GitHub Releases for the running platform and architecture, verified against `SHA256SUMS.txt` and, once a release key is published, an ECDSA signature.
- Installers for Windows and for macOS/Linux; release workflow for Windows x64/ARM64, macOS arm64/x64 (zip and DMG) and Linux x64/ARM64; signing hooks that stay off without real certificates.
- Settings migrations from the 1.x format, with a backup.

### Fixed

- Codex was located inside the Codex desktop app instead of the CLI on PATH.
- The leader did not read project files and was not told the project folder; Antigravity searched the whole drive.
- Leader JSON followed by extra text was rejected.
- A second T-Rex process marked a running session as interrupted.
- Non-English text written by agents through Windows PowerShell 5.1 was garbled.
- A crash in a page could close the app; double-clicking Send could start two requests.
- `trex version` migrated settings.
- Gemini CLI sign-in problems were shown as `"error": {` instead of a sign-in message.

### Removed

- WPF desktop app, PowerShell engine and worker scripts, and their tests and reports.
- Build output folders (`bin/`, `obj/`) are now ignored by Git.

## 1.0.0

First public release: a local desktop control center for multiple AI coding agents.

### Added

- Desktop app (WPF, .NET Framework 4.8): Home, Projects, Agents, Sessions, Agent Room (live collaboration feed and agent graph), Settings, Diagnostics, first-run scan and setup, light and dark themes.
- Agent adapters for Codex CLI and Antigravity CLI, with capability-aware routing (file edits only go to agents allowed to write).
- Allowlisted discovery of agents, IDEs, Git and MCP configuration, with honest "Supported / Detected, not integrated / Unavailable" states.
- Collaboration messages (assignment, result, question, answer, review, revision request, status, system) built only from explicit agent output and T-Rex events.
- Session history with request, tasks, messages, changed files and result.
- One-command per-user installer with SHA-256 verification; `trex update`, `trex repair`, `trex uninstall`, `trex doctor`, `trex agents`, `trex project`; release workflow.
- Settings and data in `%LOCALAPPDATA%\Trex`, with one-time migration from the previous settings location.

### Fixed

- Prompts with non-ASCII text failed ("input is not valid UTF-8"); agent stdin and stdout are now UTF-8 without BOM, and the Antigravity result contract is encoding-proof.
- Wrong PARTIAL status and "0/0 tasks, assignments 1" after a leader failure; outcomes are now COMPLETE, COMPLETE_WITH_FALLBACK, PARTIAL, FAILED, START_FAILED, UNVERIFIED or CANCELLED by precise rules.
- A leader answer without tasks was rejected as an invalid plan.
- No fallback when an agent failed to start; T-Rex now retries once with the other agent and pauses failing agents.
- Terminal flicker, cursor jumps and lost drafts; single diff-based renderer.
- The desktop engine could hang when started agent processes inherited a stdin handle with a pending read.
- A finished worker could remain shown as running.

### Changed

- Product renamed everywhere; the previous name is no longer used.
- Legacy dashboard renderer, dead launcher code and the unused Codex prompt hook were removed.
