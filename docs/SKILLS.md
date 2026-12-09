# Skills

A **skill** adds know-how or a tool that agents can use. It is separate from an agent adapter: an adapter connects T-Rex to an agent; a skill gives agents something extra to work with.

T-Rex supports two kinds:

| Kind | What it is | How agents get it |
| --- | --- | --- |
| **Instructions** | A folder in the open [Agent Skills](https://agentskills.io) format: `SKILL.md` (name, description, instructions) plus optional references and scripts. | T-Rex gives enabled agents the skill instructions and access to the folder when relevant. |
| **Tools (MCP)** | A Model Context Protocol server: a pinned local command (`npx …@version`, `uvx …==version`) or a hosted `https` endpoint. | T-Rex supplies tools and resources through its capability gateway. Tool access follows connection permissions, independent of the selected agent's native configuration format. |

**T-Rex never runs skill content itself.** Agents use skills inside their own permissions and sandboxes. A skill cannot widen what an agent may do.

## The catalog

The built-in catalog ships reviewed instruction skills and MCP tools, plus twelve offline department workflows. Selection criteria, sources, and the candidates that were rejected are in [reports/skills-research.md](../reports/skills-research.md). Every entry shows its author, licence, version and date, trust level, declared capabilities, account and program requirements, risk, and available popularity evidence with its source and date. Repository stars describe the entire repository, not skill downloads or proof of quality.

Every entry also carries a **guidance** line, separate from the one-line description: what the entry is, what it is good for, when it fits and when it does not. The description is what a person reads in a list; the guidance is what an agent reads when it chooses in Auto or Full access, so it is written as statements about the skill, never as instructions to the reader. A catalog entry without it is not offered.

An MCP entry here carries the same evidence as one in the MCP catalog: the repository, the commit the licence and README were read at, and a SHA-256 for each file. `McpCatalog.Proven` reads that record, and the Catalog tab offers a server only when its own entry has one, whichever of the two files the entry arrived in. Three hosted servers publish no repository at all (Microsoft Learn, DeepWiki, Linear), so there is nothing to check: their entries say so in plain words and they are left out of the Catalog tab. The servers that need no account of their own live in the MCP catalog, which is what the Tools page's Catalog tab builds from; this file keeps the ones that need a metered account, plus those three.

Every entry has a cost label: **LOCAL** (runs on this computer, needs no service), **FREE**, **FREE TIER** (a free plan with limits, from the service's own pricing page) or **PAID**, plus **API KEY REQUIRED** when it needs a key.

**Installed** shows the shared T-Rex installation registry. **Available** searches name, purpose, category, repository, capability and tags. Its Context filter offers compatible providers, project recommendations, team recommendations, updates and setup needs. Project recommendations use at most 128 top-level filenames, never source contents or a model call; they are suggestions rather than compatibility evidence. Team recommendations reuse the selected department's requirements. **Advanced** holds packs, updates, source references and custom import. **Details** shows a per-provider compatibility explanation before installation.

Source discovery references checked on 2026-10-26: [OpenAI skills](https://github.com/openai/skills), [Anthropic skills](https://github.com/anthropics/skills), and the [Agent Skills specification](https://agentskills.io/specification). Existing catalog payloads retain their individual pinned commits and historical metadata dates; checking a publisher's repository does not re-review every payload. These references are not an execution allowlist. Custom imports remain unreviewed content regardless of the repository owner. Individual licenses and provider requirements still apply.

Tiers: Recommended, Popular, Community, Advanced, Requires account, Requires local dependency.
Categories: Developer, Testing, Debugging, Security, Git & GitHub, Web, Research, Documents, Data, Design, DevOps, Productivity, Efficiency, Automation, Routing & Providers. Routers and model providers are connections, not skills: the Routing & Providers category points to the Agents page, where they are set up per agent.

Efficiency tools: **Repomix** (packs a repository into one compact file; its compress mode keeps only signatures, which the project says saves about 70% of tokens; T-Rex has not measured this). T-Rex Memory supplies project-scoped context and handoff; current source remains authoritative. **Windows-MCP** (Automation, Windows only, Community, high risk) lets agents operate the desktop; T-Rex asks before every use.

**Packs** select several skills at once (Recommended starter pack, Developer Essentials, GitHub Workflow, Web App Builder, Research, Local / Private, DevOps, Security, Token Saver, Documents & Data). A skill already installed is never installed twice. First-run offers only the starter pack, unticked.

## One-click install

**Install** does, in order:

1. Validates the catalog entry (id, safe file paths, pinned commit, a SHA-256 for every file, `https` for hosted servers, no shell characters in MCP commands).
2. Checks operating system, minimum T-Rex version and required programs (Node.js, uv, Python, `gh`, a deploy CLI, Chrome…). A missing program shows **Dependency missing**. T-Rex installs supported user-level prerequisites or opens the official setup page.
3. Shows the permissions the skill declares and lets you set each one to **Always allow**, **Ask each time** or **Don't allow** (community skills start risky permissions at **Ask each time**); offers to add the account key now or later.
4. Downloads each file from the pinned commit on `raw.githubusercontent.com` and checks its SHA-256. One mismatch and nothing is installed.
5. Installs into the T-Rex data folder (`skills/<id>`), registers and enables it.

All downloaded instruction sources receive path, commit, per-file checksum and size validation regardless of their claimed trust level. HTTP redirects are refused. Responses are streamed with byte and time limits. Incomplete GitHub trees, links, duplicate destination paths, unknown permission values and oversized responses fail safely. No repository setup script is executed. Executable support files add a command permission that defaults to Ask each time when no reviewed choice exists.

T-Rex accepts required YAML strings in plain, quoted, folded (`>`) and literal (`|`) forms. Duplicate required fields, tags, aliases and collections are rejected. This is a deliberately bounded parser, not a complete YAML implementation. Older T-Rex display names remain importable and are labeled as legacy instructions rather than conforming Agent Skills names. `allowed-tools` and other package metadata never grant T-Rex permissions.

## Install once and provider compatibility

`skills/installed.json` remains the single installation registry. Local imports with the same name and identical recorded content reuse the existing record. Provider copies and global native-provider configuration are not created or overwritten.

Each provider view separates installation, enablement, team attachment, compatibility, availability and supply to a task. Instruction skills require the adapter's explicit Skills capability and must satisfy the skill's provider restriction. MCP skills retain the existing permission-gated T-Rex gateway. Dispatch checks the selected provider again. Unknown instruction capability does not become compatibility.

Availability does not prove supply, and supply does not prove use. The two-provider regression runs the real Codex and Claude adapter code against local fake CLIs and inspects their captured prompts for the same installed `SKILL.md` path. It proves adapter supply, not live service certification or agent obedience.

Selected instruction packages are checksum-checked again at the request and supply boundaries. Added files, changed files, missing permission choices and package links cannot bypass the approval path. Package checks do not sandbox arbitrary natural-language instructions: provider permissions and T-Rex tool gates remain authoritative.

No terminal, no copying folders.

## Permissions and trust

Permissions a skill can declare: read project files, change project files, use the internet, control a web browser, run programs and commands, use Git, act on GitHub with your token, start an MCP tool server, read the clipboard. Higher-risk ones are marked.

- **Always allow**: included in every request.
- **Ask each time**: T-Rex asks when a request starts; skipped if you say no.
- **Don't allow**: never included.

T-Rex enforces this by including or leaving out the skill. What the agent may do once it has the skill is enforced by the agent's own sandbox and the approval settings.

Trust levels, shown on every card:

| Trust | Meaning |
| --- | --- |
| Official | Published by the company behind the tool or service it connects to (OpenAI, Anthropic, Microsoft, GitHub, Notion, Supabase…). |
| T-Rex Curated | An independent project reviewed for the catalog, pinned to a commit, every file checksummed (Superpowers, Caveman, Trail of Bits). |
| Community | A community contribution in the catalog (GitHub Awesome Copilot) or a skill you added from a GitHub link: pinned and checked, reviewed less deeply; shown with a warning, risky permissions start at **Ask each time**. |
| Local | Added by you from a folder, a `.zip` package or a custom MCP server. |

Skills that contain scripts start with "run commands" set to **Ask each time**.

## Accounts

Skills that work with an account say so on the card (**Requires account**) and stay visible before you connect them.

| How it connects | What T-Rex does |
| --- | --- |
| API key or token (GitHub, Notion, Linear, Sentry, Supabase, Brave Search, Tavily, Firecrawl) | **Add key** opens a dialog with a link to the provider's page where you create the key. The key goes to the system keychain and reaches the tool only as an environment variable (or bearer header for hosted servers). **Test connection** makes one read-only request to the provider (GitHub, Notion, Supabase) and shows the account name when the provider returns one. **Disconnect** deletes the key. A tool whose key is missing is not given to agents. |
| The tool's own sign-in (GitHub CLI, Vercel, Netlify, Cloudflare Wrangler, Render) | **Sign in** opens a terminal that runs the tool's own login command (for example `vercel login`); the tool keeps the sign-in. The command is limited to the skill's declared program and plain words, so catalog data can never become an arbitrary command. |
| OAuth-only hosted servers | Not in the catalog yet: T-Rex would need to run the provider's OAuth flow itself. |

T-Rex never asks for passwords.

## Updates

**Skills → Updates** lists catalog skills whose entry has a newer commit or version, with notes, and **Update all**. Updates are verified exactly like installs. Automatic updates are off by default.

A successful instruction replacement retains one previous package and its registry metadata. Details offers **Restore previous version**. Recovery validates every retained checksum, restores the old permission choices and never downloads or runs code. Failed promotion restores the previous directory. Corrupted recovery content is rejected without changing the current installation. Recovery is local to this T-Rex profile; MCP runtimes and external account state are not rolled back. The retention is one generation, not an unlimited version archive.

The catalog itself ships inside T-Rex and updates with T-Rex releases, so it works offline. A remotely updatable catalog is prepared but not switched on: it would be published as a release asset, covered by `SHA256SUMS.txt` and the release signature, and T-Rex would still validate every entry (pinned commits, file hashes, https-only hosts, restricted sign-in commands) and skip broken entries one by one. It stays off until release signing is configured.

## Your own skills

**Skills → Add your own**:

- **From a GitHub folder link** (`https://github.com/owner/repo/tree/<branch>/path`): T-Rex resolves the branch to a commit, downloads every file, refuses symbolic links and anything over 400 files or 20 MB, and records a hash of every file.
- **From a folder** on this computer: copied (never linked) into T-Rex.
- **Import a package** (`.zip`): extracted safely — no absolute paths, no `..`, no links, no device names, 20 MB and 400-file limits, sizes enforced while extracting.
- **Add an MCP server**: name, command, arguments, and optionally one secret (stored in the system keychain). It asks before each use.

A `SKILL.md` needs front matter:

```markdown
---
name: my-skill
description: One sentence on when to use it.
---
# Instructions
...
```

## When a skill breaks

At every start T-Rex checks each enabled skill: files present, `SKILL.md` readable, every file unchanged since install. A skill that fails is turned off with the message "This skill was disabled because it failed during startup: …". One broken skill never stops T-Rex. **Safe mode** starts with all skills off.

## Secrets

Tokens (for example a GitHub token for the GitHub skill) are stored with the operating system: Windows DPAPI, macOS Keychain, Linux Secret Service (`secret-tool`). If Linux has no keyring, T-Rex says so and uses a private file (`chmod 600`) that is not encrypted. Tokens reach MCP servers only through environment variables — never on a command line, in logs, diagnostics or exports.

## Creating skills for T-Rex

See [DEVELOPMENT.md](DEVELOPMENT.md#creating-a-skill).
