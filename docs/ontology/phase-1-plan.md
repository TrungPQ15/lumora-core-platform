# Phase 1 plan: runtime foundation and `knowledge.search`

This is the working tracker for roadmap Phase 1. Check a box only after the
work is implemented **and** its listed validation passed; record the evidence
in the [evidence log](#evidence-log). Anyone opening this file should be able
to tell exactly what is done, what is next, and what is blocked.

## Resume here

- Updated: 2026-11-09
- Current task: **none** — Phase 1 complete; see [Final summary](#final-summary).
- Next action: review the unstaged changes; choose the Phase 2 sandbox provider.

## Goal

A user chats with an agent that has knowledge files. The agent decides to call
`knowledge.search`, the chat shows the step live (name, query, status,
duration), the answer cites the files it used, and after reload the activity
and citations are still there. Chats without tools behave exactly as today.

### In scope

- Tool-calling model turns in `lumora-ai-platform`.
- Agent run loop with limits, cancellation, and persisted trace (`AgentRuns`,
  `AgentRunSteps`) in `lumora-language`.
- Function registry with one real function: `knowledge.search`.
- Reasoning summaries for deployments that support them.
- New SSE events, history fields, and a run detail endpoint.
- AI AppKit SDK, hooks, and UI for activity, citations, and the markdown
  instructions editor; web integration.

### Out of scope (later phases)

- `files.analyze` and the code sandbox (Phase 2).
- Function selection UI and function catalog endpoint (Phase 2).
- Ontology packs, object types, actions, workspaces (Phases 3–5).
- Tools in group chat, voice, and integrated study features. Their behavior
  must not change.
- Page numbers in citations (see D2).
- A tenant setting to hide reasoning summaries.

## Authorization and boundaries

Granted by the user on 2026-11-09:

- Create EF migrations and update the **local** database.
- Restart or reset the **local** Lumora API and web processes.

Still not allowed: staging or production changes, Azure resource creation,
deployment, package publishing, any Git index operation. "Reset localhost"
never means dropping the database or deleting chat history. Back up the local
database before every migration.

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| D1 | `knowledge.search` is an **app-executed function**: the runtime calls the vector store search API itself, so the query, results, permissions, and trace are in Lumora's control. If spike S3 shows Foundry does not support vector store search, fall back to the provider-hosted File Search tool with `FileSearchCallResults` included and map its call items to trace steps. | Agreed: S3 passed, app-executed |
| D2 | Citations show file name and quoted passage. Foundry File Search results carry file ID, file name, text, score, and file attributes, but no page number (verified in OpenAI .NET SDK 2.14.0). Page numbers need app-side chunking with page metadata and are deferred. | Agreed |
| D3 | Reasoning summaries are requested only for deployments whose catalog `Metadata` contains `{"supportsReasoningSummary": true}`, following the existing `supportsTemperature` pattern in `AiModelCapabilities`. Raw reasoning is never requested or stored. | Agreed |
| D4 | Until the Phase 2 function selector exists, `knowledge.search` is offered automatically to agents that have an active vector store, replacing the hosted File Search tool for direct chat. Agents without knowledge get no tools, so their requests are unchanged. | Agreed |
| D5 | Default limits: at most 6 model calls per run, 30 s per function call, 12,000 characters of function output returned to the model, 32 KiB of input and output stored per step, 8 search results per call. Values live in a bound options class with constants for the section name. | Agreed |
| D6 | The AppKit SDK becomes tolerant of unknown SSE events **before** the backend emits any new event, so existing clients never break. | Agreed |
| D7 | Citations use source markers. `knowledge.search` labels results `S1`, `S2`, …; the runtime instructs the model to cite as `[S1]`; the server stores the marker-to-file map on the run; the UI renders markers as citation chips. Markers that do not match a returned source are shown as plain text. | Agreed |
| D8 | Provider tool names allow only `[A-Za-z0-9_-]` (no dots). Ontology API names such as `knowledge.search` are mapped to tool names by replacing `.` with `_` (`knowledge_search`); the registry keeps the mapping and rejects collisions. | Agreed |

## Workstreams and tasks

Task IDs are stable; reference them in the evidence log.

### P0 Baseline and safety

- [x] **P0.1** Record baseline results:
  `dotnet build` and `dotnet test` for `lumora-ai-platform` and
  `lumora-language`; `yarn typecheck`, `yarn test`, `yarn build` for
  `lumora-ai-appkit`; `yarn lint`, `yarn typecheck`, `yarn test`,
  `yarn build` for `lumora-language-web`. Record counts and existing failures
  so later regressions are distinguishable.
- [x] **P0.2** Identify the local PostgreSQL database and the running API and
  web processes (ports, PIDs) from configuration and the process list.
- [x] **P0.3** Back up the local database with `pg_dump` to a path outside
  source control; record the path.

### S Spike: verify provider behavior (live, at most 6 model calls)

Use a small console harness outside the repositories, against the local
Foundry configuration. Record each result in the evidence log.

- [x] **S1** Function tool round trip inside a Foundry project conversation:
  a response that returns a function call, then a follow-up request with
  `function_call_output` in the same conversation that produces the final
  text.
- [x] **S2** Reasoning summary stream events for one reasoning-capable
  deployment in the catalog; confirm which deployments return them.
- [x] **S3** `VectorStoreClient.SearchVectorStoreAsync` against an existing
  agent vector store on the Foundry project endpoint: response shape, file
  name availability, score. Decide D1.
- [x] **S4** Parallel function calls in one response: confirm the adapter
  must handle several calls per turn.

### P1 Platform contracts (`lumora-ai-platform`)

- [x] **P1.1** Extend `Abstractions/Chat/Chat.cs`, keeping existing callers
  source-compatible:
  - `FoundryChatRequest`: optional `Tools` (`AiToolDefinition` list),
    `ToolResults` (`AiToolResult` list), `IncludeReasoningSummary`.
    `Message` may be empty only when `ToolResults` are present.
  - `AiChatStreamEvent`: optional `ReasoningText` (delta) and `ToolCalls`
    (`AiToolCall` list, delivered with completion).
- [x] **P1.2** Add `SearchAsync` to `IFoundryFileSearchClient` with
  `AiFileSearchRequest(VectorStoreId, Query, MaxResults)` and
  `AiFileSearchResult(ProviderFileId, FileName, Text, Score)` (skip if D1
  falls back).
- [x] **P1.3** `MicrosoftFoundryChatRuntime`:
  - map tool definitions to `ResponseTool.CreateFunctionTool`;
  - map tool results to `ResponseItem.CreateFunctionCallOutputItem`;
  - set `ReasoningOptions.ReasoningSummaryVerbosity = Auto` when requested;
  - emit reasoning summary deltas from
    `StreamingResponseReasoningSummaryTextDeltaUpdate`;
  - collect `FunctionCallResponseItem` from
    `StreamingResponseOutputItemDoneUpdate` and return them on completion;
  - treat "completed with tool calls and no text" as success; keep
    "completed with neither text nor tool calls" as an error;
  - keep the hosted File Search tool path for requests that pass vector
    stores (group chat and others still use it).
- [x] **P1.4** `MicrosoftFoundryFileSearchClient.SearchAsync` via the
  protocol method, with request validation, cancellation, safe failure
  logging, and no logging of queries or results.
- [x] **P1.5** `Testing/Fakes.cs`: a scripted chat runtime that plays a
  sequence of turns (text, tool calls, reasoning, errors) and records the
  requests it received; a fake file search client.
- [x] **P1.6** Tests in `tests/Lumora.AI.Platform.Foundry.Tests`:
  options mapping (tools, tool results, reasoning, no-tool request
  unchanged), request validation (empty message with and without tool
  results), search request validation and cancellation. Use SDK model
  factories for stream update mapping where available; otherwise extract a
  testable internal mapper.
- [x] **P1.7** Update `docs/lumora-ontology.md` current state.

Validation: platform `dotnet build` and `dotnet test`; `lumora-language`
build still passes against the changed contracts.

### P2 Run persistence (`lumora-language`)

- [x] **P2.1** Domain (`Features/Agents`):
  - `AgentRunEntity`: `Id`, `TenantId`, `SessionId`, `UserMessageId`,
    `AssistantMessageId?`, `AgentId`, `AiModelDeploymentId`, `Status`,
    `PolicyVersion?`, `StartedAt`, `FirstOutputAt?`, `CompletedAt?`,
    `ModelCallCount`, `InputTokenCount?`, `OutputTokenCount?`, `ErrorCode?`,
    `Citations` (`jsonb`, display data only), `CorrelationId`.
  - `AgentRunStepEntity`: `Id`, `TenantId`, `RunId`, `Sequence`, `Kind`
    (`Reasoning`, `ToolCall`), `Name`, `ProviderCallId?`, `Status`,
    `InputSummary`, `Input?`, `Output?`, `ErrorCode?`, `StartedAt`,
    `CompletedAt?`.
  - Enums `AgentRunStatus` (`Running`, `Completed`, `Failed`, `Cancelled`,
    `LimitReached`), `AgentRunStepKind`, `AgentRunStepStatus`.
  - `IAgentRunRepository`.
- [x] **P2.2** Infrastructure: table name constants in `AgentTableNames`;
  configurations with tenant-composite foreign keys like existing agent
  tables; indexes `(TenantId, SessionId, StartedAt)` and
  `(TenantId, RunId, Sequence)` unique; max lengths; `AgentRunRepository`
  with tenant- and user-scoped reads.
- [x] **P2.3** Delete paths: session delete and delete-all soft-delete runs
  with their messages; steps are hidden through the run query filter. Agent
  delete needs no change: it is already refused while any chat session
  exists (`HasRetainedHistoryAsync`), and every run belongs to a session.
  Tests in `AgentRunTests`.
- [x] **P2.4** Migration `AddAgentRuns` (additive only). Back up first
  (P0.3), apply to the local database, verify tables and indexes, record the
  backup path and migration ID.

Validation: build, existing tests, new repository and deletion tests.

### P3 Function registry and `knowledge.search`

Placement follows the target architecture: functions belong to the ontology
engine, so they live in a new `Features/Ontology/Functions` folder in
Application.

- [x] **P3.1** Contracts: `IOntologyFunction` (`ApiName`, `DisplayName`,
  `Description`, JSON parameter schema, `ExecuteAsync(context, arguments,
  cancellationToken)`), `OntologyFunctionContext` (tenant, user, agent,
  session, run, correlation ID), `OntologyFunctionResult` (model content,
  stored output, input summary, citations, error code).
- [x] **P3.2** `OntologyFunctionRegistry`: resolves functions by API name,
  validates arguments against the schema (required fields, types, lengths),
  enforces the per-call timeout, and returns explicit errors for unknown
  functions and invalid arguments.
- [x] **P3.3** `KnowledgeSearchFunction` (`knowledge.search`, parameter
  `query`, 1–500 characters):
  - only for the agent's own active vector store;
  - maps `ProviderFileId` results to that agent's `AgentKnowledgeFile` rows;
    results for unknown or other agents' files are dropped;
  - labels results `S1…Sn`, returns bounded text to the model, and returns
    citations (`marker`, `knowledgeFileId`, `fileName`, `quote`);
  - an empty result is a successful "no results" answer, not an error.
- [x] **P3.4** Register in the API composition root.
- [x] **P3.5** Tests: schema validation, unknown function, timeout,
  cancellation, cross-agent file filtering, empty results, output
  truncation marker, citation numbering.

### P4 Agent run orchestrator

Keep `AgentChatCommandService` focused on session and message persistence;
move the loop into a dedicated `Features/Agents/Runtime/AgentRunOrchestrator`
used by both the JSON and SSE paths.

- [x] **P4.1** `AgentRuntimeOptions` (D5 limits) with a section-name
  constant and validation at startup.
- [x] **P4.2** Orchestrator loop:
  1. build tools from the registry for this agent (D4);
  2. call the provider; forward reasoning and text deltas;
  3. on tool calls: persist steps as `Running`, execute through the
     registry (sequentially, in provider order), persist results, send tool
     results back;
  4. stop on final text, error, cancellation, or limits.
- [x] **P4.3** Instructions assembly: author instructions unchanged, then a
  runtime section describing available tools and the `[S1]` citation rule.
  Extract `Policy-Version` from the first instruction line when present.
- [x] **P4.4** Status handling: `Completed`; `Failed` with error code on
  provider or function failures; `Cancelled` on stop or disconnect (steps
  still running become `Cancelled`); `LimitReached` with an explicit
  message. A failed run never persists an assistant message as completed.
- [x] **P4.5** Usage: sum provider-reported tokens over all model calls into
  the existing per-message `AiUsageRecords` row and the run totals; if any
  call lacks usage, totals stay null (never zero).
- [x] **P4.6** Persistence timing: user message and run row at start; each
  step when it starts and ends; assistant message, citations, and usage in
  one save at completion.
- [x] **P4.7** Tests with the scripted runtime:
  - no-tool path produces the same events, messages, and usage as before
    (regression);
  - one tool call; two sequential rounds; two parallel calls in one turn;
  - tool error and invalid arguments are returned to the model and traced;
  - unknown tool name;
  - model-call limit reached;
  - function timeout;
  - cancellation during model call and during function call;
  - provider error after a tool step;
  - usage aggregation with missing usage;
  - reasoning deltas persisted as one bounded step;
  - group chat and integrated study requests unchanged (no tools sent).

### P5 API

- [x] **P5.1** SSE mapping in `AgentsController.StreamChat` for new events:
  `reasoning` (`{runId, stepId, text}`), `tool_call.started`
  (`{runId, stepId, name, label, inputSummary}`), `tool_call.completed`
  (`{stepId, status, durationMs, errorCode?}`). `start` gains `runId`;
  `complete` gains `citations`. Heartbeats, `error`, and `[DONE]` unchanged.
- [x] **P5.2** History: assistant messages in session message pages include
  `run` (`id`, `status`, `thinkingMs`, compact steps) and `citations`.
- [x] **P5.3** `GET /api/agents/{agentId}/chat/sessions/{sessionId}/runs/{runId}`
  with `Permissions.Agent.Chat`, active membership, agent access, and
  session ownership; returns steps with bounded inputs and outputs. Route
  constant in `ApiRoutes`.
- [x] **P5.4** JSON chat route returns `runId` and `citations` on the
  assistant message.
- [x] **P5.5** HTTP tests: event order and payloads, history shape, run
  detail 200/403/404 including another user's and another tenant's run,
  JSON route parity.

### P6 AI AppKit (`lumora-ai-appkit`)

- [x] **P6.1** SDK compatibility first (D6): `parseStreamEvent` ignores
  unknown event names instead of throwing; ordering rules accept the new
  events between `started` and `completed`. Ship and verify before P5.1 runs
  against the web.
- [x] **P6.2** SDK types and parsing for `reasoning`, `tool_call.started`,
  `tool_call.completed`, `runId` on `started`, `citations` on `completed`;
  history schema fields; run detail API method.
- [x] **P6.3** Activity state: the web drives chat through the SDK (RTK Query),
  not the hooks package, so the ordered activity state lives in a pure SDK
  reducer (`reduceAgentActivity`, `activityFromRunSummary`,
  `splitCitationMarkers`) usable by web, hooks and React Native. Hooks add
  `useAgentRun` for lazy run details.
- [x] **P6.4** UI: `AgentActivity` (collapsed "Thought for N seconds",
  reasoning text, one row per step labeled LumoraOntology with name, input
  summary, status chip, duration, lazy details), `CitationChip`,
  `InstructionsEditor` (Write and Preview tabs, injected preview renderer,
  section template, counter, `Policy-Version` badge). Compose from
  `@trungpq15/lumora-ui`; accessible disclosure semantics.
- [x] **P6.5** Tests: parser (old and new events, unknown events, bad
  order), hooks lifecycle, component rendering and keyboard behavior.
- [x] **P6.6** Build, then refresh the web's local `file:` package through
  the established workflow.

### P7 Web (`lumora-language-web`)

- [x] **P7.1** `agentChatPage`: handle new events explicitly; ~~stop treating
  every non-delta event as completion~~ (done early, see evidence log); render `AgentActivity` above the
  streaming answer; keep the existing thinking indicator until the first
  reasoning or text event.
- [x] **P7.2** Citations: transform `[Sn]` markers in assistant markdown
  into citation chips (file name and quote in a popover) without enabling raw
  HTML; unknown markers stay plain text.
- [x] **P7.3** History reload shows activity and citations from the message
  page; details load lazily from the run endpoint.
- [x] **P7.4** Agent editor: replace the instructions `Textarea` with
  `InstructionsEditor`; the agent detail view renders instructions as
  sanitized markdown.
- [x] **P7.5** Localize all new strings in the existing locale dictionaries.
- [x] **P7.6** Node tests: stream event reducer, citation transform
  (including hostile markdown), instructions editor behavior.

### P8 Quality assurance

- [x] **P8.1** Full regression: every command from P0.1 passes with no new
  failures compared with the baseline.
- [x] **P8.2** Playwright with mocked SSE (no model calls): activity rows,
  status chips, citations, details panel, reload restores activity, mobile
  width 375 px, keyboard-only use. Stop during a tool step is covered by
  `AgentRuntimeTests.Stopping_during_a_function_call_cancels_the_run_and_its_step`;
  a mocked browser response cannot pause mid-stream.
- [x] **P8.3** Playwright live smoke (at most 8 model calls): an agent with a
  knowledge file answers a question, calls `knowledge.search`, and cites the
  file; an agent without knowledge answers without tools.
- [x] **P8.4** Accessibility: automated axe check on chat and agent editor
  with no new violations; focus order through activity details.
- [x] **P8.5** Logging review: no prompts, queries, tool inputs, tool
  outputs, or file text in logs; extend `LoggingConfigurationTests` if
  needed.
- [x] **P8.6** Performance: time to first token for a no-tool chat is not
  worse than baseline beyond normal variance (compare platform metrics).
- [x] **P8.7** Code review of the full diff for correctness and
  simplification; fix findings. Done as a focused self-review (the repositories'
  Git indexes stage whole trees, so a diff-based review tool would review
  unrelated files). Findings fixed during the phase are in the evidence log.

### P9 Documentation and handoff

- [x] **P9.1** Update `current-state.md`, `agent-runtime.md` statuses,
  `roadmap.md`, and `AGENTS.md` implementation status lines.
- [x] **P9.2** Update `docs/lumora-ontology.md` in the platform, AppKit, and
  web repositories.
- [x] **P9.3** Final summary in this file: what shipped, validation totals,
  deferred items.

## Definition of done

- Every task above is checked with evidence.
- All baseline suites pass; new tests cover each behavior in P1.6, P3.5,
  P4.7, P5.5, P6.5, and P7.6.
- No-tool chat, group chat, voice, and integrated study behave as before.
- The migration is additive and applied locally with a recorded backup.
- No secrets, prompts, tool payloads, or file contents in logs.
- Changes are unstaged; nothing is deployed or published.

## Risks

| Risk | Mitigation |
| --- | --- |
| Foundry conversations reject function call outputs or behave differently from the OpenAI API | Spike S1 before P1.3; fall back to `PreviousResponseId` chaining if needed |
| Vector store search unsupported on the project endpoint | Spike S3; fallback in D1 |
| New SSE events break deployed clients | D6: SDK tolerance ships first |
| The model ignores citation markers | Instructions plus tests on marker parsing; answers remain valid without chips |
| Tool loops increase cost and latency | D5 limits; tools offered only when the agent has knowledge |
| Large trace payloads | Size limits per step; details loaded lazily |

## Evidence log

Record date, task ID, command or check, and result. Keep entries short; never
paste secrets, prompts, or chat content.

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-09 | P0.1 | Platform: build 0 warnings; tests 58/58 (Ingestion 22, Foundry 36). Backend: build 1 warning; tests 1176 passed, 5 failed, 4 skipped. Pre-existing failures: `PublicTenantSignupTests.Signup_commits_only_after_membership_and_verification_succeed` (4 scenarios) and `LoggingConfigurationTests.Environment_logging_preserves_diagnostic_thresholds(Development)`; unrelated to agents. AI AppKit 51/51; web 442/446 (see baseline note) |
| 2026-11-09 | P0.2 | Local DB `lumora-language-db-dev` on PostgreSQL 18 (Homebrew), `localhost:5432`. The service was down: stale `postmaster.pid` pointing at PID 1043 (now `audioaccessoryd`) after a reboot; no postgres process was running. Removed the stale lock and restarted the service; recovery completed. 7 of 7 migrations applied (latest `20261106031232_AddIntegratedWritingAndWholeExamTimer`). 5 chat sessions, 0 knowledge files. API (5091) and web (3000) not running |
| 2026-11-09 | P0.3 | Backup `/Users/trungpq15/Workspace/local/db-backups/lumora-language-db-dev-pre-agent-runs-20261109161417.dump` (14 MB, custom format, 70 table-data entries). Restore with `pg_restore` |
| 2026-11-09 | S1–S4 | Harness in the session scratchpad (outside repositories), Azure CLI credential, 4 model calls. S1 `gpt-4.1-mini`: turn 1 returned 1 function call and no text (usage 77/23); turn 2 sent only `function_call_output` in the same project conversation and returned a cited answer (`[S1]`, usage 143/47). S4: 2 parallel function calls in one response. S2 `gpt-5-mini`: 97 reasoning-summary deltas (usage 33/191). S3: temporary vector store with one text file; `SearchVectorStoreAsync` returned HTTP 200 with `file_id, filename, score, attributes, content[{type,text}]`; temporary file and store deleted |
| 2026-11-09 | P1.1–P1.7 | Contracts: `FoundryChatRequest` (+`Tools`, `ToolResults`, `IncludeReasoningSummary`), `AiChatStreamEvent` (+`ReasoningText`, `ToolCalls`), `AiToolNames`, `IFoundryFileSearchClient.SearchAsync`; unused `IToolExecutor` removed. Runtime mapping moved into testable `FoundryResponseStreamState`. Fakes `ScriptedChatRuntime`, `FakeFileSearchClient`. New `ToolCallingTests` (22 cases). Platform build 0 warnings; tests 80/80 (Foundry 36→58). Consumer `lumora-language` build OK; tests unchanged at 1176 passed / 5 pre-existing failures |
| 2026-11-09 | P2.1–P2.4 | Entities `AgentRunEntity`, `AgentRunStepEntity`, enums, `IAgentRunRepository`/`AgentRunRepository` (owner-scoped reads), configurations with tenant-composite FKs, check constraints and indexes; query filters on runs and steps; session delete and delete-all mark runs deleted. Migration `20261109092934_AddAgentRuns` (Up: 2 `CreateTable`, 7 `CreateIndex`; Down also has the usual Tenants seed `UpdateData` noise seen in earlier migrations) applied to `lumora-language-db-dev` after backup P0.3; schema verified with `psql`; existing 5 sessions intact. `AgentRunTests` 4/4. Backend tests 1180 passed / 5 pre-existing failures |
| 2026-11-09 | P3.1–P3.5, P4.1 | `Features/Ontology/Functions`: contracts, `OntologyCitationScope` (run-wide `S1…Sn`, a repeated passage keeps its marker), `OntologyArgumentValidator` (schema subset), `OntologyFunctionRegistry` (tool-name mapping and collision check, validation, timeout vs caller cancellation, exceptions become failures without logging arguments), `KnowledgeSearchFunction` (own vector store only; foreign or unknown provider files dropped; duplicate provider IDs resolve to the newest file; bounded passages and quotes). App port `IKnowledgeSearchService` with Foundry adapter. `AgentRuntimeOptions` bound to `AgentRuntime` with data-annotation validation on start. Shared `InMemoryAppDb` test helper. `OntologyFunctionTests` 22/22. Backend tests 1202 passed / 5 pre-existing failures |
| 2026-11-09 | P4.2–P4.7, P5.1, P5.4 | `Features/Agents/Runtime`: `AgentRunLoop` (model and tool loop, no persistence; sequential calls in provider order; unknown, unoffered and invalid calls answered to the model; model-call limit; usage unknown until a call completes and once any call lacks usage), `AgentRunRecorder` (bounded trace entities; open steps closed on stop), `AgentRunInstructions` (author policy unchanged plus a runtime section; `Policy-Version` from the first line), `AgentRunMapper`. `AgentChatCommandService` rewritten around them: SSE saves incrementally and marks unfinished runs `Cancelled`/`Failed` in `finally`; JSON persists only on success. Agents with knowledge get `knowledge_search` instead of hosted File Search (D4); reasoning summaries only for catalog rows with `supportsReasoningSummary` (D3). Controller emits `reasoning`, `tool_call.started`, `tool_call.completed`; `start` adds `runId`; `complete` adds `runId`, `thinkingMs`, `citations` (event names in `AgentChatStreamEventNames`). Existing tests updated only where D4 intentionally changed the request (no vector store, one tool, runtime section). `AgentRuntimeTests` 13/13. Backend tests 1215 passed / 5 pre-existing failures |
| 2026-11-09 | P5.2, P5.3, P5.5 | Message history adds `run` (id, status, thinkingMs, compact steps) and `citations` to assistant messages. `GET /api/agents/{agentId}/chat/sessions/{sessionId}/runs/{runId}` (`ApiRoutes.AgentChatRun`, `Agent.Chat` policy, active membership, agent chat access, owner-scoped repository; other users get 404). HTTP tests: documented SSE event names, `LumoraOntology` label, string statuses, citations and `thinkingMs`; run detail 401/403 (no permission)/403 (not a member)/404/200 with string enums. Runtime test: history and detail after reload, another user's request is not found. Backend tests 1222 passed / 5 pre-existing failures |
| 2026-11-09 | P6.2–P6.6 | SDK: run/citation schemas and enums, history `run`/`citations`, parsing of `reasoning`, `tool_call.started`, `tool_call.completed`, `runId` on `start`, `citations`/`thinkingMs` on `complete` (known events with invalid payloads still fail), `chat.getRun`, activity reducer utilities. A new test caught `runId` missing from parsed `start` events; fixed. The older unknown-event test now uses names that are still unknown. Hooks: `useAgentRun` depends on IDs, not the key object (mounted test proves no reload). UI: `AgentActivity`, `CitationChip`, `InstructionsEditor` (labels injectable, preview renderer injected), mounted jsdom tests; `yarn test` now includes `packages/ui/tests`. AppKit typecheck, build pass; tests 70/70 (51 before). Web refreshed with `yarn install`; installed SDK, hooks and UI files match the build by SHA-256 |
| 2026-11-09 | P7.1–P7.6 | `agentChatPage`: activity state from the SDK reducer during streaming (`ChatActivity` live above the answer; the old thinking dots only when there is no activity yet), kept per finished reply and restored from history `run`; partial replies keep their activity. `chatActivity.tsx` (localized labels, lazy `getChatRun` details with formatted input and output). `AssistantMarkdown` renders matching `[S1]` markers as `CitationChip`s, never inside code and never for `[S1](url)` links. Agent editor uses `InstructionsEditor` with the chat markdown as Preview. 21 new strings in en, vi, ja, ko, zh. Tests: citation chips, hostile markdown, unchanged rendering without citations; the floating chat harness stubs the new module. Web `yarn lint` 0, `yarn typecheck` 0, `yarn build` 0, `yarn test` 445/449 (the 4 pre-existing learner page failures only) |
| 2026-11-09 | P8.2, P8.4 | Local API (5091, health live/ready 200, so DI and options validated on start) and web (3000) restarted. Browser E2E with Chrome through `playwright-cli`'s cached Playwright, API fully mocked by route interception (script in the session scratchpad `e2e/activity-mocked.mjs`, no model calls, no login): 16/16 checks. The run found and fixed: reasoning text missing after reload (history summaries now carry bounded reasoning `text`, backend and SDK); success/info/destructive badge text below AA (measured light 3.83–4.4, dark 1.55–4.4) so status chips use `outline` plus a decorative dot; `CitationChip` accessible name not containing its visible text (WCAG 2.5.3). Remaining axe findings are pre-existing and outside this phase: inbox `aria-required-children`, avatar fallback contrast, "My profile" label mismatch. Local catalog: `gpt-5-mini` `Metadata` set to `{"supportsReasoningSummary": true}` |
| 2026-11-09 | P8.5, P8.7, P9.1, P9.2 | New log statements carry only function name, run, session and vector store IDs and error types; no prompts, queries, tool payloads or file text; no new `console` output. Self-review items checked: trace persisted before tool execution, unfinished runs closed in `finally`, JSON route persists only on success, no duplicate DbContext use across tools (sequential). Docs updated: `current-state.md`, `agent-runtime.md`, `roadmap.md` link, `AGENTS.md` and `ARCHITECTURE.md` status lines, platform, AppKit and web `docs/lumora-ontology.md` |
| 2026-11-09 | P8.1 | Final regression after all fixes. Platform: build 0 warnings, tests 80/80. Backend: build 0 warnings, tests 1222 passed / 5 pre-existing failures (same tests as baseline). AppKit: typecheck, build, tests 70/70. Web: lint 0, typecheck 0, build 0, tests 445/449 (the 4 pre-existing learner page failures only) |
| 2026-11-09 | P8.3 | Live end-to-end with the user-provided local test account (credentials passed only as environment variables, never stored). Two agents created through `POST /api/agents` ("E2E Knowledge Agent" with markdown instructions and `Policy-Version: E2E_KNOWLEDGE_V1`, models `gpt-4.1-mini` and `gpt-5-mini`; "E2E Plain Agent"). Knowledge seeded with the platform adapter (vector store `vs_Wg1d5W2lfXUEIboJCMjhIK7D`, two markdown reports indexed) and registered in the local DB, because local private Blob Storage is not configured and the Service Bus queue is the shared staging namespace. Browser run with real sign-in (device trust declined): 14/14 checks — correct answer with `[S1]` chip for the bridge report, activity `knowledge.search` Done, details with the real query and matched file, popover quote, reload restores activity and chips, `gpt-5-mini` reasoning summary shown before the tool call and the Haneda report cited, plain agent answers without activity, no page errors. DB: runs `Completed`, policy version stored, 2 model calls with summed tokens for tool replies, reasoning and tool steps persisted, one usage row with real tokens per assistant message (6/6) |
| 2026-11-09 | P8.6 | Live SSE timing for a new conversation with the plain agent (3 calls): `start` 0.85–1.4 s, first text 2.9–4.6 s; events limited to `start`, `delta`, `complete`. No pre-change live baseline was recorded in P0.1, so no before/after comparison is claimed. Added work before the model call is one binding SELECT for tool availability; the run row is inserted in the existing start save |
| 2026-11-09 | P6.1 | New SDK test "unknown SSE events are skipped" failed on the old build (`CHAT_STREAM_ERROR`), passes after the fix; "known events with an invalid payload still fail" passes. AI AppKit `yarn typecheck`, `yarn build` pass; `yarn test` 51/51 |
| 2026-11-09 | P7.1 (part) | `agentChatPage` completes only on `completed` events. Web refreshed with `yarn install`; installed SDK `chatApi.js` SHA-256 matches the build (`31b55b30…`). `yarn.lock` changed only local package hashes. Web `yarn lint` 0, `yarn typecheck` 0, `yarn build` 0, `yarn test` 442/446 |
| 2026-11-09 | Baseline note | The 4 failing web tests are in `tests/learnerPages.test.mjs` and pre-existing: its `userManagementApi` mock lacks `useInviteUserMutation`, which `inviteUserDialog.tsx` imports. Unrelated to chat; not fixed |

## Final summary

Phase 1 shipped the runtime foundation and the first real ontology function.

- **Platform:** tool-calling turns (function tools, tool results, reasoning
  summaries), vector store search, scripted fakes. Verified live against Foundry.
- **Backend:** `AgentRunLoop` with limits and cancellation, function registry,
  `knowledge.search` with run-wide citations, `AgentRuns`/`AgentRunSteps`
  (migration `20261109092934_AddAgentRuns`, applied locally), activity SSE
  events, history summaries (including bounded reasoning text) and the run
  detail endpoint.
- **AppKit:** event parsing tolerant of unknown events, activity reducer,
  `useAgentRun`, `AgentActivity`, `CitationChip`, `InstructionsEditor`.
- **Web:** live and restored activity, citation chips, markdown instructions
  editor, five locales.

Validation totals: platform 80/80, backend 1222 passed (5 pre-existing
failures), AppKit 70/70, web 445/449 (4 pre-existing failures), mocked browser
E2E 16/16, live browser E2E 14/14.

Deferred:

- Exercise knowledge upload through the product path (needs local private
  Blob Storage, for example Azurite, and a non-shared Service Bus queue).
- Pre-existing failures outside this phase: `PublicTenantSignupTests` (4),
  `LoggingConfigurationTests` (1), web `learnerPages.test.mjs` (4, a mock
  missing `useInviteUserMutation`).
- Pre-existing accessibility findings: inbox `aria-required-children`, avatar
  fallback contrast, "My profile" label mismatch; `lumora-ui` badge tokens
  `success`, `info`, `destructive`, `warning` are below AA in dark mode.
- After the first reply of a new thread the page moves from `/chat` to
  `/c/{sessionId}` and remounts, so an activity panel opened in that instant
  closes again (pre-existing navigation behavior; content is restored).
- Test data kept for review: the two E2E agents and their threads in the local
  database, and the E2E vector store with two files in the Foundry project.

