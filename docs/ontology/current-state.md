# Current state

This page records what exists in source today and how it maps to the target.
Verify against source before relying on a detail; live Azure, Foundry, and
PostgreSQL behavior is not proven by this document.

## Audit against the reference material (2026-11-19)

The design was checked against the reference pages in
[README.md](README.md#reference-material) (45 Palantir pages read, including
the Agent Stack, Chatbot Studio, AIP Evals and object security) and the source.

| Concept | In Lumora | Result |
| --- | --- | --- |
| Object, link and action types, properties, value types, interfaces | Pack definitions, object read service, `objects.query` | Matches (shared properties outside interfaces: Target) |
| Actions as the only governed write: one transaction, rules, submission criteria, side effects, action log | Action service, approvals, revert, automations with signed webhooks | Matches. Files an agent creates for a person are reply output, not ontology data, so they are not actions |
| Roles, object-level and property-level security; role-, marking- and purpose-based controls | Ontology owner, shares (ONTO_*) and `CAN_MANAGE_ONTOLOGY` (Phase 15), object security policies (rows, restricted properties) on every read path | Matches for roles and row/property security. Markings and purpose-based controls are not adopted |
| Agents act with the user's permissions, every call logged | Delegated principal checks, run traces, audit | Matches. Group chat sent hosted File Search outside the ontology: **fixed** (see [agent-runtime.md](agent-runtime.md#group-conversations)) |
| Agent tools: action (automatic or after confirmation), object query (chosen types and properties), function (latest or pinned version), update application variable, command, request clarification; native tool calling; view reasoning | `actions.propose`, `objects.query`, `knowledge.search`, `files.analyze`; native tool calls; reasoning summaries | Partial. Actions: agents always propose and a person confirms, even for actions that need no confirmation (stricter by decision). Object query: per-agent object types and properties since Phase 16 P1. Functions are code-registered and versioned with the release. Clarification: `clarification.request` as one typed form (opt-in, Phase 16 P2; live check pending). Application variables and commands: not applicable |
| Functions: server-side logic over objects and links, may compute edits applied through function-backed actions, may query external systems, may stream | Registered .NET functions; function-backed action rules (four); signed webhooks after commit | Matches in scope. Authors cannot write their own functions (by principle 3) |
| Ontology permissions: resources saved in a project whose roles grant view, edit and manage; object type view is not object data access; objects need a security policy or the backing source's permissions; actions need edit on the action and on every edited type | Since Phase 15 the tenant is the only boundary and an ontology plays the project's part: its owner, shares (`ONTO_VIEW` = Viewer, `ONTO_MANAGE` = Editor, `ONTO_PUBLISH` = Owner) and `CAN_MANAGE_ONTOLOGY`; schema versus data access; object security policies; actions need Editor on the ontology | Matches. Without a policy every Viewer of the ontology sees its objects, which matches source-derived access because an ontology's sources belong to it. Markings and classification-based access are not adopted |
| Agents inherit the security scope of a human or of a project | Delegated principal: the person who started the run, rechecked before every call; automations run as the person who set them up | Matches for human scope; project-scoped agents are not built |
| Ontology context as retrieval context: a fixed or semantically searched set of objects every message | Pack context (types and operational spec), not object data | Partial: object data reaches the model only through `objects.query` |
| Feedback from workflows into learning loops | Evaluation cases from chat runs | Partial: no per-answer feedback |
| Retrieval context: ontology, document, function-backed; deterministic per message | Pack context every message; documents through `knowledge.search` | Partial by decision (documents as a tool, for cost); function-backed context Target |
| South and north of the ontology | Ingestion workers (south), API and runtime (north) | Matches |
| Evals: test cases, evaluators, model comparison, each case run in an Ontology simulation so edits never change real data | Evaluation suites, schedules, comparison; evaluations only read (`knowledge.search`, `objects.query`), so no proposal or edit is made | Matches. Evaluations also sent hosted File Search when the agent had not selected `knowledge.search`, so they graded a different agent than chat runs: **fixed** |
| Agent Stack: long-lived sessions with several participants, typed context items, events driving a state machine, inputs and pre-computed variables, structured session output, Agent Manager to monitor every session | Chat threads and group conversations, run traces with steps, owner-only trace view; Phase 16: inputs and variables, session states (waiting for an answer, completed), event log, typed output, agent versions, *Run agent* automation effect, sessions view for automation sessions | Partial (Phase 16 P1–P4 built 2026-11-19, live checks pending): one participant per thread; personal chats stay private by decision (P16-D2) |
| Object and property security apply at read time only; downstream outputs need markings | Policies on every read path; chat threads and groups belong to one person, so answers built from their reads are not shown to others | Matches |
| Branching of changes (Global Branching) | Pack versions and publish | Not adopted |
| Model access | Responses API with app-owned agents; voice is the only saved Foundry agent and must have no tools of its own | Matches the decided pattern ([agent-runtime.md](agent-runtime.md#foundry-pattern-decided-2026-11-19)) |

The `agent-runtime.md` status table still listed object query, actions and the
ontology scope as Target although they exist, and several sections below still
described workspaces, removed in Phase 15; corrected.

### Second pass: the whole AIP section (2026-11-19)

A second reading covered every page of the AIP section (about 110 more pages:
AIP Logic, Evals, Chatbot Studio, Threads, Assist, AI FDE, AIP Analyst,
Boardroom, AIP Evolve, Model Catalog, Document Intelligence, LLM capacity and
rate limits, prompt engineering, ethics and governance, compute usage,
provider-compatible APIs) and the ontology design guidance (best practices,
anti-patterns, structural guidance, validation, ontology-augmented generation,
derived properties, scenarios, interfaces). Copies are in the personal notes
folder (`local/notes/palantir`).

Fixed:

| Finding | Reference | Fix |
| --- | --- | --- |
| The group coordinator was told that no member can "read live data" and that members answer only from their instructions and knowledge files. Members that selected `objects.query` or `actions.propose` with a pack, or `files.analyze`, can read the organization's records and the conversation's files, so the coordinator declined questions the group could answer | Boardroom: the director knows each agent's context and tools and delegates by them | Each member line now lists those abilities (`AgentGroupPrompts.Abilities`); the closing rule names only the internet and outside systems as out of reach |
| Turns of one conversation did not tell the provider they share a prompt prefix; cached input was 72 % of input tokens on 2026-11-18 and 43 % on 2026-11-19 | Provider-compatible APIs: a session id routes related requests to the same backend for prompt cache hits | The Foundry adapter sends `prompt_cache_key` (a short hash of the conversation ID) on every turn. Azure documents the key for GPT-5.6 too; it changes routing only, not what is written to the cache. Live check pending: `CachedInputTokenCount` on the next multi-turn chats |

Confirmed as matching (no change): actions confirmed by a person, proposals
that expire after 24 hours, read-time-only row and property security, runs with
the starter's permissions and private sessions (AI FDE), usage attributed to the
person (AiUsageRecords), evaluation with expected functions, a grader's reason
and model comparison (AIP Evals), fallback to another usable model when an
administrator disables one (Model Catalog deprecation), the operational spec's
other-language names (the aliases of the validation guide), and documents as a
tool rather than retrieval context (ontology-augmented generation allows either).

Misses that remain by design or by cost: a cached prefix is evicted after a few
idle minutes (Azure reports 5 to 8 minutes for GPT-5.6), and a turn that attaches
a new file changes the code interpreter's file list, which sits before the
history, so that turn reads the history uncached. Explicit cache breakpoints with
a 30-minute lifetime (`prompt_cache_options`) are not in OpenAI .NET 2.14.

Candidates, chosen by the user on 2026-11-19 and built in Phase 17
([phase-17-plan.md](phase-17-plan.md)):

- Per-answer feedback (thumbs up or down) with a helpful rate per agent for its
  managers, as Chatbot Studio's Monitoring panel; a rated answer can become an
  evaluation case (the Logic FAQ's feedback loop). Counts only: personal chats
  stay private (P16-D2).
- Conversation starters: an input placeholder and example prompts per agent
  (Chatbot Studio conversation settings).
- Skills: named, described instruction blocks an agent loads only when its
  description fits the request (AI FDE, AIP Analyst and Boardroom skills), so long
  instructions stop costing tokens on every turn.
- Evaluation details: run one case, a pass score per suite (fixed at 0.7 today).
- Cache-write charges: GPT-5.6 deployments may bill cache writes; the price
  catalog has no cache-write rate, so estimates may be low.

## Agents and model catalog (Existing)

- `AgentEntity` is the tenant-owned business record: name, description,
  category, plain-text instructions (maximum 20,000 characters), status
  (`Draft`, `Ready`, `Published`, `Archived`, `Failed`), visibility, and
  `Metadata`. Provider IDs are never stored on it.
- `AiModelDeployments` is the global catalog of deployments that already exist
  in Foundry: display name, type, model name, deployment name, default,
  enabled, admin-visible, and non-secret `Metadata`. It holds no endpoints or
  keys. Only enabled, admin-visible `Chat` deployments may be assigned to
  agents.
- `AgentDeploymentModel` links an agent to one or more deployments with
  exactly one default, plus temperature and token limits. Rows whose catalog
  `Metadata` has `{"supportsTemperature": false}` never receive a
  temperature.
- `AgentProviderBindingEntity` stores tenant-scoped provider resources (the
  per-agent File Search vector-store ID and project configuration).
- `AgentOntologyFunctions` stores the LumoraOntology functions each agent
  may call (tenant, agent, function API name). New agents get every function;
  the Phase 2 migration granted `knowledge.search` and `files.analyze` to
  existing agents. Create and update accept `functions`; omitting it on
  update keeps the selection.
- API: create, list, detail, update, publish, archive, and delete under
  `/api/agents`, scoped to the current tenant with active membership. Publish
  requires one enabled default deployment.
- Delete archives first, removes blobs, Foundry files (knowledge files and
  chat files staged for analysis), vector stores, and conversations, then
  deletes rows in one transaction. External failures keep
  the archived agent so the request can be retried.

## Chat (Existing)

- `POST /api/agents/{agentId}/chat` (JSON) and `.../chat/stream` (SSE) call the
  selected deployment directly through the platform's model-scoped Responses
  client. Each turn sends the agent's instructions and tuning. The hosted
  File Search tool is no longer sent: knowledge is reached only through a
  selected `knowledge.search`. No Foundry prompt agent is used.
- SSE events: `start` (with `runId`), `reasoning`, `tool_call.started`,
  `tool_call.completed`, `delta`, `complete` (with `runId`, `thinkingMs`,
  `citations`), `error`, with heartbeats. Clients ignore unknown events. The
  web renders markdown with `react-markdown`, GFM, and `rehype-sanitize`.
- Sessions and messages are tenant- and user-scoped with keyset paging,
  rename, archive, restore, soft delete, and delete-all. Each message stores
  its model deployment; token usage is stored in `AiUsageRecords` from
  provider-reported counts only.
- Platform metrics: `lumora.ai.chat.time_to_first_token` and
  `lumora.ai.chat.duration` on meter `Lumora.AI.Platform.Foundry`.

## Agent runtime (Existing since Phase 1)

- `AgentRunLoop` runs model calls and LumoraOntology function calls for every
  direct-chat reply (JSON and SSE): sequential calls in provider order,
  explicit errors returned to the model, at most `AgentRuntime:MaxModelCalls`
  model calls, per-function timeout, bounded function output. A call that
  fails before the provider started it is retried once (Phase 10), and
  provider file uploads retry transient errors with backoff.
- `knowledge.search` (`Features/Ontology/Functions`) is offered to agents
  with a vector store, replacing the hosted File Search tool for direct chat.
  It searches the agent's own store through `SearchVectorStoreAsync`, keeps
  only the agent's own files, and labels passages with run-wide markers
  (`S1`, `S2`, ...). Citations carry file name and quote, not page numbers.
- Reasoning summaries are requested only for catalog deployments whose
  `Metadata` has `{"supportsReasoningSummary": true}`.
- `AgentRuns` and `AgentRunSteps` store each reply's trace (status, policy
  version, model calls, usage, citations; reasoning and tool steps with
  bounded inputs and outputs). History messages carry a run summary and
  citations; `GET /api/agents/{agentId}/chat/sessions/{sessionId}/runs/{runId}`
  returns the full trace to the session owner.
- Instructions are authored as markdown with an optional
  `Policy-Version: <ID>` first line, recorded on each run.
- Functions are offered only when selected for the agent and usable
  (Phase 2). `GET /api/ontology/functions` (permission `Agent.View`) lists the
  catalog with API name, display name, description and kind (`AppExecuted`
  or `ProviderHosted`).
- `files.analyze` (Phase 2) is provider-hosted: when selected and the thread
  has staged files, the turn enables the Foundry code interpreter with those
  files. Since 2026-11-19 direct chat enables it even without files, so the
  agent can create files (a PDF handout, a workbook) that are delivered as
  attachments of the reply; see
  [agent-runtime.md](agent-runtime.md#creating-files-existing-2026-11-19). Each code run becomes a `files.analyze` step with the code as input
  and the logs as output (image outputs counted, not stored).

## Files (Existing)

- Chat and group attachments use the direct-upload flow in
  [data-and-files.md](data-and-files.md#upload-flow), statuses `Pending`,
  `Verified`, `Attached`, `Deleted`. Since 2026-11-19 the rules match the
  earlier product: up to **five files of any kind per message, 10 MiB each**
  (images included, checked on the original), picked, dropped on the composer
  or pasted into it through one path. The browser skips a file already attached
  (same name, size and type) and takes only as many files as there are free
  slots. Accepted: images JPEG/PNG/WebP (readable, 10 to 10,000 px a side,
  resized to a 2,400 px long edge in their own format at 90 % quality when that
  is smaller, otherwise sent as they are); PDF; Word `.docx` and `.doc`;
  PowerPoint `.pptx`; Excel `.xlsx`; CSV, TXT, MD, HTML, JSON, XML, CSS, JS and
  TS (UTF-8 text). The API checks every file's content, not only its name: PDF
  and image signatures, ZIP packages with the workbook, document or
  presentation part, the OLE signature of `.doc`, and strict UTF-8 for text.
  A message still needs text, and every file must be uploaded and verified
  before it is sent.
- Images, PDF, TXT and MD are sent to the model as bytes on the turn that
  uses them (`AiChatAttachment`). Every other type (Excel, CSV, Word,
  PowerPoint, source and markup files) is never inlined; it is read through
  `files.analyze` (see
  [data-and-files.md](data-and-files.md#staging-files-for-sandboxed-analysis)).
  Group chat inlines only the inline-readable types.
- Knowledge files (PDF, TXT, Markdown, DOCX) are uploaded through the API,
  stored in private Blob Storage, and indexed by the AI Functions worker into
  Foundry File Search.
- Since Phase 6 every new upload (chat and group attachments, knowledge files,
  pack sources) is one `Files` record at
  `tenants/{tenantId}/files/{fileId}/original` (before Phase 15 under
  `tenants/{tenantId}/workspaces/{workspaceId}/…`, kept for existing files), with
  a server-computed SHA-256 and, for workbooks, one CSV per sheet under
  `derived/table/` (`FileDerivedArtifacts`). The purpose tables keep their
  own rows and point at the file (`FileId`); rows from before Phase 6 have no
  file and keep their old paths, which stay readable. A file's blobs are
  deleted only when no live record uses it.
- Agents and files belong to the tenant; workspaces were removed in Phase 15
  ([phase-15-plan.md](phase-15-plan.md)).
- "Add to knowledge" promotes a PDF, TXT, Markdown or DOCX file attached in
  the user's own chat to that agent's knowledge without copying it
  (`POST /api/agents/{agentId}/knowledge-files/from-chat-attachments/{attachmentId}`,
  `Agent.ManageKnowledge` plus agent access); the existing ingestion job
  indexes it. Staging for `files.analyze` reuses a provider file already
  staged for the same agent and bytes.

## Group conversations (Existing)

Groups of two to eight agents with a coordinator. Each run step asks the
coordinator for one JSON action (`assign`, `discuss`, `ask_user`, `finish`,
`wait`), validates it, calls members in order, and records one usage row per
step. Group attachments follow the chat rules.

Since 2026-11-18 members talk to each other: a member reply that mentions a
colleague as `@name` (outside code; not the coordinator, not a member who
declined in this request) hands the word to that colleague, who answers next
with a "colleague turn" prompt; the reply stores the colleague as its
`TargetAgentId` and the web shows "→ @name". `DiscussionAgentIds` is the queue
of members still to speak (head = current speaker); an addressed colleague
moves to its front, and an empty queue returns to the coordinator. At most
`AgentGroupPrompts.MaxHandoffsPerRequest` (4) handoffs per user message. The
coordinator prompt prefers `discuss` whenever a request touches two or more
members' roles or asks for opinions, plans or trade-offs, and opens one
follow-up discussion when members disagree. Group read-aloud, voice mode and
per-agent voices were removed from the web (the user does not use them);
direct-chat realtime voice is unchanged. No schema change.

The group view reads like the direct chat: the worker saves the speaking
member's text every 0.4 s while it changes (the lease is still renewed every
1.5 s), the web polls every 0.6 s during a run and reveals each new chunk a
few characters per frame, a "thinking" bubble shows who works (the
coordinator too), the question being answered is pinned at the top (click to
jump to it) and a "scroll to bottom" button appears when the reader scrolls
up. Text still travels through the database, not a token stream; a push
channel (SSE) is possible later if this is not smooth enough.

## Ontology Language and access (Existing since Phase 3; access since Phase 15)

- Access to an ontology (Phase 15): its owner (the creator) has every
  permission; shares grant `ONTO_VIEW` (Viewer), `ONTO_MANAGE` (Editor),
  `ONTO_PUBLISH` (Owner), `ONTO_DELETE` and `ONTO_SHARE`; the tenant permission
  `CAN_MANAGE_ONTOLOGY` grants every permission on every ontology and
  `CAN_CREATE_ONTOLOGY` creates or imports one. Callers who cannot view an
  ontology get NotFound. `CAN_VIEW_ONTOLOGY` opens the area (administrators
  only since Phase 11; Members confirm agent proposals through
  `CAN_CHAT_AGENT`). Workspaces (Phase 3) were removed in Phase 15.
- `OntologyPacks` (tenant-wide unique API name), `OntologyPackVersions`
  (`Draft` or `Published`, at most one draft, operational spec, content
  hash), and `OntologyDefinitions` (one row per value type, object type with
  its properties, link type, action type, function or datasource binding).
- Validation: structure on every save and import, references on validate and
  publish (value types, link ends, implementation keys against the function
  registry, mappings against properties). Publish freezes the version.
- `lumora.ontology/v1` import and export plus an optional
  `lumora.ontology-mapping/v1` file. API: `/api/ontology/packs`, `/api/ontology/import`,
  `/api/ontology/selectable-packs`.
- Agents hold any number of ontologies in `AgentOntologyPacks`, all alike (Phase 25): each with an optional pinned
  version (null follows the latest published one) and action allow-list. Each reply gets a bounded summary and the
  operational specs, shared between the ontologies; `AgentRuns.OntologyPackVersionIds` records the versions. Action
  types run since Phase 5 (below).

## Ontology from uploaded files and sharing (Existing since Phases 12–13)

- An ontology is created by name and built from two uploaded files, as in the
  user's earlier product: the OWL/Turtle model (`.ttl`) and the R2RML mapping
  (`.r2rml.ttl`), stored as Files (`OntologyPacks.ModelFileId`,
  `MappingFileId`, `ModelSummary`). Each upload rebuilds the working model
  (draft): object, link and value types, properties and `Sql` bindings come
  from the files; policies, writeback, interfaces, actions, functions and
  automations made in Lumora stay. API names are the model's own
  (`BikeModel`, `frame_size`). `/api/ontology/packs/{id}/model-files`.
- The mapped tables are not read (the earlier product does not read them
  either): `Sql` bindings feed the Properties and Lineage pages only.
- Each upload generates the operational spec for agents (other-language
  names, units, sources, code lists, tables; at most 24,000 characters); a
  hand-edited spec is kept until Regenerate.
- Sharing per ontology: the creator owns it; `OntologyPackShares` grant
  `ONTO_VIEW`, `ONTO_MANAGE`, `ONTO_PUBLISH`, `ONTO_DELETE`, `ONTO_SHARE`. Since
  Phase 15 they are the only grants besides the owner and
  `CAN_MANAGE_ONTOLOGY`, and they cover object data and actions too (as the
  roles Viewer, Editor and Owner).
- Web: Object Types, Properties, Link Types, Value Types, Model canvas,
  Lineage, Policies, Versions, Publications, Settings, Share.

## Ontology Engine reads (Existing since Phase 4)

- Source files: editors upload the `.xlsx` or `.csv` files a published
  version's `File` bindings name (`OntologySourceFiles`, up to 10 MiB, private
  Blob Storage; new files under `tenants/{tenant}/files/{id}` since Phase 15).
  The platform `TabularDataReader` reads them within bounds, the indexer maps
  rows into `OntologyObjects` (typed jsonb properties, title, source file) and
  records row errors (first 100). Re-uploading replaces the file's objects;
  publishing a version re-indexes the pack.
- Object reads (`OntologyObjectService`): get, query with filters, sort,
  projection, keyset paging, aggregates (count, sum, average, min, max, group
  by) and link traversal through a link's `foreignKeyProperty` (one-to-one and
  one-to-many, both directions). Object store queries run in PostgreSQL with
  parameterized jsonb predicates. Six `System` types (agents, threads,
  messages, files, knowledge files, runs) read through the owning feature's
  visibility rules.
- Access: definitions are agent configuration; object data of `File` and
  `Native` types needs Viewer on the ontology, uploads and deletes need Editor,
  and outsiders get NotFound. Reads always use the latest
  published version.
- `objects.query` is an app-executed function for agents with a pack. Each
  returned object gets a run-wide citation marker (`kind: "Object"`, type, key
  and pack), so chat shows object chips that open the object in the pack.
- API: `/api/ontology/packs/{packId}/sources` (list, multipart upload,
  re-index, delete) and `/api/ontology/packs/{packId}/objects` (query, get).
  Web: Data tab (expected files, upload, status, row errors) and object browser
  (type, filters, sort, pages, object panel with links).

## Ontology actions and writeback (Existing since Phase 5)

- Action types run through `OntologyActionService`: parameters are converted
  and checked (types, value types, allowed values, referenced objects must
  exist and be visible), submission criteria are evaluated on parameters or
  on a referenced object's property (`project.status`), and the rules are
  applied in one transaction with the action log entry. Objects carry a
  `Version` concurrency token, so concurrent edits commit once.
- Writeback by backing source: `Native` objects are created, modified and
  deleted in `OntologyObjects`; `File` types with `writebackEnabled` accept
  modifications that are also stored in `OntologyObjectEdits` and re-applied
  after every re-index (an edit whose row left the file is kept and
  reported); `System` edits go through a registered writer that calls the
  owning service (only `threads`: rename the caller's thread). Publish
  refuses rules that cannot run.
- Roles: Editor runs `None`/`UserConfirms` actions; `ApproverConfirms`
  actions may be requested by a Viewer and run when an Owner of the ontology
  who is not the requester approves them (`OntologyActionProposals`). The append-only
  `OntologyActionLog` records requester, approver, agent, run, parameters and
  each object's values before and after; revertible actions can be reverted
  while their objects are unchanged since. Business audit entries record
  applied, requested, approved, rejected and reverted actions.
- Agents: the opt-in `actions.propose` function creates a pending proposal
  in the agent's pinned pack version (24-hour lifetime). The chat streams an
  `action.proposed` event, shows a card the user confirms or rejects,
  history returns proposals with their current status, and later replies get
  the conversation's recent outcomes. The pack summary lists action
  parameters, approval and criteria.
- API: `/api/ontology/packs/{packId}/actions` (list, `{actionType}/apply`),
  `/action-proposals`, `/action-log` (with `{entryId}/revert`) and
  `/api/ontology/action-proposals/{id}` (`confirm`, `reject`). Web: action
  form from the object panel, pack Actions tab (pending approvals, action
  log with revert), proposal cards in chat.

## Ontology and tools (Partial)

| Existing element | Reality |
| --- | --- |
| `AgentFunctionMappingEntity` | Assigns a product feature (`speakingExaminer`) to one agent; a product setting, not a tool |
| Platform `AiToolDefinition`, `AiToolCall`, `AiToolResult` | Used for tool-calling turns; `IToolExecutor` was removed |
| Platform `Abstractions/Ontology` folder | Empty |
| Platform `FoundryChatRequest` and `AiChatStreamEvent` | Tools, tool results, reasoning summaries (Phase 1) and code interpreter file IDs with hosted tool call events (Phase 2) |
| Web agent editor | Markdown instructions editor with preview and policy version; Functions selector (Phase 2); Ontology pack selector (Phase 3) |
| Web Ontology area | Packs the user owns, was shared or may manage (Phase 15: no workspaces); pack page with a left menu (Phase 12): model pages from the uploaded files, versions, publish, policies, export, a definition editor for every kind (types from the files are rebuilt by the next upload), Data and object browser (Phase 4), action forms, Actions tab and chat proposal cards (Phase 5), Share (Phase 13). JSON import left the UI in Phase 12 (the API remains). Since 2026-11-16 the list page and pack header follow the earlier product (search, workspace menu, Share / Edit / ⋮), the pack page has ten sections (advanced options inside Settings), and Objects, Actions and Automations are separate pages (`/ontology/objects`, `/actions`, `/automations`) |

## Gap to target

| Target capability | Gap |
| --- | --- |
| File analysis outputs | Files the code interpreter writes are delivered to the chat as attachments: the cited ones, or, when the answer cites none, those the code wrote (any type, up to 25 MB; Phase 7, widened 2026-11-19); OpenAI .NET cannot read `failed`/`incomplete` code interpreter items (the reply fails as `ProviderUnavailable`) |
| Tools beyond direct chat | Group members run `knowledge.search`, `objects.query` and `actions.propose` with a trace (Phase 7–8); proposals are confirmed on the group message and step details load through the conversation (Phase 8); group files are staged for `files.analyze` (Phase 9); realtime voice offers no functions |
| Citation pages | Provider search results have no page numbers |
| Ontology Engine | Reads, writeback, `System` filters in SQL and many-to-many traversal (Phases 4–7). Phase 8: object security policies on every read path, interfaces, function-backed rules (four registered rule functions: increment, copy, multiply, stamp), many-to-many link edits, automations (schedules, object and action events; actions, notifications, signed webhooks) and read-only `External` types from REST connectors. Only the `threads` title has a System writer; connectors are read-only |
| Agent scope | Packs, functions and an optional allow-list of the action types `actions.propose` may use (Phase 7) |
| Ontology access | Owner, shares and `CAN_MANAGE_ONTOLOGY` govern each ontology and its data; agents are reached through agent members, visibility and tenant `Agent.*` permissions (Phase 15 removed workspaces) |
| Unified files | Every upload is a `Files` record; storage facts live only there (contract step, Phase 7); blobs carry `purpose`/`state` index tags (no lifecycle rules configured); workbook sheets download as CSV; PDF and Word files get extracted text as a derived artifact and a text preview in chat (Phase 8; no OCR, no thumbnails) |
| Evaluation | Suites of cases per agent, runs across models with deterministic checks and a rubric grader, promotion of one's own chat runs with personal data removed (Phase 8); schedules and run comparison (Phase 9) |
| Retention | Files of archived agents are kept while archived; an administrator sets in Settings how many days later they are released (per tenant, Phase 14; off by default) |
