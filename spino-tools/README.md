# spino-tools

Spino's local tools for **T-Rex**. T-Rex has two modes:

- **T-Rex**: the heavy mode, where a team of coding agents plans and builds.
- **Spino** (full name Spinosaur): the fast voice and command mode. It greets you with
  "أهلاً، أنا Spinosaur، ممكن تناديني Spino."

This package is the toolbox Spino (and T-Rex's agents) call through MCP over stdio.

| Tool | What it does | Asks first? |
|---|---|---|
| `spino_confirm_send` | Sends the drafted WhatsApp message by pressing Enter, only if WhatsApp is the window in front | Yes (destructive) |
| `type_text` | Types text into the window in front | No |
| `open_app`, `open_folder`, `open_url` | Opens an app by name (Arabic or English), a known folder, or an http/https page | No |
| `close_app` | Closes an app the normal way (it may ask to save) | No |
| `force_close_app` | Force-closes an app; unsaved work is lost | Yes (destructive) |
| `screen_state`, `window_controls`, `read_screen_text` | Reads the windows, screens, controls and text on screen | No |
| `click_control`, `set_control`, `mouse_click`, `mouse_drag`, `press_keys`, `scroll` | Works in Spino's own window with a pointer of its own; your mouse stays yours | No |
| `draw_picture`, `draw_strokes` | Puts a coloured picture, or lines and shapes, on the page of a drawing app | No |
| `project_*` | Reads the files of your projects (PDF, Word, PowerPoint, Excel, text) out of sight, and keeps notes | No |
| `contact_find`, `contact_save` | Finds a contact by name or nickname ("ماما"), adds or edits one | No |
| `contact_delete` | Deletes a contact | Yes (destructive) |
| `whatsapp_draft` | Opens the WhatsApp chat with the message typed in. **It never sends.** | Sending is always the person's own step |
| `planner_*` | Today's tasks: list, add, complete, rename, defer | Removing is destructive |
| `routine_list`, `routine_get`, `routine_save` | Named lists of steps run with one command; the client runs each step with its own confirmation | Deleting is destructive |
| `spino_identity` | Spino's name, nickname and greeting | No |

## Security

What changed from the graduation project ([Agent-System](https://github.com/amrokld/Agent-System), see NOTICE.md):

1. **No network listener.** The old FastAPI server listened on every network address with no password.
   spino-tools speaks MCP over stdio only, to the program that started it, and refuses any other transport.
2. **Nothing dangerous runs without asking.** The old `/api/chat` path skipped the permission prompt.
   Here no tool sends a message, sends mail, deletes files or runs shell commands; WhatsApp stops at a typed-in
   draft, and the tools that remove or force anything are marked destructive so the client asks first.
3. **No passwords in requests.** The email tool that took a password with each chat message is gone;
   T-Rex's own email connections replace it.
4. **The launcher can't run commands.** `open_app` takes a name only: no paths, arguments, scripts or installers.
5. **Personal data stays out of the repository.** Contacts, planner and routines live in
   `%APPDATA%\Trex\Spino` (Windows) or `~/.local/share/trex/spino` (a folder an earlier build made under `Turbino` keeps being used), and `contacts.json`,
   `daily_planner.json` and `routines.json` are git-ignored. `contacts.example.json` shows the format.

T-Rex also starts every MCP server with `ANONYMIZED_TELEMETRY=false` and `DO_NOT_TRACK=1`, which turns off
Windows-MCP's usage reporting.

## Install and use it from any AI app

```powershell
.\spino-tools\install.ps1 -Register claude,cursor,codex
```

This installs the tools in their own Python environment (`%LOCALAPPDATA%\Trex\spino-tools\venv`) and adds a
`spino` entry to Claude Desktop, Cursor and Codex (each config is backed up first; nothing else in it changes).
Restart those apps, then ask them things like "use spino to open Chrome". Leave out `-Register` to only install;
`-DryRun` shows what would change. Any other MCP app can use the command and arguments the script prints.
`spino-tools-register --remove` takes the entries out again.

## Wake word "Spino"

```powershell
.\spino-tools\install.ps1 -WakeWord
```

This adds [Vosk](https://github.com/alphacep/vosk-api) (Apache-2.0) and `sounddevice`, and downloads Vosk's small
English model (about 40 MB) to `%LOCALAPPDATA%\Trex\spino-tools\models`. Then turn the wake word on in T-Rex's
Spino page and pick a sensitivity. It is off until you do.

`spino-wake --sensitivity 0.5` listens to the microphone on this computer only; no audio leaves it. It prints
`READY <phrases>`, `WAKE` each time it hears a phrase, and `ERROR <reason>`. A Vosk model can only listen for words in
its own dictionary, so it uses "spino", "spinosaur" and "spinosaurus" where the model knows them, plus sound-alikes
("spee no", "spin oh", "spin no"), and the `READY` line shows which ones this model can hear.

openWakeWord was not used: a custom word needs a model trained for it, and its ready-made models are licensed for
non-commercial use only.

## Test

```powershell
python -m pip install ".\spino-tools[test]"
python -m pytest spino-tools\tests -q
```

WhatsApp numbers should be saved with their country code (`+20...`). For numbers saved in local form,
set `SPINO_DEFAULT_COUNTRY_CODE` (for example `20`).
