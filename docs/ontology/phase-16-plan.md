# Phase 16 plan: Agent sessions (following Palantir's Agent Stack)

Working tracker. Check a box only after the work is implemented **and** validated; record evidence in the
[evidence log](#evidence-log).

## Resume here

- Updated: 2026-11-19
- Status: **P1–P4 built and tested offline; live checks pending.** Migrations `Phase16AgentSessionSetup` (P1) and
  `Phase16AgentSessionState` (P2–P4) applied locally. The boxes stay unchecked until the two live scripts pass:
  `dev-tools/e2e/agent-session-inputs-live.mjs` (P1, one luna call) and `dev-tools/e2e/agent-session-state-live.mjs`
  (P2–P4, about seven luna calls). Everything in P2–P4 is built, including the follow-ups the user asked for on
  2026-11-19: the agent asks with one typed form (P16-D9), *Send event to session*, the timeline in chat, filters and
  the point-in-time view, and a form for the agent effects.
- Source: Palantir's Agent Stack, Agent Builder, Agent SDK, Agent Manager, Chatbot Studio (application state,
  chatbots as functions), AIP Evals and Automate effects (pages listed in [README.md](README.md#reference-material);
  re-read on 2026-11-19). The public Agents API v2 covers Chatbot Studio agents only; the Agent Stack has no public
  REST reference yet ("Agents in OSDK: coming soon"), so Lumora designs its own session API.

## Why

Lumora agents answer one person in one chat thread, turn by turn. Palantir's newer agent model (the Agent Stack)
treats each task as a **session** that can last, wait and continue:

- A session holds the task's state, its **typed context items** (messages, tool results, recommendations,
  decisions) and an **event history**. Several participants can contribute over time, from different apps.
- **Events** (a person's message, a tool result, an automation, an approval) drive a **state machine**; the agent
  can wait, for example for a review, and resume when the input arrives.
- An agent can take **inputs** when a session starts and run **pre-computed variables** before the model is called
  (for example: the cancelled flights at an airport, then their bookings), inserted into the prompt.
- A session either **stays open** (conversation) or **ends with a typed output** (for example a triage result with a
  `priority` field), which lets agents run inside automations.
- Agents are **versioned, published resources**; a session pins the version it started with. **Preview** runs a draft
  without applying real edits.
- **Agent Manager** lists every session of an agent, from every app, with a timeline of events, context items, state
  and traces for debugging, within the viewer's access.

Lumora already has several of the parts: run traces with steps, action proposals that wait for a person, automations
with triggers and effects, evaluation suites, versioned ontology packs. This phase joins them into sessions.

## What exists and what is missing

| Agent Stack | Lumora today | Gap |
| --- | --- | --- |
| Session with state | Chat thread (`AgentChatSessions`) per person and agent; group conversation | No state beyond active/archived; no waiting state |
| Typed context items | Messages, attachments, run steps, citations, action proposals, each in its own table | No single typed timeline; the model sees only messages and tool results of one reply |
| Events and state transitions | SSE events while a reply streams; action proposal confirm/reject | A confirmation does not resume the agent; the next message only learns the outcome |
| Human-in-the-loop tools | `actions.propose` with a confirmation card | No `requestClarification`; the run never waits |
| Inputs and pre-computed variables | Ontology context (pack summary, spec) every message | No inputs; no deterministic object sets in the prompt |
| Session completion with typed output | Conversation only | No structured output; agents cannot be a step in an automation |
| Published agent versions; session pins a version | Instructions carry an optional `Policy-Version` line; packs are versioned | Editing an agent changes every open thread at once |
| Preview without real edits | Chat with the agent | No draft preview in the editor; evaluations only read |
| Agent in automations (create session, send event) | Automations: schedules, object and action events → actions, notifications, webhooks | No agent effect |
| Agent Manager: all sessions, timeline debugging | Run trace for the thread's owner only | No view for the agent's managers |
| Model fallback, model chosen by state | One model per message chosen by the person; one retry before the provider starts | No fallback model |

## Proposed design

### Sessions

An **agent session** generalizes the chat thread. A chat thread is a session with origin `Chat` that stays open; the
same agent can also have sessions started by an automation, by the API or from the agent editor's preview.

- State: `Running`, `WaitingForInput` (a clarification or an approval), `Completed` (typed output returned),
  `Cancelled`, `Failed`; the agent version it pinned; its origin (`Chat`, `Automation`, `Api`, `Preview`); its inputs.
- Existing chat threads become sessions in place; their history is not rewritten.

### Context items and events

One append-only **session event log** records what happened, in order: user message, assistant message, tool call
and result, action proposed / confirmed / rejected / applied, clarification asked / answered, file added, state
change, output returned. Each event has a type, a typed payload (validated schema per type), the actor (person,
agent, automation) and a time.

The existing tables (messages, attachments, `AgentRuns` and steps, proposals) stay the source of their own data; the
log references them, so the session timeline and the trace viewer read one ordered list. Context items are the
typed records the model sees; events change them. As in Palantir, an item can be **hidden** from later model calls
without being deleted.

### Waiting and resuming (human in the loop)

- `requestClarification` (new function): returns a pending item; the session moves to `WaitingForInput`; the person's
  answer is an event that resumes the **same** run, not a new message.
- `actions.propose`: confirming or rejecting a proposal becomes an event that resumes the run, so the agent can
  report the outcome and continue (today it only learns it on the next message).
- A waiting session keeps no worker busy: the run's state is saved and resumed by the event (same worker queue as
  group runs).

