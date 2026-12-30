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

## 2026-12-27 — The free library is searched, never carried

`Skills/tools-library.json` holds about 2,500 free tools, services and models with their page, license, a rating and, where the name could be
matched to the project, a package command. The whole list would cost an agent about 64,000 tokens, so it is never put in a prompt: `ability_find`
returns a few entries for a need, or for several needs at once. T-Rex does not install these tools; the agent runs the command under the person's
own command permission. Ratings are an editor's view and the answer says they are facts to judge, so an agent may combine, ignore or replace them.
`AbilityFinder` keeps what it saw on the disk for 20 seconds and looks again after an install.

A trial with a real agent on a 5-second video ad led to three changes. The media guidance told agents to build whatever their own tools could
not make by hand, so none of them searched and the voice was a robotic stand-in: it now names `ability_find` for the parts they have no good way
for, still with nothing required. The planner cut one short clip into six tasks, each started from nothing: work one agent can finish in one go
is now one task. The relay's check for a live pipe opened that pipe, which the bridge logged as a refused caller on every start: it now reads
the list of pipes.

## 2026-12-27 — T-Rex's open tools are the agent's own tools

Every `trex_control` tool reached Claude Code, Codex and OpenCode through the gateway's text form: the agent had to end its turn with a
`TREX_TOOL_CALL` line. Codex looked for `ability_find` in its own tool list, did not find it and went without. A request now also gets a second
lease limited to `TrexControlBridge.ReadOnlyTools`, the tools no call of which was ever put to the person, and the gateway hands it to the agent
natively. The bridge neither lists nor runs any other tool for that lease. The terminal and the browser tools that open, click or type stay with
the gateway and its question about each exact call, under Full Access too, so no approval changed.

## 2026-12-27 — A reply's shape never ends a request

A planner asked good questions with eight choices and no `goal_status`; T-Rex allowed six, refused the reply twice and ended the request. The shape
of a reply is now T-Rex's problem. `InteractiveQuestions.Parse` puts questions in order, `LeaderPlanParser` infers a missing status, and after one
correction round the plan is read leniently: an unclear order waits for the earlier tasks, an unknown agent becomes automatic, an unknown skill is
left out and named, never replaced. When nothing can be read, the same agent does the request without a plan. A person's task budget still stops
a plan, and work whose check is not named ends as "not checked", never as verified.

An agent that may write files can now ask and go on in the same request, up to three times. Before, the request stopped so the person could review
effects first. The continuation is told that earlier work may be saved, so it looks before repeating. Media generation still stops for that review.

A request that could not finish says "Not finished" and one sentence from `PlainProblem`: what happened and what to do. The provider's text and
T-Rex's own scheduling notes stay in the technical details, which no longer open by themselves.

## 2026-12-28 — One request, one session

A small design request used 3.3 million tokens in eleven agent processes. Each process loads about 35,000 tokens before it works and knows nothing of
the one before it. Three causes are gone:

- A connected tool that asks the person first ended the agent's run, and its answer started a new one. `HostedToolServer` now serves these tools to
  Claude Code, Codex and OpenCode inside the run, on a loopback address with a token for that run only. Every approval stays what it was; the call waits.
- Ordinary work was planned, done and reviewed by the same agent in separate sessions. The lead agent now starts on the whole request
  (`StartInOneSession`) and can hand parts back as tasks, to itself or to others of the team. Sensitive work, even spreading and work the person gave
  to an agent by name keep the planning route. In a team, the files really changed decide afterwards whether the fresh review is due.
- A question ended the run. `ask_person` asks inside it, also to show a plan the person wants to see first.

No prompt orders, bans or describes one kind of work any more: the media instructions, the 3D rule and the guessed team's text are gone, and the rest
says how things are, not what an agent must do. Limits that protect the person stay in T-Rex's gates, which never depended on those sentences.

`ability_find` also returns one of 20 ready combinations of free tools (`workflows.json`) when at least two words of the need fit it.

Measured with the real Codex program on a stand-in model, one small file: four requests and about 58,000 tokens before, two and 31,000 after.

## 2026-12-28 — What an agent remembers of a chat

The change to one session per request skipped the planner, and only the planner had been told the earlier conversation. The agent that did the work was
asked about "the option you recommended" and had never seen it. Every prompt that does work now carries the conversation, whoever planned it.

- `ConversationHistory` builds it in one place: the last answer nearly whole (it was cut to 700 characters, which dropped the recommendation at its
  end), older turns shorter, the person's answers to questions, and the files made. Compacting keeps the last turn. `chat_read` gives any earlier turn in full.
