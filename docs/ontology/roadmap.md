# Roadmap

Each phase is shippable and leaves existing chat, group chat, knowledge, and
voice working. A phase is complete only when its exit criteria are verified;
migrations, Azure resources, and deployments still require explicit approval
as stated in `AGENTS.md`.

## Phase 0: Architecture documentation

- This folder, per-repository `docs/lumora-ontology.md` pages, and Claude
  Code guidance in each repository.

Exit: documents reviewed and agreed.

## Phase 1: Runtime foundation

Status: **complete** (2026-11-09). Detailed tasks, evidence and deferred
items: [phase-1-plan.md](phase-1-plan.md). Phase 1 uses the real
`knowledge.search` function instead of a test-only tool.

- `lumora-ai-platform`: model turn contracts with tool definitions, tool calls,
  tool results, and reasoning summaries in the stream.
- `lumora-language`: run loop with step, time, and output limits; `Run` and
  `RunStep` persistence; SSE `reasoning`, `tool_call.*` events; cancellation.
- Web and AI AppKit: Activity panel ("Thought for N seconds", collapsible
  steps with details), markdown instructions editor with preview and
  `Policy-Version`.

Exit: an agent with knowledge calls `knowledge.search`, the chat shows the
step live and cites the files, the trace survives reload, and existing chat
tests show no regression.

## Phase 2: First functions

- Function registry, function definitions for system functions, and a
  catalog endpoint for the agent editor's Functions selector.
- Function selector in Agent Studio (Phase 1 offers `knowledge.search`
  automatically to agents with knowledge).
- `files.analyze`: sandbox port and provider, file staging with hash reuse,
  output limits.

Detailed tasks and progress: [phase-2-plan.md](phase-2-plan.md). Sandbox:
the Foundry built-in code interpreter (decision P2-D1). Status: **done**
(2026-11-10); file staging reuses provider file IDs per attachment, and
reuse by content hash across threads moves to Phase 6.

Exit: an agent answers a question about an attached Excel workbook by running
code, and the trace shows each call with code and bounded output.

## Phase 3: Ontology Language and workspaces

- `Workspace` entity, roles, and permissions.
- Packs, versions, object types, properties, value types, link types, function
  and action definitions; publish validation; JSON import and export.
- Agent scope: select a pack version and allowed functions and actions;
  replaces `AgentOntologyEntity` JSON.
- Ontology builder UI in the web app.

Exit: a pack such as `Estimates_Demo` is authored or imported, published, and
selected by an agent; the runtime includes its summary and operational spec.

Detailed tasks and progress: [phase-3-plan.md](phase-3-plan.md). Status: **done** (2026-11-10); workspaces hold packs only until Phase 6.

## Phase 4: Ontology Engine reads

- Object read service with `System` adapters (agents, threads, files) and
  `File`-backed types (parsed sheets mapped by the pack).
- `queryObjects` tool limited to scoped types and properties.
- Object views in the web app.

Exit: the agent answers with values returned by `queryObjects` and cites the
objects; permission tests cover schema versus data access.

Detailed tasks and progress: [phase-4-plan.md](phase-4-plan.md). Status:
**done** (2026-11-11). The function is named `objects.query`; object data is
indexed from uploaded `.xlsx` and `.csv` source files.

## Phase 5: Actions and writeback

- Action types, action service, confirmation flow, action log, revert where
  defined.
- Writeback to `System` sources through owning services; `Native` object
  store.
- `applyAction` tool and confirmation UI in chat.

Exit: an agent proposes an action, the user confirms it, the change commits
once, the log and trace record it, and denied users cannot run it.

Detailed tasks and progress: [phase-5-plan.md](phase-5-plan.md). Status:
**done** (2026-11-11). The function is named `actions.propose` and is
opt-in; `File` types accept edits as a patch that survives re-indexing.

## Phase 6: Unified files and data plane

- One `Files` resource with purposes and relations; target blob layout;
  derived artifacts; chat-to-knowledge promotion action.

