# Decisions

Deliberate exceptions, one short entry each, with the reason and the date. An exception written down is a decision; the same exception
remembered is how two lists drift apart again.

## 2026-12-08 — ExecutionReview stays outside `SessionStatusText.NeedsNextStep`

`SessionStatus.ExecutionReview` is not treated as an ending that owes a next step, although a person who reaches it is still waiting on
something.

Reason: that ending is already taken by two specific affordances, "Inspect changes" and "Select a read-only agent". Adding it to
`NeedsNextStep` would give it the generic recovery set as well, which would offer a retry beside an inspection that must happen first.
Engine parity for this ending is a later job, not a reason to invent a third shape now.

## 2026-12-08 — Open question: may a run the person stopped be picked up later?

Left exactly as it is. A session the person explicitly stopped ends as `Cancelled`, and `RequestEngine.CanContinue` does not treat that as
continuable, so no continue is offered for it. This is existing behaviour, not something changed here.

The question is the owner's: whether a stopped run should be resumable later, and under what conditions. It is open, and it is batched with
the other product questions he is owed rather than answered in a lane.

Why a stopped run cannot be continued, recorded next to that question: the stop path is a cleanup path. It cancels the tasks that were
queued, so the task that never started is left `Cancelled` and `QueuedAtInterruption` is never set on it. A crash does not clean up, which
is why a crashed session does set that flag and can be continued. Whoever answers the question above should answer it knowing that the
difference is deliberate cleanup, not a missing line.
