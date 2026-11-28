> Product name: T-Rex. Internal `trex` commands and T-Rex data identifiers remain compatible. UI maintenance controls are now under Memory > Advanced > Overview.

# Manual T-Rex Memory MCP configuration

These examples are documentation only. No client configuration was changed. Substitute the existing CLI executable and project folder. For an isolated test profile, set `TREX_HOME` in the child's environment. Keep `DOTNET_ROOT` pointing to the existing .NET installation if the Debug apphost requires it. The server binds one registered project; arguments cannot expand that grant.

Default launcher:

```text
trex memory mcp --project <absolute-project-folder>
```

Optional flags: `--write`, `--imports`, `--global-read`, `--global-write`, `--code-read`, `--cloud`, `--bundle <directory>`. Global write requires global read. Stdio cannot authenticate the downstream model or verify where a client forwards results. Grant only what that client may receive. These settings are not an invitation to edit user-global configuration automatically.

For retained knowledge at a past instant, use the read-only tool `memory.search_as_of` with arguments such as `{"query":"render runtime","as_of":"2026-01-15T12:30:00Z","limit":10}`. It uses the same fixed grants and current source checks as normal search. A file-backed summary may be withheld if the file changed. The equivalent CLI is `trex memory search --project <folder> --query "render runtime" --as-of 2026-01-15T12:30:00Z`. In the desktop, open **Memory → Past state**.

## Codex CLI/Desktop where stdio MCP is supported

Manually add an entry to the client configuration location supported by that installation:

```toml
[mcp_servers.trex_project]
command = "trex"
args = ["memory", "mcp", "--project", "/absolute/project"]
```

The command/args form is documented in the [Codex MCP transport configuration](https://github.com/openai/codex/blob/main/codex-rs/config/src/mcp_types.rs). T-Rex subprocess tests exercise initialize/list/call, fixed scope and denied writes. They do not prove a signed-in Codex Desktop session used the server.

## Claude Code

Example project configuration for a user to review and add manually:

```json
{"mcpServers":{"trex_project":{"type":"stdio","command":"trex","args":["memory","mcp","--project","/absolute/project"]}}}
```

See [Claude Code stdio configuration](https://code.claude.com/docs/en/mcp). No authenticated Claude run was performed.

## Gemini CLI

Example settings fragment:

```json
{"mcpServers":{"trex_project":{"command":"trex","args":["memory","mcp","--project","/absolute/project"],"trust":false}}}
```

See [Gemini CLI MCP server configuration](https://geminicli.com/docs/tools/mcp-server/). No authenticated Gemini run was performed.

## OpenCode

Example project fragment:

```json
{"mcp":{"trex_project":{"type":"local","command":["trex","memory","mcp","--project","/absolute/project"],"enabled":true}}}
```

See [OpenCode local MCP configuration](https://opencode.ai/docs/mcp-servers/). No authenticated OpenCode run was performed.

JSON/TOML example syntax follows primary documentation checked during implementation. Cross-agent interoperability is protocol-tested at the T-Rex subprocess boundary; actual external-client account runs remain unverified.
