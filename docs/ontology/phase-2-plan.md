# Phase 2 plan: `files.analyze` and the function selector

Working tracker for roadmap Phase 2. Check a box only after the work is
implemented **and** its validation passed; record evidence in the
[evidence log](#evidence-log). Items that cannot be verified here go to the
roadmap's [Pending verification](roadmap.md#pending-verification) table.

## Resume here

- Updated: 2026-11-10
- Current task: none; Phase 2 is complete.
- Next action: Phase 3 (Ontology Language and workspaces) after review.
  Untested items are in the roadmap's Pending verification table.
- Blockers: none.

## Goal

A user attaches an Excel, CSV, PDF or text file in chat and asks a question
about it. The agent calls `files.analyze`; the chat shows the step live as a
LumoraOntology call with the generated code, its output and logs; the answer
is grounded in what the code returned. In Agent Studio an administrator
chooses which functions an agent may use (`knowledge.search`,
`files.analyze`), from a catalog served by the backend.

### In scope

- Code interpreter support in `lumora-ai-platform` (request option, stream
  events, outputs).
- `files.analyze` as a provider-hosted ontology function; staging of the
  thread's attachments to the provider; trace steps with code and output.
- Chat attachments: Excel (`.xlsx`) and CSV in addition to existing types.
- Agent function selection: persistence, function catalog endpoint, agent
  create and update contracts, Agent Studio selector.
- AppKit and web: code and output panels in activity details, Functions
  selector.

### Out of scope

- Files produced by the sandbox (charts, exported files): image outputs are
  recorded as "image output omitted".
- Tools in group chat and voice.
- An app-controlled sandbox (Azure Container Apps dynamic sessions).
- Ontology packs and object types (Phase 3).

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P2-D1 | Sandbox: the Foundry built-in code interpreter (provider-managed container). It needs no new Azure resource, isolates code outside the API process, and matches the earlier SkyOntology behavior. An app-controlled sandbox remains an option if data residency or cost requires it later. | Agreed (delegated to Claude by the user; reversible) |
| P2-D2 | `files.analyze` is a **provider-hosted** function: the registry declares it, the runtime enables the provider code interpreter tool only when the agent selected the function **and** the thread has analyzable files, and provider code-interpreter items become trace steps (`files.analyze`, input = code, output = logs). The app does not execute code. | Agreed |
| P2-D3 | Files available to the sandbox: verified attachments of the current thread's user messages, newest first, at most 10. Each is uploaded to the provider once; the provider file ID is cached on the attachment row and reused. | Agreed |
| P2-D4 | New attachment types: `.xlsx` (ZIP signature plus OOXML content type) and `.csv` (strict UTF-8 text), 10 MiB. They are staged for analysis only and never inlined into the model input. | Agreed |
| P2-D5 | Function selection is stored per agent (`AgentOntologyFunctions`: tenant, agent, function API name). The migration grants `knowledge.search` and `files.analyze` to existing agents so Phase 1 behavior continues; new agents default to both. An empty selection means no functions. | Agreed |
| P2-D6 | Function catalog `GET /api/ontology/functions` lists registered functions (API name, display name, description, kind). Agent create and update accept `functions` (API names); unknown names are validation errors. | Agreed |
| P2-D7 | Limits: code interpreter offered at most once per run setup; outputs stored bounded (32 KiB per step, as Phase 1); container cost noted in usage docs. | Agreed |
| P2-D8 | Each turn uses an automatic container with the thread's staged file IDs (stateless and robust). Reusing the previous turn's container (S3 showed it keeps Python state) is a later optimization because containers expire when idle. | Agreed after spike |

## Workstreams and tasks

### S Spike (live, at most 4 model calls)

- [x] **S1** Code interpreter in a Foundry project conversation with an
  automatic container and uploaded file IDs (`.xlsx` and `.csv`): stream event
  sequence, code, logs output, completion.
- [x] **S2** Code interpreter together with function tools in one request.
- [x] **S3** Second turn in the same conversation: whether files must be sent
  again and whether the container persists.

### P1 Platform

- [x] **P1.1** `FoundryChatRequest.CodeInterpreterFileIds` (provider file IDs);
  maps to `CodeInterpreterTool` with an automatic container; request outputs
  with `IncludedResponseProperty.CodeInterpreterCallOutputs`.
- [x] **P1.2** Stream events for hosted tool calls: `AiHostedToolCall`
  (kind `CodeInterpreter`, item ID, phase started or completed, code, logs,
  image output count, status).
- [x] **P1.3** `UploadFileAsync` reused for staging; validation, cancellation,
  safe logging (no code or output in logs).
- [x] **P1.4** Tests: options mapping, stream mapping with provider-shaped
  updates, fakes for hosted calls.

### P2 Backend

- [x] **P2.1** Function kinds: `AppExecuted` (Phase 1) and `ProviderHosted`;
  `FilesAnalyzeFunction` metadata; catalog query.
- [x] **P2.2** `AgentOntologyFunctions` entity, configuration, repository;
  migration with backfill for existing agents; back up the local database
  first.
- [x] **P2.3** Agent create and update `functions`; validators; response
  includes selected functions; registry offers only selected functions.
- [x] **P2.4** Attachments: `.xlsx` and `.csv` rules and signature checks;
  never inlined; provider file ID cache columns on chat attachments.
- [x] **P2.5** Staging service: resolve the thread's analyzable files, upload
  missing ones through the platform, cache IDs; bounded count.
- [x] **P2.6** Runtime: enable the code interpreter when selected and files
  exist; map hosted calls to `ToolCallStarted`/`ToolCallCompleted` steps
  (`files.analyze`, code as input, logs as output); instructions mention
  attached file names.
- [x] **P2.7** `GET /api/ontology/functions` with permission; HTTP tests.
- [x] **P2.8** Tests: selection rules, staging reuse and limits, hosted step
  mapping, attachments validation, migration backfill behavior.

### P3 AppKit and web

- [x] **P3.1** SDK: function catalog API, agent `functions` field.
- [x] **P3.2** UI: activity details render code and output in monospace
  panels (`files.analyze` input is code).
- [x] **P3.3** Web: Functions multi-select in the agent editor from the
  catalog; attachment picker accepts `.xlsx` and `.csv`; locales.
- [x] **P3.4** Tests and package refresh.

### P4 Quality and handoff

- [x] **P4.1** Full regression on all four repositories.
- [x] **P4.2** Mocked browser E2E: analyze activity with code and output,
  functions selector.
- [x] **P4.3** Live E2E with an attached workbook, using local Azurite for
  chat attachment storage if possible; otherwise add to Pending verification.
- [x] **P4.4** Docs: current state, agent runtime, data and files, AppKit and
  web docs; final summary.

## Risks

| Risk | Mitigation |
| --- | --- |
| OpenAI .NET 2.14.0 throws while reading code interpreter items with status `failed` or `incomplete` | The reply fails explicitly as `ProviderUnavailable`; a test pins the limitation so an SDK upgrade prompts mapping those statuses to failed steps |
| Code interpreter container cost per session | Offered only when the agent selected `files.analyze` and the thread has files |

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-09 | S1–S3 | Harness in the session scratchpad, `gpt-4.1-mini`, 2 model calls. S1/S2: `.xlsx` (2 sheets) and `.csv` uploaded with the platform `UploadFileAsync`, automatic container with both file IDs, plus a function tool. One response made 6 code interpreter calls (event sequence `OutputItemAdded > CodeInterpreterCallInProgress > CodeDelta* > CodeDone > Interpreting > Completed > OutputItemDone`), each `CodeInterpreterCallResponseItem` carried code and a logs output when `CodeInterpreterCallOutputs` was included; answer correct (Tokyo 1 120.5, 1 transfer, 2 won). Files mounted as `/mnt/data/assistant-<id>-<name>`. S3: same conversation reusing the container ID worked and kept Python variables (total 750). Uploaded files deleted |
| 2026-11-09 | P1.1–P1.4 | `FoundryChatRequest.CodeInterpreterFileIds` (1–20 non-blank IDs, else `InvalidCodeInterpreterFiles`) adds `CodeInterpreterTool` with an automatic container and `CodeInterpreterCallOutputs`; `AiHostedToolCall` (started on `CodeInterpreterCallInProgress`, completed from the `code_interpreter_call` item with code, joined logs, image count, success). Staging reuses `UploadFileAsync`. `CodeInterpreterTests` 8 cases, including a test pinning the SDK limitation above. Platform tests 87/87 |
| 2026-11-09 | P2.1–P2.8 | Function kinds (`AppExecuted`, `ProviderHosted`), `FilesAnalyzeFunction`, registry `Catalog` and selection-aware `GetAvailableToolsAsync`. `AgentOntologyFunctions` table plus attachment `ProviderFileId`/`ProviderFileStagedAt`; migration `20261109154754_AddAgentOntologyFunctions` with backfill, applied locally after a backup (`db-backups/lumora-language-db-dev-pre-agent-ontology-functions-20261109224742.dump`); 6/6 agents received both functions. Agent create (default all) and update (null keeps) accept `functions`; unknown or duplicate names are validation errors. `.xlsx`/`.csv` grants and content checks; never inlined. `ChatFileStagingService` (this message first, then the thread's newest, at most 10, cached IDs, failures skipped). Hosted calls become `files.analyze` steps (code input, logs output, image note, `CodeExecutionFailed`). Hosted File Search is no longer sent; knowledge is reached only through a selected `knowledge.search`. `GET /api/ontology/functions` (`Agent.View`). Tests: 22 new cases (chat staging and reuse, limits, failure skip, no-functions agent, trace mapping, selection rules, attachment checks, registry, migration backfill SQL, catalog HTTP 401/403/200). Backend 1244 pass, 5 pre-existing failures unchanged; `dotnet format` clean on changed files. Live: catalog 401 anonymous and 200 signed in; knowledge agent returns both functions; Phase 1 live E2E 14/14 |
| 2026-11-10 | P3.1–P3.4 | SDK: `client.ontology.listFunctions()`, `OntologyFunctionKind`, `OntologyFunctionApiName`, `agentFunctionSelectionSchema`; agent `functions` on request (distinct dotted names, at most 20) and response (optional). UI: `AgentStepDetails` (code keeps line layout under "Code", JSON input indented, failure code shown, panels keyboard-scrollable). Web: `agentFunctionsField.tsx` in the agent editor (catalog, localized names and descriptions, new agents default to all, untouched selection is not sent), `listOntologyFunctions` query, `updateAgent` now invalidates the agent's cache entry; chat picker accepts `.xlsx`/`.csv` with the type taken from the extension (Windows reports `.csv` as `application/vnd.ms-excel`); 15 strings in 5 locales. Fixed a pre-existing editor bug found by E2E: after editing an agent, "Create agent" was prefilled with that agent (RTK `data` kept the previous result; the editor now uses `currentData` for the current agent only). AppKit 74/74, typecheck and build pass; web lint and typecheck pass, tests 446/450 (4 pre-existing learnerPages failures), production build passes |
| 2026-11-10 | P4.1–P4.3 | Regression: platform 87/87; backend 1251 pass, 5 pre-existing failures; AppKit 74/74; web 446/450 (pre-existing). Browser (session scratchpad scripts): Phase 1 mocked 16/16, Phase 2 mocked 24/24 (workbook upload with spreadsheet type, attachment sent, `files.analyze` steps with code and output, failed step with `CodeExecutionFailed`, axe clean for activity and selector, no overflow at 375px, selector keyboard toggle, save sends only selected functions, untouched save omits `functions`, create not prefilled), Phase 1 live 14/14, Phase 2 live 12/12 with the test account, local Azurite (HTTPS, CORS) and Foundry `gpt-4.1-mini`: workbook answer 272.7 and one move to Tokyo 1, CSV answer 750, a third turn without attachments re-read the workbook (Tokyo 1, 14 staff) with no new upload (DB: 2 attachments, 2 provider files, 3 completed runs with 3, 2 and 1 `files.analyze` steps). Live runs showed model variance (gpt-5-mini sometimes emits no reasoning summary; answer wording varies), so assertions check facts, not phrasing. Live review also improved step summaries: the first comment among the first five lines, not the first line (`import pandas as pd`) |
| 2026-11-10 | P4.4 | Agent deletion now also deletes chat files staged for analysis (found in review; repository test added). Docs: `current-state.md`, `agent-runtime.md`, `data-and-files.md`, `roadmap.md` (Phase 2 done, Pending verification), `AGENTS.md`; platform, AppKit and web `docs/lumora-ontology.md` |
| 2026-11-10 | Follow-up (live) | With permission to create and delete test data: a new agent with only `files.analyze` read a TXT (2 failed inspections), a Markdown file (last heading Phase C) and a PDF (total 2,080,000 JPY) through code; deleting the chat removed all three staged provider files (checked against Foundry); an agent with chat history is refused deletion (409) and archived; an agent without history is deleted with its function rows. The first run exposed two defects, now fixed with tests: a client that disconnected during "delete all" stopped external cleanup halfway (5 of 10 staged files left), and staged files had no retry. Cleanup now runs after the commit without the request's token (four at a time, two-minute cap), staged-file deletion joins the attachment's `CleanupPending` retry and clears `ProviderFileId` once done. Earlier E2E chats were then deleted and the cleanup endpoint retried the leftovers: 13 + 3 staged files removed, none left. Backend 1253 pass (5 pre-existing failures) |

## Final summary

Phase 2 is complete. Agents choose their LumoraOntology functions in Agent
Studio from a backend catalog. A user can attach Excel or CSV files in chat;
when the agent has `files.analyze`, the thread's files are staged to Foundry
once and the code interpreter reads them. Every code run appears live as a
LumoraOntology step with its code and output, and survives reload. Knowledge
is reached only through a selected `knowledge.search`; hosted File Search is
no longer sent.

Not verified live (see the roadmap's Pending verification and Phase 7):
attachment upload against storage reachable over trusted HTTPS without the
test's URL rewrite, and failed or incomplete code interpreter runs (SDK
limitation). Chat deletion cleanup and `files.analyze` over PDF, TXT and
Markdown were verified live afterwards (see the evidence log).

Known issues outside this phase are listed in the roadmap's Phase 7.
