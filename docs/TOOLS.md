# Tools

Tools is the one place to find, install, enable and manage everything T-Rex can use. It replaces the separate Skills page, the
hidden GitHub library section, the production-tools and extensions sections, and the MCP diagnostics views.

## What is listed

One list, with a type on every row. The type decides how the capability installs and is managed; it never decides where it is listed.

| Type | Owner | Install and management |
| --- | --- | --- |
| Skill | `SkillManager` (`skills/installed.json`) | Review and install from the reviewed catalog or from GitHub, folder or zip. Enable, disable, permissions, update, remove, per-team availability. |
| MCP server | `SkillManager` + `McpProbe` | Add, import from other AI tools, connect, check, local diagnostic, enable, remove. Shown as connected only after a real check. |
| Connector | `ConnectionService` | Account sign-in and checks. |
| GitHub project | `IntegrationManager` (the GitHub library) | Install command, guided install, mark installed, uninstall. Each entry keeps its repository, license, requirements and concerns. |
| Program | `ProductionTools` | Verified portable release, use an existing executable, verify, per-workspace grant, uninstall the managed copy. |
| Extension | `GraphifyExtension`, `CiscoSkillScanner` | Managed packages with their own settings. |

## Architecture

`ToolsCatalog.Build` (Trex.Core/Connections/ToolsCatalog.cs) turns every owner into `ToolRow` values:
name, summary, type, origin, status, installed, enabled, teams, agents, source and provenance. It is read-only. It does not install,
probe, sign in or grant access. Rows come from:

1. `CapabilityHub.Build`: skills, MCP servers, connectors and built-in integrations.
2. `IntegrationManager.Views`: the GitHub library.
3. `ProductionTools.Catalog`: programs on this computer.
4. The extensions.
5. `SkillManager.DiscoverUnregistered`: skill folders found in the skills directory that are not registered.

Adding a new capability to any owner makes it appear. There is no per-capability UI code. `ConnectionsPage.Hub.cs` renders rows and
dispatches each action to the owner of that type.

## Dynamic discovery of custom skills

Copy a folder that contains a `SKILL.md` into the skills folder. It appears in Tools as `Custom · found in skills folder`, status
`Found, not registered yet`. It is not loaded and no agent can use it. **Register** copies it, runs the security scan, shows the
result, and installs it disabled until it is made available to a team. A folder with a broken `SKILL.md` is listed with the reason.

## Teams and agents

A row lists the teams that recommend it and the agents that can use it. A team filter narrows the list. **Available to teams** on an
installed skill or MCP server adds or removes it for a team. Recommendations never install or attach anything.

## Safety

- Nothing installs without a review dialog that states the source, permissions and requirements.
- Install commands for GitHub projects run only after the exact command is shown and confirmed, for the current user, without administrator rights.
- Downloads use the verified downloader. Archives are extracted by `VerifiedArchive`, which refuses links, junctions, path escapes and oversized content.
- Removing a managed install never touches project files or user data.
