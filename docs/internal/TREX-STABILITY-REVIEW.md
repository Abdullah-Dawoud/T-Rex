# T-Rex stability review

## Approval failures

Request classification previously treated the isolated words “order” and “check out” as transaction requests. The transaction patterns now require an action and its payment or purchase context. T-Rex still requires an explicit decision when a connected tool proposes a sensitive operation. Native provider tools retain their own permission checks. T-Rex removed Antigravity's permission bypass flag and Gemini CLI's unrestricted approval mode.

The project-specific workspace policy applies only to the host's classified project-write gate. It requires both the saved global preference and explicit project authorization. Command and tool gates use their existing scoped rules. Home and Activity render the same pending records. Equivalent classified requests share one record while each caller keeps independent cancellation.

## Runtime and recovery

The prior five-minute planning budget was separate from the provider invocation deadline. Both could end an otherwise healthy request. New requests have unlimited planning, execution, and tool duration by default. Setup and health probes remain bounded. Explicit non-default legacy limits carry forward, and saved in-progress budgets remain attached to their requests. Custom timeout settings distinguish provider calls, request stages, and supported host tool calls. Provider quotas and count-based safety budgets still apply.

The inactivity monitor reports a quiet provider and leaves it running. It does not diagnose a deadlock from silence. Recovery treats observed writes, commands, and unclassified tool work conservatively. Known read-only file events no longer count as evidence of a write. Existing checkpoint inspection continues to block replay when side effects remain uncertain.

## Antigravity model identity

`agy models` publishes reasoning variants as distinct slugs. T-Rex groups matching siblings in the picker, shows supported effort levels separately, and keeps the exact slug in saved preferences and execution arguments. A cached catalog carries its last verification time. Live verification requires a signed-in provider account.

## Release criteria

Run the relevant core and desktop regressions before packaging. Test a real desktop startup on every supported operating system. Treat unsigned packages as review artifacts and require separate authorization for publication.

## Verification

The Windows x64 review package passed its 272-file manifest check and opened a real window on Windows 10. The process shut down normally with exit code 0. The focused suites passed 91 core and 64 desktop tests. They include a custom planning timeout, a planning failure after a read-only event, synchronized Home and Activity approvals, and model persistence with the exact provider variant.

The local NuGet advisory check could not connect to the feed. Linux and both macOS architectures still need native build and smoke evidence. Live Antigravity inference and permission exchanges also need verification with a signed-in account.
