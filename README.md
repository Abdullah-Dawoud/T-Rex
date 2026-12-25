<p align="center">
  <img src="src/Trex.Desktop/Assets/trex-512.png" alt="T-Rex" width="112">
</p>

<h1 align="center">T-Rex</h1>

<p align="center">
  <b>Say it. It gets done.</b><br>
  A whole team of AI agents for the big work, and a voice that runs your computer.<br>
  One free, open-source app for Windows, macOS and Linux.
</p>

<p align="center">
  <a href="https://github.com/Abdullah-Dawoud/T-Rex/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/Abdullah-Dawoud/T-Rex?label=release&color=5b7cfa"></a>
  <a href="https://github.com/Abdullah-Dawoud/T-Rex/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/Abdullah-Dawoud/T-Rex/actions/workflows/ci.yml/badge.svg?branch=main"></a>
  <a href="LICENSE"><img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-2ea44f"></a>
  <img alt="Windows, macOS, Linux" src="https://img.shields.io/badge/runs%20on-Windows%20%7C%20macOS%20%7C%20Linux-555">
</p>

<p align="center">
  <a href="#install"><b>Install</b></a> ·
  <a href="#what-you-can-say">What you can say</a> ·
  <a href="#how-it-works">How it works</a> ·
  <a href="#questions">Questions</a> ·
  <a href="docs/README.md">Documentation</a>
</p>

<p align="center">
  <img src="docs/images/hero.png" alt="T-Rex with a finished team request, and Spino's small window floating over it" width="100%">
</p>

You already have powerful AI. Today it lives in separate windows that know nothing about each other, and you carry the work between them. **T-Rex puts it all to work together.** You say what you want once. Agents plan it, build it and check each other, while you keep the last word.

And when you just want something done on your computer right now, you say it out loud, and **Spino** does it.

## Two sides, one app

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>T-Rex: a team for the big work</h3>
      Describe the result you want. T-Rex plans it, gives each part to the agent that fits it best, runs the parts side by side, and has the work reviewed before it reaches you.
      <br><br>
      Code, research, documents, design, video: whatever your agents can do, they now do together.
    </td>
    <td width="50%" valign="top">
      <h3>Spino: hands for right now</h3>
      Speak, and your computer moves. Spino opens programs, fills in forms, finds and sorts files, writes messages, draws, designs and builds.
      <br><br>
      It works with the programs you already use, in the background, while the mouse stays yours. Spino controls Windows computers.
    </td>
  </tr>
</table>

One switch at the top of the sidebar moves between them. Each can offer work to the other, and you decide.

## Why people keep it open

- **One request instead of ten chats.** No more copying an answer from one AI into the next.
- **Your own agents, your own plans.** Use the subscriptions you already pay for, a free model, or one that runs on your computer.
- **Speed you can feel.** Agents work side by side. Spino does several steps in one go and uses a program's own controls where it has them, instead of hunting for buttons.
- **Nothing happens behind your back.** You see every step, every changed file and every cost, and you can take a Git project back to where it was.
- **It is yours.** No account, no tracking, no T-Rex server. The code is open for anyone to read.

## Install

