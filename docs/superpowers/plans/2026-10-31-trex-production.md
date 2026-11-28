# Trex media production implementation plan

**Goal:** Deliver editable shot-based productions with reusable characters, real controlled animation, external audio assembly, recoverable jobs, and a compact Media utility plus expanded Studio.

**Architecture:** Existing RequestEngine remains the request/background owner. Production manifests live under the request's project, with references in existing sessions. A bounded production service executes individual shots and assembly through existing local media permissions and artifact writers. Project-scoped Memory receives approved decisions through its existing grant boundary. No separate agent orchestrator, installer, or voice-generation stack is created.

**Spec:** User attachment `80bd4e58-ea52-44ac-8a78-041a6bce1a9c/Pasted text.txt`.

The user explicitly authorizes direct implementation and independent engineering, security, and visual review. Preserve all dirty source and previous review outputs. Do not install weights, runtimes, GPU stacks, or use paid services. Figma and local TTS are not prerequisites.

- [x] Add validated editable Bible, scene, shot, asset, audio, job, and export models. Persist atomic manifests and recover interrupted work without replaying successful or locked shots.
- [x] Let selected text workers direct structured projects through RequestEngine; provide an explicitly labeled deterministic plan where no worker is available. Reuse existing recovery policies and record real agent/engine provenance.
- [x] Produce real controlled-animation shots with stable reusable original character assets. Stream frames to installed FFmpeg; assemble multiple shots and imported audio; verify duration, frame rate, codecs, dimensions, and hashes.
- [x] Extend reviewed local image capabilities where compatible, expose truthful hardware profiles, and document official model/runtime/license requirements. Never certify mock neural inference as real inference.
- [x] Integrate Media into the workspace panel with Image, Video, Projects, Jobs, Outputs, and Engines tabs. Expanded Studio provides storyboard, library, timeline, shot properties, approval/lock/regeneration, audio import, and export.
- [x] Demonstrate a 20–30-second multi-shot cartoon with actual motion and externally supplied audio, plus an editable arbitrary-duration episode and cancellation/restart/per-shot recovery.
- [x] Complete independent reviews, full Core/Desktop regression suites, full-size visual inspection, launcher checks, and an isolated runnable review build/report.

**Stop condition:** The local controlled-animation production path is genuinely usable end to end and verified. Installed neural models are used only when actually available and authorized. Missing model/runtime/native playback certification is stated precisely; no fake previews, automatic downloads, or unlimited single-shot promises are used.

