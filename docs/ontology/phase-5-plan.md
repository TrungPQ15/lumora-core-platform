# Phase 5 plan: Actions and writeback

Working tracker for roadmap Phase 5. Check a box only after the work is
implemented **and** its validation passed; record evidence in the
[evidence log](#evidence-log). Anything left unfixed or untested goes to the
roadmap's [Phase 7](roadmap.md#phase-7-hardening) list.

## Resume here

- Updated: 2026-11-11
- Current task: none; Phase 5 is complete.
- Next action: Phase 6 (unified files and data plane) after review. Deferred
  items are in the roadmap's Phase 7.
- Blockers: none.

## Goal

An action type is the only governed way to change ontology data. A person
runs "Submit estimate" on a draft project from the object panel; the change
commits once, is logged, survives re-indexing the source workbook, and can be
reverted. An agent with `actions.propose` proposes the same action in chat;
nothing changes until the user confirms the proposal card. An action that
needs an approver waits for a workspace owner. Users without the right role
cannot run or confirm actions, and every outcome is in the action log and the
run trace.

### In scope

- Action service: parameter validation, authorization, submission criteria,
  rules applied in one transaction with optimistic concurrency, action log,
  revert.
- Writeback: `Native` objects (create, modify, delete); an edits layer for
  `File` types with `writebackEnabled`; `System` writeback through a
  registered writer (threads first).
- Proposals and confirmation: `UserConfirms` in chat, `ApproverConfirms`
  approved by a workspace owner; expiry.
- `actions.propose` function, `action.proposed` stream event, proposal cards
  in chat that history restores.
- API, SDK, and web: action forms on objects, pack Actions tab (pending
  approvals, action log, revert), chat proposal cards.

### Out of scope

- Function-backed rules (`CallFunction`) and many-to-many links: refused at
  publish until they exist.
- Side effects after commit (notifications, webhooks): Phase 7.
- Per-agent allow-lists of action types (all action types of the scoped pack
  version are available when `actions.propose` is selected): Phase 7.

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P5-D1 | **Edits on `File` types**: a `File` type with `writebackEnabled` accepts `ModifyObject` (and link edits that set its foreign key) on non-key properties. The edit is applied to the object row and stored in `OntologyObjectEdits` (a property patch per object). Re-indexing re-applies the patches, so the source file stays the base and user edits win. An edit whose object disappeared from the file is kept and reported as orphaned. `CreateObject` and `DeleteObject` on `File` types are refused at publish: rows belong in the file. This replaces "read-only" for `File` in `ontology-language.md`. | Agreed (delegated; reversible) |
| P5-D2 | **`Native` types** are fully writable in the object store. A created object's key comes from its mapped primary-key value, or a new identifier when none is mapped. | Agreed |
| P5-D3 | **`System` writeback** calls the owning application service through `IOntologySystemWriter`. Phase 5 ships `threads` (rename the caller's own thread). A rule on any other `System` type is refused at publish. | Agreed (delegated) |
| P5-D4 | **Links** `AddLink`/`RemoveLink` on one-to-one and one-to-many links set or clear the foreign key property on the target side, which is one object edit. | Agreed |
| P5-D5 | **Who may act**: running an action with `None` or `UserConfirms` needs Editor on the pack's workspace. An `ApproverConfirms` action may be requested by a Viewer and is applied when a workspace Owner approves; the approver must not be the requester. Outsiders get NotFound. | Agreed (delegated) |
| P5-D6 | **Agents only propose.** `actions.propose` is opt-in (not a default function and not granted to existing agents). Every agent proposal waits for a person: the invoking user confirms `None`/`UserConfirms` proposals in chat (needs Editor), an Owner approves `ApproverConfirms`. Proposals pin the pack version and expire after 24 hours. The tool result says the change is pending, and later replies get the thread's recent proposal outcomes. | Agreed |
| P5-D7 | **One transaction**: validate parameters (types, required, allowed values, referenced objects exist and are visible), evaluate submission criteria on parameters or on a referenced object's property (`project.status`), apply every rule, write the log entry. Objects carry a `Version` concurrency token; a concurrent change fails the action as a conflict and nothing is applied. | Agreed |
| P5-D8 | **Action log** `OntologyActionLog` is append-only: action type and version, requester, approver, agent and run, proposal, sanitized parameters, each affected object with before and after values, outcome, correlation ID. **Revert** (for `revertible` types) restores the before values only if every object still has the version the action left; it writes its own entry and the original stays. Business audit entries are written for apply, approve, reject and revert. | Agreed |

## Workstreams and tasks

### P1 Domain and persistence

- [x] **P1.1** Entities: `OntologyActionProposal`, `OntologyActionLogEntry`,
  `OntologyObjectEdit`; `Version` on `OntologyObject`; enums; configurations
  with `OntologyTableNames`; repositories.
- [x] **P1.2** Migration after coordination with peer sessions; back up the
  local database first.

### P2 Language

- [x] **P2.1** Validation: rule kinds against the backing source (P5-D1 to
  D4), primary keys are not editable, criteria on `parameter.property`,
  `CallFunction` and many-to-many refused, `System` types need a writer.
- [x] **P2.2** Example pack: `estimateProject` writeback enabled,
  `submitEstimate` with a "draft only" criterion and revert, `markWon`
  (`ApproverConfirms`), a `Native` type `estimateNote` with a link and
  `addNote`; specification documents.

### P3 Engine

- [x] **P3.1** Action service: validate, authorize, criteria, apply rules,
  log, conflicts.
- [x] **P3.2** Writeback: `Native` create, modify, delete; `File` edits layer
  re-applied by the indexer; `threads` writer.
- [x] **P3.3** Proposals: create, confirm, approve, reject, expire, list.
- [x] **P3.4** Revert.
- [x] **P3.5** Tests (service, PostgreSQL concurrency).

### P4 Runtime

- [x] **P4.1** `actions.propose` function; `action.proposed` stream event;
  run summaries carry proposals with their current status; reply context
  lists recent proposal outcomes.
- [x] **P4.2** Tests.

### P5 API

- [x] **P5.1** Routes: runnable actions per pack and object type, apply,
  proposals (list, confirm, reject), action log, revert.
- [x] **P5.2** HTTP tests.

### P6 AppKit and web

- [x] **P6.1** SDK: action schemas and methods, stream event, run summary
  proposals.
- [x] **P6.2** AppKit UI: action proposal card.
- [x] **P6.3** Web: action forms in the object panel, pack Actions tab
  (pending approvals, log, revert), proposal cards in chat; locales.
- [x] **P6.4** Tests.

### P7 Quality and handoff

- [x] **P7.1** Full regression.
- [x] **P7.2** Live E2E: run an action from the object panel and revert it;
  the edit survives re-indexing; an agent proposes an action and the user
  confirms it in chat; a viewer requests an approval action and the owner
  approves it; a viewer cannot run an Editor action; clean up.
- [x] **P7.3** Docs, Phase 7 list, final summary.

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-11 | P1.1–P1.2 | Entities `OntologyActionProposal`, `OntologyActionLogEntry`, `OntologyObjectEdit`; `OntologyObject.Version` as a concurrency token; enums `OntologyActionProposalStatus`, `OntologyActionLogKind`; configurations with `OntologyTableNames` and tenant composite keys (pack, version); a filtered unique index makes a log entry revertible once. `IOntologyActionRepository` with tracked object access and `TrySaveChangesAsync` (concurrency or unique violation returns false). Migration `20261111033734_AddOntologyActions` (three tables, one column, indexes only) applied to the local and verification databases after a backup (`db-backups/pre-ontology-actions-20261111084548.dump`); peers told; `has-pending-model-changes` clean. PostgreSQL showed version 7 ids made in the same millisecond are not ordered, so the log and proposals order and page by `(CreatedAt, Id)` |
| 2026-11-11 | P2.1–P2.2 | Rules gain `object`, `from`, `to` (`"$parameter"`) and the built-ins `$today`/`$now`; criteria accept `parameter.property`. Publish validation refuses rules that cannot run: no `writebackEnabled` or binding, key changes, create or delete on `File` types, `System` edits without a writer (`threads` title only), `External`, many-to-many links, `CallFunction`; literals are checked against types and value types. 21 new validation cases. Example pack: `estimateProject` writeback, `submitEstimate` (draft only, revertible), `markWon` (`ApproverConfirms`), `Native` `estimateNote` with `projectNotes` and `addNote`; still valid. `ontology-language.md` updated |
| 2026-11-11 | P3.1–P3.5 | `OntologyActionPlanner` (parameters, criteria, rule plans) and `OntologyActionService` (list, apply, propose, confirm, reject, expire, revert, log), `OntologySourceService` re-applies edit patches after indexing and reports orphaned edits, `ThreadsSystemWriter` through `IAgentChatSessionService.UpdateAsync`. Audit entries for applied, requested, approved, rejected, reverted. `OntologyActionTests` 11 pass (apply with before/after, criteria and parameter errors, viewer and outsider refused, edits survive re-index and revert restores the file value, orphaned edit kept and restored, revert refused after a later change, approval by an owner who is not the requester, native note created, linked and reverted, agent proposal confirm and expiry, viewer cannot confirm and a stale proposal fails with the reason, threads writer); PostgreSQL: concurrent edits commit once, log pages, single revert |
| 2026-11-11 | P4.1–P4.2 | `actions.propose` (opt-in, not a default), proposal collector on the function context, `action.proposed` stream event after the tool step, proposals on history messages with their current status, recent outcomes in the next reply's context, pack summary lists action parameters, approval and criteria. SSE payloads serialize enums as names. Runtime test: proposal streamed, nothing changed, confirmed, history shows Applied, next turn sees the outcome |
| 2026-11-11 | P6.1–P6.4 | SDK: action schemas and enums, `ontology.listActionTypes/applyAction/listProposals/getProposal/confirmProposal/rejectProposal/listActionLog/revertAction`, rule `object`/`from`/`to`, the `action_proposed` stream event (an unreadable one is skipped, not fatal), history `actionProposals`, function names `objects.query` and `actions.propose`. AppKit UI `ActionProposalCard` (localizable, outline status badge with a dot, confirm/approve, reject/withdraw). AppKit 82/82, typecheck and build pass. Web: RTK endpoints with object, proposal and log tags; action form dialog (parameter kinds, the panel's object fixed, required and number checks, approval wording); Actions section in the object panel; pack Actions tab (pending approvals with requester names, action log as a responsive list with before → after values and revert with confirmation); chat proposal cards live and from history, with failure refresh; `actions.propose` labelled and opt-in in the agent editor; 65 strings in 5 locales. `tests/ontologyActions.test.mjs` 5 pass; the chat page test stub learned the new component; web lint and typecheck pass; tests 466/470 (4 pre-existing) |
| 2026-11-11 | P7.1 | Backend 1388 pass, 5 pre-existing failures, 4 skipped (PostgreSQL tests enabled); platform 98/98; AppKit 82/82; web 466/470. `dotnet format whitespace` clean on every file changed here except `TaskManagerApiExtensions.cs`, which already had whitespace findings (roadmap Phase 7). Phase 4 live E2E rerun 34/34 with the new object panel |
| 2026-11-11 | P7.2 | Live browser E2E with the test account (`e2e/actions-live.mjs`), 29/29 twice: the object panel lists the owner's actions; the form fixes the object; axe clean in the form, on the Actions tab and on the chat card; "Submit estimate" on P-301 applies and the panel shows Submitted and today's date; criteria refuse P-101; required parameters are checked; "Add note" creates a native note shown under the project's notes link; the edit survives re-uploading the workbook; the log shows `status: Draft → Submitted`; revert restores Draft and the log keeps both entries; no overflow at 375px; a new tenant member added as Viewer sees only "Mark estimate as won", gets 403 from the API for `submitEstimate`, requests the approval (nothing changes), the owner sees "Requested by E2E Viewer" and approves, P-104 becomes Won and the log names the approver; an agent with `actions.propose` proposes "Submit estimate: P-301" in chat (run steps `objects.query, actions.propose`), nothing changes until Confirm, then it applies; after a reload history shows the card as Applied without buttons. Clean-up archives the agent, pack and workspace, deletes source files and deactivates the viewer. The runs found and fixed: the action log table was cramped at 375px (now a list), and test timing around refetches |
| 2026-11-11 | P7.3 | `phase-5-plan.md`, roadmap (Phase 5 done, pending verification, Phase 7 additions), `current-state.md`, `ontology-engine.md`, `security-and-observability.md`, `AGENTS.md`, AppKit and web `docs/lumora-ontology.md` |
| 2026-11-11 | P5.1–P5.2 | `OntologyActionsController` (`/api/ontology/packs/{packId}/actions`, `actions/{actionType}/apply`, `action-proposals`, `action-log`, `action-log/{entryId}/revert`) and `OntologyActionProposalsController` (`/api/ontology/action-proposals/{id}`, `confirm`, `reject`) with `ApiRoutes` constants and `Ontology.View`. HTTP tests (body binding, string enums, 403/409 mapping) and an SSE test for `action.proposed`. Backend 1381 pass, 5 pre-existing failures |

## Final summary

Phase 5 is complete. Action types are now the governed way to change ontology
data. People run them from an object's panel; each run is validated against
the pack version (parameter types, value types, submission criteria),
authorized by workspace role, applied in one transaction with optimistic
concurrency, and written to an append-only action log with the values before
and after. Revertible actions can be undone while nothing changed since.
Edits to rows that come from a workbook are kept as a patch that survives
re-indexing; `Native` types such as notes are created, changed and deleted in
the object store; the `threads` system source is renamed through its owning
service. Actions that need an approver wait for a workspace owner who is not
the requester. Agents with the opt-in `actions.propose` function only
propose: the proposal appears as a card in chat, nothing changes until the
user confirms, history shows the outcome, and later replies know it.

Not covered here (see the roadmap's Phase 7 and pending verification): side
effects after commit (notifications, webhooks), per-agent action allow-lists,
function-backed rules and many-to-many link edits, System writers other than
thread titles, approvals of System-type edits, and a live run of the
`threads` writer.