Exit: new uploads use workspace paths; old blobs remain readable.

Detailed tasks and progress: [phase-6-plan.md](phase-6-plan.md). Status:
**done** (2026-11-11) as the expand step: purpose tables point at `Files`;
removing their duplicated blob columns is in Phase 7.

## Pending verification

Items that could not be verified end to end in their phase. Each phase adds
its own; they are tested in [Phase 7](#phase-7-hardening) or earlier once the
infrastructure exists. Do not remove an item until it has been verified and
the evidence is recorded in the phase plan.

Phase 7 verified every item of this table live (knowledge upload through the
product path, trusted HTTPS uploads, `System` types and the `threads` writer,
an agent-proposed approval, re-index on publish, promoted-file ingestion); the
evidence is in [phase-7-plan.md](phase-7-plan.md#evidence-log). One item
remains:

| Phase | Item | Needs |
| --- | --- | --- |
| 2 | Code interpreter runs that end `failed` or `incomplete` (live): the reply fails as `ProviderUnavailable` because OpenAI .NET (2.14.0 in use; 2.15.0, the latest, unchanged) cannot read those items | An SDK version that reads those statuses (a pinned platform test flags it), then a live failing run |

## Phase 7: Hardening

Collected everything Phases 1–6 left unfixed or untested.

Detailed tasks, decisions (P7-D1 to P7-D8) and evidence:
[phase-7-plan.md](phase-7-plan.md). Status: **done** (2026-11-12).

- Local development runs the whole product path without the shared staging
  namespace: credential per environment (`Developer` locally), a local message
  transport that runs the ingestion worker in the API, and Azurite over trusted
  HTTPS.
- Actions: approvals read with the requester's visibility, a lock against
  re-index races, proposal expiry and cancellation, per-agent action
  allow-lists, in-app approval notifications, readable native keys, sources
  shown when the answer omits markers.
- Engine: `System` filters in SQL, many-to-many traversal through a join type,
  background indexing of large sources, pack purge, runtime context cached per
  published version.
- Files: contract step (storage facts only in `Files`), knowledge delete,
  provider files reused by content hash, sheet CSV downloads, blob index tags,
  files written by the code interpreter delivered to the chat.
- Chat: background cleanup and retried provider deletions, split queries,
  title language, shared token refresh, group members run read functions with
  a trace (`AgentRuns` hold chat and group runs).
- Workspaces: workspace roles add agent access; archiving in the UI; browser
  E2E for members and archiving; PostgreSQL race tests.
- Cleanup: `AgentTools` removed; the Development logging test fixed; this
  phase's files formatted; E2E waits based on progress, not fixed timeouts.

## Phase 8: Security policies, interfaces, automations, evaluation and connectors

Takes the Later list below, security first: automations and connectors run
without a user in the request and must not widen access.

Detailed tasks, decisions (P8-D1 to P8-D7, agreed 2026-11-13) and evidence:
[phase-8-plan.md](phase-8-plan.md). Status: **done** (2026-11-13).

- P1 (**done** 2026-11-13): object security policies (row filters,
  restricted properties) on every read path and the action log, and a
  delegated principal that re-checks the starter of a group run before each
  step.
- P2: interfaces and function-backed rules; many-to-many link edits.
- P3: automations (schedules and events; actions, notifications, signed
  webhooks to allow-listed hosts).
- P4: evaluation suites per agent.
- P5: read-only REST connectors backing `External` object types.
- P6: Phase 7 leftovers (group trace details, proposals and file analysis in
  groups, PDF and DOCX extraction, retention).

## Phase 9: Integration depth and operations

Detailed tasks, decisions (P9-D1 to P9-D6) and evidence:
[phase-9-plan.md](phase-9-plan.md). Status: **done** (2026-11-13).

- Group members analyze the group's files; connectors read paged APIs with
  OAuth client credentials; failed automations notify owners and webhook
  secrets rotate; `objects.multiply` and `objects.stamp`; evaluation schedules
  and run comparison; an opt-in purge of archived agents' files.

## Phase 10: Reliability

Detailed tasks, decisions (P10-D1 to P10-D3) and evidence:
[phase-10-plan.md](phase-10-plan.md). Open failures:
[known-failures.md](known-failures.md). Status: **done** (2026-11-13).

- A model call that fails before it started is retried once; provider file
  uploads retry transient errors with backoff; the live regression reruns a
  failing script once and reports provider flakiness as `FLAKY`.

## Phase 11: Decisions and file analysis check

Detailed tasks, decisions (P11-D1 to P11-D5) and evidence:
[phase-11-plan.md](phase-11-plan.md). Status: **done** (2026-11-15).

- Public signup sends a verification code; agent management stays
  permission-based; a live check confirms PDFs are read and extracted with
  Python through `files.analyze`.

## Phase 12: Ontology area from uploaded model files

The Ontology area is redone to match the user's earlier product: upload an
OWL/Turtle model and an R2RML mapping; browse object types, properties, link
types and value types; a model canvas and lineage; policies, versions and
publications. Plan and evidence: [phase-12-plan.md](phase-12-plan.md). Status:
**done** (2026-11-14). Reading the mapped database is later work (connectors and
"Enable operational"), as in the earlier product.

## Phase 13: Parity with the earlier ontology product

Detailed tasks, decisions (P13-D1 to P13-D3) and evidence:
[phase-13-plan.md](phase-13-plan.md). Status: **done** (2026-11-15).

- Names as the model writes them; an operational spec generated from the
  files (kept when edited by hand, regenerated on request); sharing one
  ontology with people with the earlier product's permissions.

## Phase 14: Settings and open product decisions

Tasks, decisions (P14-D1 to P14-D9) and evidence: [phase-14-plan.md](phase-14-plan.md).
Status: **done (2026-11-16)** — retention in Settings, images open larger,
KF-2 fixed, voice says functions are not available, code blocks with
highlighting and Mermaid, pinned question in chat, reference files deleted
(tests use a made-up sample), documentation checked against source.

## Phase 15: Remove workspaces

Tasks and evidence: [phase-15-plan.md](phase-15-plan.md). Status: **done
(2026-11-18)** — the tenant is the only boundary; access to an ontology comes
from its owner, shares and `CAN_MANAGE_ONTOLOGY`.

## Phase 16: Agent sessions (proposed)

Plan and open decisions: [phase-16-plan.md](phase-16-plan.md). Follows
Palantir's Agent Stack: sessions with state and an event log, waiting and
resuming (clarification, proposal decisions), agent inputs and pre-computed
variables, completion with a typed output, published agent versions and a
preview, an automation effect that runs an agent, and a sessions view for
agent managers. Status: **decided (2026-11-19)**, not started: P1 → P4, agents never apply actions without a person, personal chats stay private.

## Phase 17: Feedback, conversation starters, skills, evaluation details

From the second reading of Palantir's AIP section (2026-11-19). Plan and
evidence: [phase-17-plan.md](phase-17-plan.md). Status: **built (2026-11-20)**;
unit, product and web suites pass, live checks pending (no model call needed for
feedback and starters; one luna turn checks `skills.load` and the prompt cache key).

- Thumbs up and down per answer, counts for managers, one's own not-helpful
  answers addable as evaluation cases; conversation starters and a placeholder;
  skills loaded on demand by `skills.load`; a pass score per suite and running
  one case; cache-write prices.

## Later

What is still open, with the reason. Items done in Phases 8–11 are no longer
listed; their plans keep the history.

- Code interpreter `failed` and `incomplete` runs are still unreadable by the
  latest `OpenAI` .NET (2.15.0); the reply ends with a clear `CodeRunFailed`
  message (KF-5). Map them to failed code steps once the SDK reads them.
- Storage lifecycle rules for the blob index tags and tags for older blobs
  (Azure storage configuration). Thumbnails are not planned (P14-D5).
- Citations with page numbers (provider results carry none).
- Realtime voice runs no functions by decision (P14-D7); it says so and
  suggests the text chat.
