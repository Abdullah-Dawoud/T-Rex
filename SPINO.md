# Spino

Spino (Spinosaurus) is the second side of T-Rex: an assistant that controls the whole computer by voice or text. You say what you want in your own words, in Egyptian Arabic, English or a mix, and it does it. It is made to be enough on its own for someone who cannot use a mouse or keyboard.

T-Rex and Spino are one app. The switch at the top of the sidebar moves between them:

| | T-Rex | Spino |
| --- | --- | --- |
| For | Long work: code, research, documents, media, with a team of agents | Doing things on this computer now: apps, windows, files, forms, messages |
| You use it by | Typing a request | Speaking or typing |
| Works with | Your agents and models | One fast model, or an agent you already have |

Each can hand work to the other, and always asks you first: Spino offers T-Rex for a job that needs a team, and an agent in T-Rex offers Spino for a step that needs the screen.

Spino controls Windows computers. On macOS and Linux, T-Rex works in full and Spino has no control of the computer yet.

## Start

Install T-Rex ([how](docs/INSTALL.md)). The Windows package already has everything Spino needs. Then:

1. Open **Spino** in the switch at the top of the sidebar.
2. Pick a model from the model button. A provider that answers directly is fastest: Groq has free keys (console.groq.com). Without a key, Spino uses an agent you already have, which takes a few seconds more per step.
3. Press **Voice chat** and speak, or press `Ctrl+Alt+Space` in any app.

For hands-free use, turn on the wake word in Spino's settings and say **"Spino"**.

## What it can do

- **Apps, windows and websites:** open, close, switch, scroll, press buttons, draw. It reads the controls of the window in front instead of guessing where to click, and checks the result.
- **Beside you, not instead of you:** it works in its own window, on any screen, while you use yours. When an app only accepts the real mouse, it borrows it for a moment and puts it back.
- **Forms:** it reads every field at once and fills them in one step from what it knows or from your files. It never types a password and never submits without you.
- **Files and commands:** reads, writes, converts and organises through a hidden terminal, which is faster than clicking.
- **Messages:** drafts a WhatsApp message and waits for your "send".
- **Routines, tasks and contacts:** "make me a morning routine that opens YouTube and adds the gym to today".
- **Memory and folders:** "remember that my brother is Ahmed"; put a CV in a chat folder and every chat in it can use it.
- **Media:** cut a video, resize or convert a picture. The result is a new file.

It uses the browser and apps you already have. It opens T-Rex's side panel, or a page inside it, only when you ask for that.

## Safety

| Action | What happens |
| --- | --- |
| Opening, closing, searching, typing | Done at once |
| Sending a message, deleting, `git push`, ending a program | Needs your yes |
| Formatting a drive, deleting system folders, turning off the antivirus, reading browser passwords or SSH keys, running a downloaded script | Always refused |
| Passwords | Never typed |
| Stopping | **End**, the floating button, or speaking over it |

Spino's tools talk to T-Rex over standard input and output and open no network port. Keys are kept in the Windows secure store. The wake word is recognised on this computer and is off until you turn it on. Your contacts, tasks, routines, memory and chats stay in `%APPDATA%\Trex\Spino`.

## App guides

Spino has short guides for common apps (Paint, Word, Excel, PowerPoint, Photoshop, Blender, Revit, WhatsApp, browsers, VS Code and others): shortcuts and the surest way to do each job. To add or change one, put a `.md` file in `%APPDATA%\Trex\Spino\skills`; its first line can name the programs, like `apps: krita, krita.exe`.

## From source

`.\start-trex.ps1` sets up Spino's tools, builds T-Rex and starts it. It needs Python 3.11 or newer and the .NET 10 SDK. `-WakeWord` adds the wake word, `-Check` reports what is missing, and `-Register claude,cursor,codex` lets those apps use Spino's tools too. The tools are described in [`spino-tools/README.md`](spino-tools/README.md).

Something does not work? T-Rex's log has lines that start with `spino_`.

[بالعربي](docs/SPINO.ar.md)
