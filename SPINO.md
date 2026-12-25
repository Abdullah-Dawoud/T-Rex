# Spino

Spino controls the whole computer by voice or text. Say what you want in your own words, and it does it. It is made to be enough on its own for someone who cannot use a mouse or a keyboard.

<p align="center"><img src="docs/images/spino.png" alt="A chat with Spino, with a message waiting for Send or Cancel" width="100%"></p>

T-Rex and Spino are one app. The switch at the top of the sidebar moves between them:

| | T-Rex | Spino |
| --- | --- | --- |
| For | Long work: code, research, documents, media, with a team of agents | Doing things on this computer now: apps, windows, files, forms, messages |
| You use it by | Typing a request | Speaking or typing |
| Works with | Your agents and models | One fast model, or an agent you already have |

Each can hand work to the other, and asks you first.

Spino controls Windows computers. On macOS and Linux, T-Rex works in full and Spino has no control of the computer yet.

## Start

[Install T-Rex](docs/INSTALL.md). The Windows package already has everything Spino needs. Then:

1. Open **Spino** in the switch at the top of the sidebar.
2. Pick a model from the model button. A provider that answers directly is fastest: Groq has free keys (console.groq.com). Without a key, Spino uses an agent you already have, and keeps it running so that each request starts at once.
3. Press **Voice chat** and speak, or press `Ctrl+Alt+Space` in any app.

For hands-free use, turn on the wake word in Spino's settings and say **"Spino"**.

## What it can do

- **Any program.** It opens every program on the disk by name, reads the controls of the window instead of guessing where to click, and checks the result.
- **Forms.** It reads every field at once and fills them in one step from what it knows or from your files. It never types a password, and submitting is yours.
- **Messages.** A WhatsApp message is one step. Spino looks in your saved contacts first, exactly as you saved them, then in WhatsApp. It checks that the right chat is open, writes the message and waits for **Send**. It can also read a chat to you.
- **Files and commands.** It reads, writes, converts and organises files through a hidden terminal, which is faster than clicking. The commands and their live output are in the **Terminal** of the side panel when you want to look.
- **Drawing, design and 3D.** It draws on the page of a drawing app. Where a program lets Spino build inside it directly, it does that instead of using the menus; Blender and Revit have this today. Revit needs a small helper, which Spino sets up once after your yes.
- **Your connected services.** Spino uses the MCP servers you connected in T-Rex. It asks before it uses one for the first time, and again before anything is sent, deleted or paid.
- **The computer itself.** Sound, brightness, dark mode, windows on any screen.
- **Routines, tasks and contacts.** "Make me a morning routine that opens YouTube and adds the gym to today."
- **Memory and folders.** "Remember that my brother is Adam." Put a CV in a chat folder, and every chat in it can use it.
- **Media.** It cuts a video, or resizes and converts a picture. The result is a new file.

It uses the browser and apps you already have. T-Rex's side panel, or a page inside it, opens only when you ask for that.

## Why it is fast

- Several steps go in one call, and each result brings what changed on the screen. A long job needs a few answers from the model, not one per step.
- Words that a program only draws are read by Windows itself, on your computer, and pressed exactly where they are.
- A warning or an update window in the way is noticed at once and dealt with. What would throw work away still waits for you.
- It works behind the scenes, in its own window, while you use yours. When an app accepts only the real mouse, Spino borrows it for a moment and puts it back.
- You can talk while it works. What you say reaches it at its next step.

Would you rather watch? In **Settings → Running → How Spino works**, choose **Watch it use the mouse and keyboard**. It then clicks, types and draws in front of you, which is slower.

<p align="center"><img src="docs/images/spino-settings.png" alt="The settings for how Spino runs" width="80%"></p>

## Safety

These rules are built into Spino's own tools:

| Action | What happens |
| --- | --- |
| Opening, closing, searching, typing | Done at once |
| Sending a message, deleting, `git push`, ending a program | Spino's own tools wait for your yes |
| Formatting a drive, deleting system folders, turning off the antivirus, reading browser passwords or SSH keys, running a downloaded script | Always refused |
| Passwords | Never typed |
| Stopping | Say stop, press **End** or the floating button, or speak over it. Everything it started ends. |

Spino's tools talk to T-Rex over standard input and output and open no network port. Keys are kept in the Windows secure store. The wake word is recognised on this computer and is off until you turn it on. Your contacts, tasks, routines, memory and chats stay in `%APPDATA%\Trex\Spino`. What you say, and what Spino reads to do it, goes to the model and the speech service you choose.

## App guides

Spino has short guides for common apps (Paint, Word, Excel, PowerPoint, Photoshop, Blender, Revit, Canva, WhatsApp, browsers, VS Code and others): shortcuts and the surest way to do each job. To add or change one, put a `.md` file in `%APPDATA%\Trex\Spino\skills`; its first line can name the programs, like `apps: krita, krita.exe`.

## From source

`.\start-trex.ps1` sets up Spino's tools, builds T-Rex and starts it. It needs Python 3.11 or newer and the .NET 10 SDK. `-WakeWord` adds the wake word, `-Check` reports what is missing, and `-Register claude,cursor,codex` lets those apps use Spino's tools too. The tools are described in [`spino-tools/README.md`](spino-tools/README.md).

Something does not work? T-Rex's log has lines that start with `spino_`.
