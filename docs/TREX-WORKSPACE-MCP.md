# T-Rex workspace MCP

Include `Use T-Rex workspace MCP` in a project request to select this execution path. T-Rex also selects it for explicit `.blend` builds led by Antigravity on Windows where command auto is unavailable. Enable MCP and project read access. Ask and Plan expose enumeration, file metadata and bounded text reads. Build can create new files at exact task-declared paths when workspace writes are authorized. Existing files are preserved.

## Workspace operations

- `list_entries`, `search_files`, `inspect_file`, and `read_text` report paths, existence, metadata, bounded search matches, and SHA-256 versions. `read_text` covers UTF-8 text up to 16 KiB. `read_chunk` returns up to 32 KiB of bytes as Base64, the next offset, and a file version to use when resuming a read. `hash_file` streams SHA-256. The same configurable workspace I/O budget covers hash, copy, move, and quarantine, with a default of 2 GiB per operation.
- Search visits at most 10,000 directory entries and reads at most 32 MiB of text per call. Results indicate truncation. Large copies stream into a temporary file and publish it after the expected source SHA-256 matches. Cancellation removes the staged copy. A cancelled copy restarts from the beginning.
- `create_text` and `create_directory` create declared outputs and their parent directories. `patch_text` applies ordered exact replacements with an expected SHA-256. A stale hash or ambiguous match fails before publishing the patch.
- `copy_file` copies a versioned regular file. `move_file` renames or moves a versioned file with both paths declared. Both preserve existing destinations. `quarantine_file` requests destructive-action approval and moves the versioned file to `.trex-mcp-recovery` inside the workspace.
- Writes use same-directory temporary files and atomic publication. Within a T-Rex process, mutations for a workspace share a lock. Hashes are checked again before replacement where applicable. An external editor can still race the final filesystem operation.
- `convert_audio` uses installed, granted FFmpeg to convert WAV to a new declared FLAC artifact. T-Rex streams process output, records the exit code and runs a header check before publishing. The conversion runs with fixed arguments, a bounded input and a timeout. Project command permission is separate from file-write permission.

## Reviewed project scripts

Include `run_script` in a Workspace MCP Build request. The tool offers installed runtimes that pass a version probe. It supports PowerShell script files, Node.js scripts, and isolated CPython scripts. A Windows Store alias does not qualify as an installed interpreter.

The request must supply a script SHA-256, project-relative working directory, and literal arguments. T-Rex shows these for approval and rechecks the fingerprint before launching. The script runs with the user's OS permissions and can access resources beyond the working directory. T-Rex supplies a limited environment, caps retained output, and applies a timeout and process-tree cleanup. The tool reports stdout, stderr, and the actual exit code. It does not accept raw shell strings or automatically replay a command.

## Blender

Enable project writes and command execution separately. In Tools, grant Blender access to the selected project. Use an existing, reviewed `.py` script and declare the exact new `.blend` output. T-Rex requests a separate approval for the script and its SHA-256 fingerprint. It launches installed Blender with fixed arguments, checks the saved file and reopens it with automatic Python execution disabled. The result uses the normal artifact and recovery records.

Blender runs a user-approved Python script with the operating system permissions of the T-Rex process. Review the script before approving. The tool has no arbitrary shell or executable argument.

## Providers

Codex receives an invocation-scoped stdio MCP configuration. T-Rex requests Codex's native read-only sandbox and disables its shell tool for this route.

Antigravity uses its documented workspace MCP configuration and a custom agent. In **Settings → Agents & Providers**, select **Set up workspace MCP**. T-Rex asks before adding the two project-local entries, preserves unrelated servers, and launches a read-only check. The CLI equivalent is `trex workspace-mcp configure-antigravity --project <existing-directory>`. The executable path must match the T-Rex process that hosts the workspace.

T-Rex leaves Antigravity's Allow, Ask and Deny policy in force. Headless calls need exact provider-native MCP grants. If native policy blocks the call, use a provider with a verified route. A binding with a different definition needs manual review before T-Rex will replace it.

Create `.agents/agents/trex-workspace.md` with this definition.

```yaml
---
name: trex-workspace
description: T-Rex workspace tools
mainAgent: true
subagent: false
commandExecutionPolicy: off
inheritMcp: true
tools:
  - view_file
---
Use the T-Rex workspace MCP server for workspace operations.
```

In `.agents/mcp_config.json`, add a `trex_workspace` stdio server. Use the absolute path to the T-Rex executable currently running. Its argument is `--workspace-mcp-relay`. When running a DLL via `dotnet`, set the command to that absolute dotnet executable path and put the absolute DLL path before `--workspace-mcp-relay` in `args`. Set `timeoutSeconds` long enough for script approval and execution. The relay gets its pipe endpoint at launch. It has no persistent grant.

The native policy uses `mcp(trex_workspace/<tool_name>)`, for example `mcp(trex_workspace/list_entries)`. Grant only the operations the workspace should support. T-Rex applies its own permission checks each time because provider authorization alone does not grant access to the workspace or authorize running a script.

- [Antigravity headless permissions](https://antigravity.google/docs/cli/headless/)
- [Antigravity workspace MCP](https://antigravity.google/docs/cli/mcp/)
- [Antigravity custom agents](https://antigravity.google/docs/subagents?tab=cli)

## Windows 10 verification

Codex `gpt-5.6-sol` completed session `20261118-223225-cb9ea9`. Antigravity CLI 1.5.11 with `gemini-3.8-flash-low` completed session `20261118-223515-717824`. Both sessions recorded the separate script approval, created the exact text fixture, and produced and reopened a 426,550-byte `.blend` using installed Blender 4.5.13. Both recorded zero provider-native shell launches. The Antigravity test used a disposable native session policy with exact MCP grants and explicit denials for native commands and native writes.

In Antigravity session `20261118-223742-f88df9`, the native policy denied `inspect_file` even though the same operation had an Allow rule. Enumeration still worked. T-Rex recorded no broker invocation for the denied operation.

Antigravity session `20261118-223827-877b87` repeated the Blender build with an ordinary `.blend` request and verified automatic route selection on Windows 10.
