# Unified capabilities and evidence

Tools is the user-facing capability hub. A capability describes an outcome; a Skill supplies workflow instructions; a tool/MCP supplies executable operations or data; a connector supplies account-backed access. One row can be both a tool and a connector. Native applications that only exchange files do not become authenticated live integrations.

`CapabilityHub` is a read-only projection, not a manager. It consumes the existing SkillManager registry/catalog, ConnectionService, ConnectionCheckStore, adapter capabilities, department definitions and profile permissions. Search filters a local snapshot. Opening Tools does not refresh a remote catalog, start a server, authenticate an account, run an agent or overwrite native provider configuration. Cards are displayed in batches of twenty. Explicit refresh rebuilds local observations.

## Evidence and lifetime

- Installed means a T-Rex package exists. It does not establish runtime dependencies, permission, account validity or provider use.
- Configured means the required local configuration exists. Saved credentials do not prove current authenticated access.
- Connected in a tool row means a matching successful MCP initialize/list-tools observation no older than fifteen minutes, or current matching agent evidence. Future-dated handshake observations are rejected.
- AI-tested means the existing connection owner retains a matching successful agent/tool observation under its twenty-four-hour policy. The observed agent is identified. This does not certify every tool or every compatible adapter.
- Instruction validation is file/inventory/hash evidence. Supplied instructions never prove that an agent followed them.
- Account expiry and service scopes are often unavailable. The UI explicitly says they are unreported rather than inventing them. Unsupported service authorization remains a manual setup limitation.

The connection fingerprint now stores a SHA-256 digest of canonical package/invocation identity, including argument boundaries, environment and bearer selection. Raw secrets are not persisted by the fingerprint. Earlier fingerprint strings remain in existing records but no longer match, so they require rechecking. No destructive migration or registry replacement occurs. Credential changes through the existing secure-store owner already invalidate observations.

## Permissions and repair

Compatibility uses `SkillManager.ProviderCompatible`: instruction restrictions and adapter Skills support matter; historical native-MCP lists do not exclude the existing T-Rex gateway. Deny and invalid permission values revoke readiness and connection tests. Per-task Ask remains distinct from permanent permission. Profile file, command, network, browser and MCP limits remain authoritative.

The hub routes per-Skill denials to the existing permission editor. Profile denials open the existing profile permission component inline; the separate command-approval policy flag is exposed explicitly so legacy settings can be repaired. Privacy/local-only routing is not bypassed. Source, package and executable configuration identity are rechecked after the review dialog before its action executes. Dispatch still rechecks original permissions and grants.

Setup reuses SkillsPage, SkillSetupService, ConnectWizard, credential storage and the enforcing gateway. Installation, account setup, attachment, handshake and optional AI test remain separate. Updates/removal/rollback are available through Advanced management. Cancelled setup preserves completed installations. No new installer, credential store, provider connector, task engine or memory database was introduced.

## Team, task and memory integration

Recommendations use existing department requirements and bounded project-filename heuristics. The current project's department override is respected. Automatic relevance now distinguishes the twelve bundled workflows instead of supplying all installed department workflows to every ordinary request. Explicit user selections retain their existing override behavior. Unknown custom instruction handling remains compatible with existing behavior; this is a transparent lexical resolver, not semantic capability discovery.

The existing request engine still filters actual permissions, provider support, tools, privacy and availability at dispatch. Checkpoints now retain bounded required capability and selected package/tool identifiers. Scoped working handoffs include those requirements without granting access. Existing operational memory retains tool names, failures and command provenance; setup diagnostics stay in their connection owner rather than being automatically promoted to durable memory. Old permission and project-isolation boundaries remain unchanged.

## Internal surfaces

Project terminal actions route to the existing user-owned ConPTY surface. Agent processes keep hidden redirected execution and separate observed terminal tabs. Browser-engine and navigation failure remain internal until an explicit external-browser action. Observed provider pages have separate browser state; Pause team/Resume team does not claim control of an agent's authenticated browser session. Official authentication flows remain explicit trusted/manual actions.

See `reports/trex-unified-capabilities-delivery.md` for final verification, strict headless evidence, limitations and exact manual launch paths.