**Windows:** download **[T-Rex-Setup.exe](https://github.com/Abdullah-Dawoud/T-Rex/releases/latest/download/T-Rex-Setup.exe)** and open it. That's all. Or paste this in PowerShell:

```powershell
irm https://raw.githubusercontent.com/Abdullah-Dawoud/T-Rex/main/install.ps1 | iex
```

**macOS and Linux:** paste this in the terminal:

```sh
curl -fsSL https://raw.githubusercontent.com/Abdullah-Dawoud/T-Rex/main/install/trex-install.sh | sh
```

Nothing else to install first, and no administrator rights. Already have T-Rex? Press the update button in the app; your chats, settings and projects stay.

| | Download | On disk |
| --- | --- | --- |
| Windows, with Spino | about 175 MB | about 410 MB (half of it is Spino) |
| macOS and Linux | 80 to 90 MB | |

> [!NOTE]
> The app has no paid publisher certificate yet, so Windows may show "Windows protected your PC". Choose **More info**, then **Run anyway**. Every package is checked against T-Rex's own signature before it is installed. More in the [install guide](docs/INSTALL.md).

Three steps, and you are working:

1. **Connect an agent.** T-Rex finds the ones you already have: Claude Code, Codex, OpenCode, Antigravity and more. An API key or a local Ollama model works too.
2. **Ask for something.** Leave the team on Automatic if you are not sure.
3. **Talk to Spino.** Press `Ctrl+Alt+Space` in any program and say what you want.

## What you can say

Use your own words. There are no commands to learn.

| To Spino | What happens |
| --- | --- |
| "Tell Sara on WhatsApp I'm ten minutes late" | It finds Sara, writes the message, and waits for you to press **Send** |
| "Fill in this form from my CV" | It reads every field at once, fills them in, and leaves the submit button to you |
| "Put this month's receipts in one Excel sheet" | It reads the files, makes the sheet and opens it |
| "Draw a house with a red roof" | It opens a drawing program and draws it in front of you |
| "Make it darker, turn the sound down and open my project" | Three things, one sentence, done |

| To T-Rex | What happens |
| --- | --- |
| "Add online ordering to this site" | One agent plans, others build and test, another one reviews |
| "Compare these three contracts and write a summary" | Agents read in parallel and hand you one document |
| "Find out why the tests fail and fix it" | You see every step and every changed file, and can undo it all |

<p align="center">
  <img src="docs/images/spino.png" alt="A chat with Spino, with a message waiting for Send or Cancel" width="100%">
</p>

## How it works

<p align="center">
  <img src="docs/images/how-it-works.svg" alt="You ask, a leader plans, agents work side by side with one shared memory, the result is reviewed, and you accept it or undo it" width="100%">
</p>

- **No agent starts from zero.** They share one project memory, one set of skills and one set of tools.
- **Your best model is saved for the hard parts.** If an agent fails or runs out of quota, its work moves to the next one, and you keep going.
- **Your services join in.** Connect the online services you use (MCP servers) once, and both T-Rex and Spino can work with them.
- **You stay in charge.** T-Rex asks before it changes files, shows every change, and can put a Git project back as it was.

<table>
  <tr>
    <td width="50%"><img src="docs/images/graph.png" alt="The graph of a request: agents, tasks and tools"><br><b>See who did what.</b> Every agent, task and tool of a request in one live picture.</td>
    <td width="50%"><img src="docs/images/usage.png" alt="Tokens, cost and time of each agent"><br><b>See what it cost.</b> Tokens, money and time for each agent, as the agent reports them.</td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/tools.png" alt="The library of skills and tools"><br><b>One library for all of them.</b> More than 200 skills, tools and programs. Each says its size and whether it runs well on your computer. Set one up once and every agent can use it.</td>
    <td width="50%"><img src="docs/images/spino-settings.png" alt="Spino's settings, with How Spino works"><br><b>Watch it, or let it fly.</b> Spino can work behind the scenes at full speed, or click and type in front of you.</td>
  </tr>
</table>

## What Spino will not do

Handing someone your computer takes trust, so these limits are built in:

- **Send a message by itself.** Spino's own tools write it and stop. It goes when you press Send, exactly as the card shows it.
- **Delete or end things quietly.** Its own tools need your yes for that. A service you connected asks before its first use, and again before it sends, deletes or pays.
- **Touch what is dangerous.** Formatting a drive, deleting system folders, turning off the antivirus and reading saved passwords or private keys are refused, even if you say yes.
- **Get in your way.** Say stop, press **End**, or talk over it, and everything it started ends.

More about it in the [Spino guide](SPINO.md).

## Questions

<details>
<summary><b>Is it free?</b></summary>
<br>
T-Rex is free and open source. The agents and models keep their own prices: use a subscription you already have, a free model, or one that runs on your computer.
</details>

<details>
<summary><b>Do I need to know programming?</b></summary>
<br>
No. Describe what you want in your own words. When a task needs a tool you don't have, T-Rex offers one from its library and sets it up.
</details>

<details>
<summary><b>Where does my data go?</b></summary>
<br>
There is no T-Rex account, server or tracking. Chats, memory and settings stay on your computer, and keys stay in the system's secure store. The agents and models you choose receive what they need to do the work, under their own terms. See <a href="docs/SECURITY.md">Security and privacy</a>.
</details>

<details>
<summary><b>Which agents work?</b></summary>
<br>
Claude Code, Codex, OpenCode and Antigravity are stable. Hermes, Ollama and any model with your own API key are in beta. See <a href="docs/AGENTS.md">Agents</a>.
</details>

<details>
<summary><b>What does Spino need?</b></summary>
<br>
A Windows computer and one model. A free Groq key is the fastest way to start; without a key, Spino uses an agent you already have. The wake word is recognised on your computer and is off until you turn it on.
</details>

<details>
<summary><b>What is still on the way?</b></summary>
<br>
Spino for macOS and Linux: today it controls Windows only. T-Rex runs on all three; it has been used by hand on Windows 10, and the other systems are built and tested automatically for each version. See <a href="docs/PLATFORMS.md">Platforms</a> and <a href="docs/FEATURES.md#known-limits">Known limits</a>.
</details>

## Build it yourself

You need the .NET 10 SDK.

```sh
git clone https://github.com/Abdullah-Dawoud/T-Rex.git
cd T-Rex
dotnet run --project src/Trex.Desktop
```

On Windows, `.\start-trex.ps1` also sets up Spino's tools. There is a terminal command too: `trex help`.

| | |
| --- | --- |
| [Features in detail](docs/FEATURES.md) | Everything T-Rex does, and its limits |
| [Architecture](docs/ARCHITECTURE.md) | How the code is put together |
| [Development](docs/DEVELOPMENT.md) | Building, testing, packaging |
| [Contributing](CONTRIBUTING.md) | How to help |
| [Changelog](CHANGELOG.md) | What is new |

**Like where this is going?** Give the project a star so more people find it. Ideas and questions are welcome in [Discussions](https://github.com/Abdullah-Dawoud/T-Rex/discussions), and problems in [Issues](https://github.com/Abdullah-Dawoud/T-Rex/issues).

## License

[MIT](LICENSE). Made by [Abdullah Dawoud](https://github.com/Abdullah-Dawoud).
