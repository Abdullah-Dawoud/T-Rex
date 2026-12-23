# Roadmap

Each idea is checked against four questions: does it solve a common problem, does it belong in T-Rex, can it be done well now, and would it weaken security or reliability? What is done is in the [changelog](../CHANGELOG.md). Have an idea? [Open a discussion](https://github.com/Abdullah-Dawoud/T-Rex/discussions).

## Next

| Item | Why |
| --- | --- |
| T-Rex on real Macs and Linux desktops | CI builds, tests and starts it there, but nobody has checked every screen by hand. |
| Spino on macOS and Linux | Its control of the computer is built on Windows today. |
| A Git worktree for each agent that writes | Agents are kept apart by file ownership now, which is weaker for broad changes. |
| GitHub issues and pull requests | "Fix issue 12", "open a pull request", with a small view for it. |
| Budget limits | Stop or warn when the usage an agent reports passes a limit. Never estimated. |

## Later

| Item | Reason for waiting |
| --- | --- |
| Remote projects over SSH, WSL and dev containers | Every agent would have to run inside the remote system; it needs a design first. |
| Scheduled requests | They need clear rules for changing files while nobody is there. |
| Settings in sync between computers | Needs an end-to-end encrypted design. Export and import work today. |
| Skill catalogs of an organisation | The catalog format allows it; catalogs must be signed first. |

## Not planned

| Item | Reason |
| --- | --- |
| Any command or script as an "agent" | It defeats the safety model of the adapters. |
| A T-Rex account or cloud | Your work stays on your computer. |
| Showing a model's hidden reasoning | It is not the agent's answer, and it misleads. |
| Telemetry by default | Only ever opt-in, if at all. |
| Paid signing certificates | Packages carry T-Rex's own signature; see [DEVELOPMENT.md](DEVELOPMENT.md#signing). |
