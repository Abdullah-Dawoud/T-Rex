# Decisions

Deliberate exceptions, one short entry each, with the reason and the date. An exception written down is a decision; the same exception
remembered is how two lists drift apart again.

## 2026-12-08 — ExecutionReview stays outside `SessionStatusText.NeedsNextStep`

`SessionStatus.ExecutionReview` is not treated as an ending that owes a next step, although a person who reaches it is still waiting on
something.

Reason: that ending is already taken by two specific affordances, "Inspect changes" and "Select a read-only agent". Adding it to
`NeedsNextStep` would give it the generic recovery set as well, which would offer a retry beside an inspection that must happen first.
Engine parity for this ending is a later job, not a reason to invent a third shape now.
