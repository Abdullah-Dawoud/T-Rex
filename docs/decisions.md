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

## 2026-12-23 — Tool sizes are read ahead, not while a card is drawn

`src/Trex.Core/Integrations/tool-sizes.json` holds the download or disk size of everything the library installs. `tools/tool-sizes.py` reads it
from where each tool is downloaded; run it again after changing a pin.

Reason: the versions are pinned, so a size read once stays right, needs no internet and costs nothing on every visit to Tools. Only agents
(which update themselves) are asked for live. The sizes are those of 64-bit Windows; other systems differ a little.

## 2026-12-23 — The ability finder ranks, it never chooses

`AbilityFinder` answers an agent that asked for something in its own words. It does not read the person's message and starts nothing. A tool
that this computer cannot run is refused at `tool_install`, with the lighter one named, unless the person said to install it anyway.

## 2026-12-25 — Spino builds in Revit with compiled code, inside limits

`SpinoRevitCode` compiles the C# a model writes against the installed Revit and its .NET, outside Revit, and a small add-in
(`Spino/Revit/addin.txt`, compiled on the person's computer too) runs it on Revit's own thread. Both talk through a folder in Spino's data
that only this user can read; no port is opened. The add-in is set up only after the person's yes, for this user, and Settings takes it out.

Reason: Revit's interface has too much for a fixed list of operations, and the mouse is slow and misses. Every name in the code is looked up
in the compiler: only Revit's model, showing and selecting, and plain calculation are allowed. Files, programs, the internet, reflection,
Revit's own dialogs and commands, and synchronizing or saving to the cloud are refused. One limit remains: saving and exporting through
Revit's own interface are allowed, so code can write Revit files where the person can. Tried against the published interfaces of Revit 2024
to 2027 and a stand-in; not yet in a real Revit.

## 2026-12-25 — Connected tools in Spino: one yes for each service, and one for each risky call

T-Rex's agents need a yes for every connected call that isn't known to only read. Spino is spoken to, and a question at each step would make it
useless, so the person agrees to a service once until T-Rex closes. A call that sends, deletes or pays, by its name, its own declaration or
(for tools that run what they are given) its arguments, still waits for a yes to exactly that call. `SpinoConsent` counts a yes only when the
person spoke after the question, so nothing on a page or in a result can agree for them; what they said is still the model's to understand.

The trade: a tool whose name hides that it changes something runs without a second question. T-Rex's permission switches hold as before.

## 2026-12-25 — Programs with a window outlive the agent that opened them

The job that contains an agent's programs still ends all of them when the agent is stopped or fails. After a run that ended well and was
allowed to write, programs that show a window are left open, with what they started; everything else ends as before.

Reason: "open it for me" was undone the moment the agent finished, and the check after it then reported a failure.
