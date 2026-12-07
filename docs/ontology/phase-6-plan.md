# Phase 6 plan: Unified files and data plane

Working tracker for roadmap Phase 6. Check a box only after the work is
implemented **and** its validation passed; record evidence in the
[evidence log](#evidence-log). Anything left unfixed or untested goes to the
roadmap's [Phase 7](roadmap.md#phase-7-hardening) list.

## Resume here

- Updated: 2026-11-11
- Current task: none; Phase 6 is complete (expand step).
- Next action: Phase 7 (hardening) after review: everything recorded in the
  roadmap's Phase 7 list and pending verification table.
- Blockers: none.

## Goal

Every new upload, whatever its purpose, is one `Files` record stored at the
target path `tenants/{tenantId}/workspaces/{workspaceId}/files/{fileId}/original`,
with its content hash, verified type and derived artifacts beside it. Chat
attachments, group attachments, agent knowledge and pack source files point
at their file instead of owning blob facts. A file attached in chat can be
promoted to the agent's knowledge without copying bytes, and staged provider
files are reused by content hash across threads. Existing blobs and records
stay readable unchanged.

### In scope

- Workspaces own agents (`WorkspaceId`, backfilled to the tenant's default
  workspace); a tenant always has exactly one default workspace, which also
  holds group conversation files.
- `Files` and `FileDerivedArtifacts`: create (direct upload grant), verify
  (size, type, signature, SHA-256), read, delete with retried cleanup; blob
  index tags where the store supports them.
- New uploads of chat attachments, group attachments, knowledge files and
  pack sources use `Files` and the target path.
- Derived artifacts: per-sheet CSV for `.xlsx`, UTF-8 text for text and
  Markdown.
- Provider staging reuses a file staged earlier with the same content hash in
  the tenant.
- "Add to knowledge" for a chat attachment: permission-checked, no byte
  copy, the existing ingestion pipeline indexes it.
- API, SDK and web for the above: the agent editor's workspace, the
  attachment action, and file facts where they help.

### Out of scope

- Moving or rewriting existing blobs and rows (they keep their `BlobName`).
- Removing the purpose tables' duplicated blob columns (the contract step):
  Phase 7, after every reader uses `Files`.
- Workspace roles deciding agent access: agent permissions and agent members
  stay as they are; the workspace is the storage and grouping boundary here.
- PDF text extraction and thumbnails (no extractor in the platform yet).

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P6-D1 | **Default workspace**: `Workspaces.IsDefault` with a filtered unique index per tenant. The migration marks the existing "Default" workspace (or creates one for tenants without it); `IWorkspaceService.GetOrCreateDefaultAsync` creates it for new tenants on first use. | Agreed (delegated) |
| P6-D2 | **Agents belong to a workspace** (`WorkspaceId`, required, composite tenant FK), backfilled to the default workspace. A new agent goes to the chosen workspace (the caller needs Editor there) or to the default workspace; moving an agent needs Editor on the target. Group conversations span agents of different workspaces, so their attachments are stored under the tenant's default workspace. Access rules for agents and groups are unchanged in this phase. | Agreed (delegated; enforcement deferred) |
| P6-D3 | **Expand, not contract**: purpose tables gain a nullable `FileId`; new rows set it and copy the blob facts they already need, so existing readers keep working. Old rows have no `FileId` and keep their paths. Removing the duplicated columns is a later contract step. | Agreed |
| P6-D4 | **Paths and facts**: original at `tenants/{tenantId}/workspaces/{workspaceId}/files/{fileId}/original`, derived at `.../derived/{kind}/{name}`; segments from `BlobPathSegments`. No names, users, sessions or hashes in paths. `ContentSha256` is computed server-side at verify (direct uploads) or upload (API uploads). | Agreed (from data-and-files.md) |
| P6-D5 | **Derived artifacts** are produced at verify, bounded by the existing reader limits, and never fail the upload: a failure is recorded on the artifact. | Agreed |
| P6-D6 | **Staging reuse**: a staged provider file is cached on the `Files` row; another file in the same tenant with the same `ContentSha256` and content type reuses it. Deleting the last file that references a provider file deletes the provider file. | Agreed (delegated) |
| P6-D7 | **Promotion** ("Add to knowledge") needs the same permission and agent access as uploading knowledge, a verified attachment of the caller's own thread for that agent, and an allowed knowledge type. It creates an `AgentKnowledgeFile` pointing at the same file and starts the existing ingestion job. The same file is promoted at most once per agent. | Agreed |

## Workstreams and tasks

### P1 Workspaces for agents

- [x] **P1.1** Default workspace flag and service; `WorkspaceId` on agents;
  validation that the caller may use the workspace.
- [x] **P1.2** Migration with backfill (after a backup and peer
  coordination); tests.

### P2 Files

- [x] **P2.1** Entities `File`, `FileDerivedArtifact`, enums, configuration,
  repository; `FileId` on the purpose tables.
- [x] **P2.2** `FileService`: create with an upload grant, verify (size,
  type, signature, hash, derived artifacts, tags), read, delete with cleanup.
- [x] **P2.3** Tests.

### P3 Adoption

- [x] **P3.1** Chat and group attachments use `Files` for new uploads.
- [x] **P3.2** Knowledge uploads and pack sources use `Files`.
- [x] **P3.3** Staging reuse by content hash.
- [x] **P3.4** Promotion of a chat attachment to agent knowledge.
- [x] **P3.5** Tests (old rows still readable, new paths, reuse, promotion).

### P4 API, SDK and web

- [x] **P4.1** API: agent workspace in requests and responses, promotion
  route, file facts on attachment responses; HTTP tests.
- [x] **P4.2** SDK and web: workspace in the agent editor, "Add to
  knowledge" on chat attachments; locales; tests.

### P5 Quality and handoff

- [x] **P5.1** Full regression.
- [x] **P5.2** Live E2E: a new chat upload lands at the target path with a
  hash and derived tables; an old attachment still downloads; the same file
  in a second thread reuses the staged provider file; a chat attachment is
  promoted to knowledge (ingestion publishing is pointed away from the shared
  Service Bus); a pack source upload uses the target path; an agent is created
  in a chosen workspace; clean up.
- [x] **P5.3** Docs, Phase 7 list, final summary.

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-11 | P1.1–P1.2 | `Workspaces.IsDefault` with `IX_Workspaces_OneDefaultPerTenant`; `IWorkspaceRepository.GetOrCreateDefaultIdAsync` (race-safe through the unique index); `IWorkspaceAccessService.ResolvePlacementAsync`; `Agents.WorkspaceId` (composite tenant FK, index) set on create (chosen workspace needs Editor, otherwise the default) and on move; responses carry `workspaceId`. Migration `20261111064729_AddFilesAndAgentWorkspaces` with backfill SQL (marks the Phase 3 "Default" workspace, creates one for tenants without it, assigns agents before the FK) applied to the local and verification databases after a backup (`db-backups/pre-files-20261111134714.dump`): 1 tenant, 1 default workspace, 31 agents assigned; model in sync; peers told. `AgentWorkspaceTests` 2 pass |
| 2026-11-11 | P2.1–P2.3 | `Files` and `FileDerivedArtifacts` (purpose, status, server SHA-256, container, blob name, ETag; artifacts per kind and name), `FileId` (nullable, tenant FK) on chat and group attachments, knowledge files and pack sources. `FileService`: pending create, complete (hash, ETag, one CSV per sheet for `.xlsx` at `derived/table/{slug}.csv`, failures recorded on the artifact), server-side store, adoption of a pre-Files blob, reference-checked release that deletes originals and derived blobs only when no live record uses the file. Paths `tenants/{t}/workspaces/{w}/files/{id}/original` from `BlobPathSegments` |
| 2026-11-11 | P4.1–P4.2 | API: agent `workspaceId` in create, update and responses; workspaces report `isDefault`; the promotion route. SDK: agent request and response `workspaceId`, workspace `isDefault`, `knowledgeFiles.promoteChatAttachment` (tests: route, id validation, request schema); AppKit 84/84. Web: Workspace field in the agent editor (only workspaces the user can edit, default when none is chosen, a hidden current workspace is kept); "Add to knowledge" for PDF, TXT, Markdown and DOCX attachments on the user's own messages when the user has `CAN_MANAGE_AGENT_KNOWLEDGE` (own component, so the chat page test stubs it); 11 strings in 5 locales; lint and typecheck pass; web tests 466/470 (4 pre-existing) |
| 2026-11-11 | P5.1 | Backend 1398 pass, 5 pre-existing failures, 4 skipped (PostgreSQL tests enabled); platform 98/98; AppKit 84/84; web 466/470. `dotnet format whitespace` clean on the files written here; `AgentGroupAttachmentService.cs` and `AgentGroupAttachmentConfiguration.cs` keep pre-existing one-line initializer findings on lines this phase did not change. Live regressions with the new upload paths: Phase 4 objects 34/34, Phase 5 actions 29/29, Phase 2 file analysis 12/12 (a first run timed out once waiting 240 s for a model reply; the rerun passed) |
| 2026-11-11 | P5.2 | Live E2E with the test account (`e2e/files-p6-live.mjs`), 19/19 with the API's `ServiceBus__ConnectionString` pointed at an unreachable local endpoint: a new agent starts in the default workspace and is saved in a chosen workspace from the editor; a Markdown file and a workbook uploaded in chat are `Files` records at `tenants/{t}/workspaces/{default}/files/{id}/original` with the fixture's SHA-256; the workbook has Lines, Offices and Projects derived tables; it was staged for analysis, and the same workbook in a new thread reused the staged provider file; only the Markdown file offers "Add to knowledge"; promotion stored a knowledge entry on the same file and blob, copied nothing, and reported the queue failure (nothing reached Service Bus); a pre-Phase 6 attachment still downloads; a pack source upload is a `Files` record in the pack's workspace; deleting both threads released every file. The first run found a test error (the second message stayed in the first thread), fixed by opening a fresh chat. Clean-up removes the never-queued knowledge entry, deletes the threads, sources and archives the pack, workspace and agent |
| 2026-11-11 | P5.3 | `phase-6-plan.md`, `data-and-files.md`, `current-state.md`, roadmap (Phase 6 done, pending verification, Phase 7 additions), `AGENTS.md`, AppKit and web `docs/lumora-ontology.md` |
| 2026-11-11 | P3.1–P3.5 | Chat attachments create a pending file at the agent's workspace path and complete it at verify; group attachments use the tenant's default workspace; knowledge uploads and pack sources store through `FileService` (a pack source re-upload releases the previous file); agent deletion releases its files; cleanup releases files and keeps a provider file that another live attachment still uses. Staging reuses a provider file staged for the same agent and bytes. `PromoteChatAttachmentAsync` (`POST /api/agents/{agentId}/knowledge-files/from-chat-attachments/{attachmentId}`, `Agent.ManageKnowledge` plus agent access) checks ownership, a verified attachment and an allowed knowledge type, adopts pre-Files blobs, refuses a second promotion, and queues ingestion through the existing job. `FilesTests` 7 pass (paths and CSV, chat upload with hash and three derived sheets then release, legacy path for agents without a workspace, reuse across threads and shared provider file kept, promotion without copy that outlives the chat, type/owner checks and legacy adoption, knowledge upload with server hash and size check); HTTP test for the promotion route; existing group, ontology and chat tests updated for the new paths; backend 1393 pass, 5 pre-existing failures |

## Final summary

Phase 6 is complete as the expand step of the files migration. Every new
upload (chat and group attachments, agent knowledge, pack sources) is one
`Files` record at a path made only of identifiers inside its workspace, with a
server-computed hash and, for workbooks, a CSV per sheet beside it. The
records that use a file point at it, so a chat attachment can become agent
knowledge without copying bytes, a staged provider file is reused for the same
bytes in another thread, and blobs are deleted only when nothing uses them
any more. Agents now belong to a workspace, chosen in the agent editor, and
each tenant has one default workspace. Files uploaded before this phase keep
their paths and stay readable.

Not covered here (see the roadmap's Phase 7 and pending verification): the
contract step that removes the purpose tables' copies of blob facts, blob
index tags, text extraction and previews, workspace roles for agent access,
a delete action for knowledge entries, and a promoted file indexed end to end
through Service Bus.