- A short reply is sorted with what it replies to: "yes" after an offer is a go-ahead, not small talk. "Don't do anything yet" is a question, so it asks for no permission to change files.
- A connected server whose tools are known from the last three days starts on the first call to one of them, and the others open side by side. A question
  waited up to twelve seconds for servers nobody used. A connection test and computer control still open at once.

## 2026-12-28 — What an agent waits for is on screen

An agent installed a 2.5 GB package for seventeen minutes and T-Rex showed one finished-looking row, "Provider has been quiet". The command itself was
in no list, Downloads was empty, and three silence limits stood ready to end a healthy download.

- `ProgramWork` asks Windows which programs run under an agent, which files they have open for writing and whether they move. `RunningCommands` joins that with the
  agent's own events: title, last printed line, size, speed, time left. It knows no particular program. On other systems a command is listed while the agent reports it as
  running, without download figures.
- The chat shows running commands under its status, the Terminal shows the same list above its tabs, and Activity keeps the history. A command the agent left in the
  background stays listed until its program ends. Stop ends that program only; the agent goes on.
- `AgentDownloads` puts the files among T-Rex's own downloads. T-Rex only watches them. A size nobody printed is asked from the file's own server.
- Silence limits count a program that works as activity. A download may take up to six hours; a program that does nothing is still stopped as before.
  Claude Code's own ten-minute command limit is raised the same way unless the user set one.
- Sizes read one way everywhere (`DownloadText`): decimal units, as shops and browsers show them.

## 2026-12-28 — A message sent during the work goes to the agent that works

"Send now" put the message at the bottom of the chat and the agent often never got it: the gateway dropped the live channel when it copied a call, and an ordinary
chat answer was never given one.

- Every call carries the live channel. Claude Code reads the message between its steps; an agent whose program takes no input gets it with its next T-Rex tool answer.
  One that nobody read goes out as the next message when the run ends well, and returns to the box after a stop or a failure.
- `Session.LiveMessages` keeps where each message was sent, so the chat reads in the order things happened, also after the answer is finished.
- No second model call writes a reply. It cost tokens and could take the message away from the agent it was meant for.

## 2026-12-28 — An edited message continues the same chat

Editing offered "Run in a new chat". Now the message turns into a box where it stands; sending takes the chat back to that point and goes on, with its name, agents,
models, access, folder and pin. Files of the removed turns go back with it: from the snapshot in a Git project, or set aside under `backups/edited` in the chat's own
folder, with "Bring the files back" on the notice. In a folder without either they stay, and the notice says so.

## 2026-12-28 — Changes are the work, not the libraries

An installed Python environment showed as 4,999 changed files. A folder with `pyvenv.cfg`, `conda-meta`, `site-packages` or `node_modules` is one installed folder with a
link, under any name, and chats saved earlier are cleaned when they are opened. "Technical details" is gone: a line opens to one sentence and the steps in plain words.

## 2026-12-28 — Answers have shapes, and no table scrolls

- `FitTable` shares the width between the columns and wraps; where columns would be too narrow each row becomes a card. Long tables and long code open in place.
- Fenced blocks of plain lines become figures drawn with the app's own controls: `stats`, `steps`, `chart`, `cards`. No web view and no new package. A block that
  cannot be read is shown as written.
- Agents get one line of fact about this with a direct answer, about 70 tokens. They choose what fits, or none of it.
- Pictures show from this computer only. One from the web stays a link, because loading it would tell its server who reads the answer.

## 2026-12-28 — A request without an answer leaves a record

A stopped request told the next agent only "Provider execution cancelled". Asked "did it download?", that agent searched files and the web and started the installation
again, and gave no answer for almost five minutes. `WorkRecord` now passes on how the request ended and the commands it ran, with their result, from the events T-Rex
had saved anyway. A finished answer still speaks for itself, so nothing is added to it.

## 2026-12-30 — T-Rex's local servers are named localhost on macOS and Linux

Every agent run opens a small server for its tools. For the prefix `http://127.0.0.1`, .NET's `HttpListener` first looks up the computer's own name. On an Intel Mac
whose network did not know that name this took five seconds for each run: the same tests took 82 seconds instead of 15, and a two-second silence limit stopped a healthy
agent. With `localhost` the lookup is not made. Windows keeps 127.0.0.1, where the lookup is answered at once and the agents were tried. Only this computer can reach
either, and the token, `Host` and `Origin` checks are the same.
