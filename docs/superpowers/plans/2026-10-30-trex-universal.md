# Trex universal workspace implementation plan

**Goal:** Remove provider and identity leaks, restore normal text selection, and let the existing request engine use authorized media engines independently of conversational providers.

**Architecture:** Keep RequestEngine, SessionStore, permission gateway, installer, and artifact owners. Add operation-specific engine configuration and a focused studio backed by those owners. Use existing Avalonia, SkiaSharp, and installed FFmpeg. No model, runtime, credentials, or paid service is provisioned.

**Spec:** User attachment `31e12a05-2758-46d6-b1e5-cb47b976463d/Pasted text.txt`.

The user explicitly requests direct execution and opts out of design questions. Existing dirty source and review outputs remain in place; a new build/profile isolates review execution.

## Work and proof

- [x] Audit active identity and provider gates. Replace stale host instructions with authoritative Trex identity while retaining compatibility identifiers and historical content. Test provider-specific readiness and supported read-only recovery.
- [x] Replace disconnected paragraph selection with a formatted read-only answer scope. Verify actual headless pointer selection, clipboard, Unicode, code, shortcuts, and context actions. Report native OS coverage separately.
- [x] Add media-operation contracts and configured local engine dispatch through RequestEngine. Implement supported ComfyUI API integration with explicit local endpoint/workflow/model readiness, bounded verified files, cancellation, and current permissions. Test real loopback protocol/binary fixtures and independent text workers.
- [x] Integrate Image/Video Studio and Media Engines into existing navigation and capability hub. Expose only supported settings, reuse sessions/artifact previews/history, persist choices, and show hardware observations with explicit unknowns.
- [x] Exercise local SVG/PNG and FFmpeg outputs, inspect full-size UI captures, and complete engineering, security, and UX reviews. Fix concrete findings.
- [x] Run complete Core/Desktop suites without exclusions, launcher checks, syntax and whitespace validation. Deliver new isolated executable/profile and a report distinguishing real local results, simulated engine protocol proof, and unavailable neural models.

## Stop condition

Supported local production paths and configured engine protocol work end to end; selection and provider identity regressions pass; full regression suites and launcher checks pass. Unavailable neural weights, hardware, credentials, and native interaction are reported precisely, without fabricated success or automatic installation.