### Inputs and pre-computed variables

- An agent may declare **inputs** (text, number, date, boolean, or an object of a pack type by key), required or
  optional. Chat asks for required inputs when a session starts; automations and the API pass them.
- **Pre-computed variables** run before the first model call, in order: an object query over the agent's pack (with
  filters that may use inputs), link traversal from a previous variable, or a registered function. Results are
  bounded and inserted where the instructions say `{{input.name}}` or `{{var.name}}`, with citation markers like
  `objects.query` results.
- Unlike Palantir, a variable can never apply an action: writes stay actions that a person confirms (principle 2).
- A variable can be **hidden from the model** (Palantir's value visibility): it then only feeds other variables or
  tools, keeping the prompt small.
- **Deterministic tool inputs** (Palantir's application state): `objects.query` may start from a variable's object
  set instead of the whole type, so the model filters within the prepared objects.
- An optional **initial user message** (Agent Builder) states the task when a session starts without a person, for
  example from an automation or preview; it is required for agents that end with an output (P3).
- This also covers the reference audit's gap "objects as ontology context" and the per-agent object types and
  properties (variables and `objects.query` both honour the agent's type and property list).

### Completion and output

- Each agent sets **Session completion**: *Stays open* (today's chat) or *Ends with output*: a typed output schema
  (fields of text, number, boolean, enum, object key). The run ends when the model returns a valid output
  (validated; one repair turn on a schema error), and the output is stored on the session.
- An agent with an output can be a step in an automation (below) and in evaluation (cases compare the output fields).

### Versions and preview

- Saving an agent edits its **draft**; **Publish** freezes a version (instructions, models, tools, inputs, variables,
  output, pack pin). Sessions pin the version they started with; chat offers "use the new version" in an open thread.
- The editor gets a **Preview** panel: start a session with sample inputs and see a **Debug** tab (variables, messages,
  tool calls, state). In preview, proposals can never be confirmed and automations are not triggered.

### Agents in automations

- New automation effect **Run agent**: starts a session of a published agent with inputs mapped from the trigger
  (for example the changed object), for the automation's principal. With *Ends with output*, the output is passed to
  the next effect (for example an action, which still follows its confirmation rules, or a notification).
- New effect **Send event to session** for waiting sessions (for example "the shipment arrived").

### Agent sessions view (Agent Manager)

- Agent managers see the agent's sessions with filters (version, origin, state, date) and open a **timeline**: events,
  context items, state and tool inputs/outputs at any point, the same trace the owner sees today.
- Access follows Palantir's rule that access to an agent is not access to every session. *Needs the user*: which
  sessions managers may open (see D2).

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P16-D1 | Follow the Agent Stack concepts (sessions, typed context items, events and states, inputs and variables, completion with output, versions, preview, automation effect, sessions view), with Lumora's names and with the stricter rule that agents never apply actions without a person, and variables never run actions. | Decided by the user (2026-11-19) |
| P16-D2 | Privacy of chat sessions in the sessions view: (a) managers see only sessions started by automations, the API and preview; personal chat threads stay private (recommended); (b) managers also see chat threads, with a notice in chat; (c) a tenant setting chooses. | Decided by the user (2026-11-19): (a) |
| P16-D3 | Order of delivery: P1 inputs, variables and preview (most value, no change to existing threads) → P2 waiting and resuming (clarification, resume after a proposal) → P3 completion with output, versions, automation effects → P4 sessions view. | Decided by the user (2026-11-19) |
| P16-D4 | Existing chat threads become sessions in place (one migration, additive); nothing is rewritten. Peers are told before the migration. | Done (2026-11-19): `Phase16AgentSessionState`; existing threads are `Idle`, `Chat`, unpinned |
| P16-D6 | `clarification.request` is opt-in per agent (like `actions.propose`), so existing agents keep their tool set; `session.output` is a system function, offered only to agents whose setup ends with an output. | Decided while building (2026-11-19) |
| P16-D7 | A decision on a proposal in a direct chat continues the session automatically (one more model turn, the decision is an event, not a message from the person). Group conversations do not continue. | Decided while building (2026-11-19) |
| P16-D9 | The agent asks for missing details as **one form** (`clarification.request` with up to 8 typed fields: text, long text, number, date, time, date and time, yes/no, choice and multi-choice with an optional "Other"), never one question after another. While the session waits, the chat shows the form instead of the message box, with one Submit; the answers return to the agent keyed by field id. | Decided by the user (2026-11-19) |
| P16-D8 | Agent versions snapshot instructions, functions, ontology scope and session setup at each publish; models are not frozen. A session pins the latest version when it starts; an idle session may move to the newest. Unpublished agents run their current definition. | Decided while building (2026-11-19) |
| P16-D5 | Group conversations stay as they are in this phase; they adopt sessions later. | Proposed |

## Tasks

- [ ] **P1** Inputs and pre-computed variables: agent definition (inputs, variables with object query and link
  traversal steps, hidden variables, initial user message), placeholders in instructions, per-agent object types and
  properties, `objects.query` starting from a variable, preview panel with debug, evaluation cases with inputs.
  Migration (agreed by the user 2026-11-19; peers told, DB backed up first). Tests; live check with `gpt-5.6-luna`
  once.
- [ ] **P2** Session state and event log; `requestClarification`; resume after an answer or a proposal decision;
  timeline in chat and in the trace viewer. *Built (live check pending): states, event log, `clarification.request`,
  resume after an answer and after a proposal decision, question and event notes in chat, the question form (P16-D9),
  the session timeline from the chat header (owner) with the point-in-time view.*
- [ ] **P3** Completion with typed output; agent versions and publish; automation effects *Run agent* and *Send event
  to session*. *Built (live check pending): `session.output` with a JSON schema from the setup and one reminder turn,
  result card in chat, versions on publish with pinning and "use latest", the *Run agent* and *Send event to session*
  effects with a form in the automation editor.*
- [ ] **P4** Agent sessions view for managers (per D2): list, filters, timeline at a point in time. *Built (live
  check pending): list of automation sessions with state filters and title search, and a session timeline with a
  point-in-time view in the agent catalog (row menu, Sessions).*
- [ ] **P5** Docs (agent-runtime, current-state, security), SDK and web, full regression.

## Evidence log

| Date | Item | Evidence |
| --- | --- | --- |
| 2026-11-19 | Plan | Written from the Palantir Agent Stack pages; nothing built. |
| 2026-11-19 | P1 built | Core: `AgentSessionSetup` (inputs, variables, initial message, object scope), `AgentSessionSetupRules`, `AgentSessionPreparer`, `AgentObjectScopeNarrowing`, `objects.query` `fromVariable`, chat inputs (new sessions), evaluation case inputs (promoted cases copy the session's), `POST /api/agents/{id}/session-preview`, chat agent list carries input definitions. Migration `Phase16AgentSessionSetup` (three nullable jsonb columns; backup `db-backups/before-phase16-agent-session-setup-20261119-143321.dump`; workspace-7c told). SDK: `agentSessions` schemas, `previewSession`, chat and group attachment limit 5 (was 4, missed in the upload change). Web: session setup field and preview in the agent editor, inputs form and Start button in chat, case inputs in evaluations. Tests: Core 782/782 (new `AgentSessionTests` 7 and a chat inputs test), Language 868/868, SDK 98/98, Core web 226/226, typecheck and lint clean. **Pending**: live check `dev-tools/e2e/agent-session-inputs-live.mjs` (one luna call), so P1 stays unchecked. Deferred: suggestions of type, property and link names in the editor (free text today; the preview shows engine errors). |
| 2026-11-19 | P2–P4 built | Core: session `State`/`PendingCall`/`Origin`/`AgentVersionId`/`Output`, message `Kind`, `AgentSessionEvents` and `AgentVersions` tables; `clarification.request` (opt-in) pauses the run loop on its first successful call and the next message answers it as the tool result; `session.output` (system function, schema from the setup, one reminder turn, ends the session `Completed`); `continueAfterProposalId` continues after a decided proposal; `AgentVersions` snapshot at publish, pinned per session, `POST .../chat/sessions/{id}/version`; `RunAgent` automation effect through `IOntologyAgentRunner` (origin `Automation`, actor `Automation` in the log); `GET /api/agents/{id}/sessions` (Agent.Update, automation sessions only) and `.../sessions/{id}/timeline` (Agent.Chat; owner, or manager for non-chat sessions). Migration `Phase16AgentSessionState` (additive; backup `db-backups/before-phase16-agent-session-state-20261119-154000.dump`; workspace-7c told before and after). SDK: session state, origin, kinds, output fields, timeline, `useLatestVersion`, `listSessions`, `getSessionTimeline`, `RunAgent`. Web: output fields editor, `clarification.request` label (opt-in), chat question label, waiting and completed notices, result card, event notes, automatic continuation after a decision, version notice, Sessions dialog in the agent catalog, effect label. Tests: Core 790/790 (8 new in `AgentRuntimeTests.Phase16`), Language 868/868 (the endpoint permission test caught the timeline's missing policy, fixed), SDK 98/98 + 5/5, Core web 227/227, typecheck and lint clean, product web typecheck clean. **Pending**: live check `dev-tools/e2e/agent-session-state-live.mjs`. |
| 2026-11-19 | P2–P4 follow-ups | At the user's request: `clarification.request` became a typed form (P16-D9; `ClarificationQuestion`, `AgentPendingQuestionResponse`, `answers` on send, `ChatQuestionForm` replaces the message box while waiting); `SendSessionEvent` effect (`IOntologyAgentRunner.SendEventAsync`, only idle automation sessions of the principal, `event.received` in the log; a person's chat never takes one); session timeline in the chat header; sessions view filters and point-in-time (`timelineAt`); agent effect form in the automation editor (`withAgentEffect`). No migration (jsonb shapes and a string enum value). Tests: Core 791/791, Language 868/868, SDK 101/101, Core web 232/232, typecheck and lint clean, product web typecheck clean. The live script now also covers the form and a proposal decision (temporary pack from `examples/workspace-activity.ontology.json`, archived afterwards). **Pending**: live run of `dev-tools/e2e/agent-session-state-live.mjs`. |
