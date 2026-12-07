# Phase 8 plan: Security policies, interfaces, automations, evaluation and connectors

Working tracker for the roadmap's [Later](roadmap.md#later) list, started
automatically after Phase 7 (standing instruction). Check a box only after the
work is implemented **and** its validation passed; record evidence in the
[evidence log](#evidence-log). An item that cannot be done here moves to the
roadmap's Later list with its reason; nothing is dropped silently.

## Resume here

- Updated: 2026-11-12
- Status: **done (2026-11-13)**. Every task is checked; what Phase 8 did not
  cover is listed under [Moved to Later](#moved-to-later).
- Next: the roadmap's Later list.
- Blockers: none.

## Goal

Agents and people see only the objects and properties they may see, writes
and background work run with a verified principal, packs share shapes through
interfaces, rules can call functions, work runs on schedules and events with
governed side effects, agent quality is measured with evaluation suites, and
external systems are reached through registered connectors.

### In scope

The roadmap's Later list: interfaces, object security policies, automations
(scheduled and event-driven, with action side effects), evaluation suites,
external connectors; and what Phase 7 moved there (function-backed rules,
many-to-many edits, group trace details, proposals and file analysis in
groups, text extraction and previews, retention decisions).

### Out of scope

- New Azure resources, deployment and package publication.
- Realtime voice functions (voice is deferred product-wide).
- Changes to the permission model's role seeds without the owning session
  (Phase 7 found that agent management endpoints require tenant `Agent.*`
  permissions; P8-D? records the decision when it is made).

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P8-D1 | **Order**: security first (object security policies and the delegated principal), because automations and connectors run without a user in the request and must not widen access; then interfaces and function-backed rules (language and engine); then automations; then evaluation suites; then connectors; then the Phase 7 leftovers. | Agreed (2026-11-13) |
| P8-D2 | **Object security policies** are part of the pack definition: per object type, a row filter over properties (for example `owner == currentUser.id` or `office in currentUser.groups`) and a list of restricted properties visible only to named workspace roles. They apply to every read path (object browser, `objects.query`, action parameter lookup, citations) and are evaluated in SQL where the filter allows it. | Agreed (2026-11-13) |
| P8-D3 | **Delegated principal**: background work (automations, group runs, connector syncs) carries the initiating user's id and the permissions verified at submission; before each step the runtime re-reads the user's tenant membership, workspace role and object policies, and stops the run when access is gone. | Agreed (2026-11-13) |
| P8-D4 | **Interfaces** are definitions in the pack (shared properties and link constraints); object types declare which interfaces they implement; `objects.query` and action parameters can target an interface and read every implementing type. No backing source. | Agreed (2026-11-13) |
| P8-D5 | **Automations** are pack definitions with a trigger (schedule in UTC cron, or an object or action event) and an effect (run an action type, notify, or call a webhook). They run in a hosted worker in the API (as P7-D5), with a run log like the action log; webhooks go only to hosts on a tenant allow-list, signed, with retries. | Agreed (2026-11-13) |
| P8-D6 | **Evaluation suites** are stored per agent: cases (question, files or objects, expected functions, grading rubric); a run executes every case against chosen models and policy versions and records graded results; traces can be promoted to cases after removing personal data. | Agreed (2026-11-13) |
| P8-D7 | **Connectors** start read-only: a registered REST connector (base URL on the tenant allow-list, credential reference in Key Vault configuration, never in the pack) backs `External` object types through a sync into `OntologyObjects`; writes to external systems go through action side effects (P8-D5). | Agreed (2026-11-13) |

## Tasks

### P1 Object security policies and the delegated principal

- [x] **P1.1** Policy definitions in the Ontology Language (row filter,
  restricted properties), validation, import/export.
- [x] **P1.2** Engine: policies applied to every read path, in SQL where
  possible; restricted properties removed from results and citations.
- [x] **P1.3** Delegated principal for background work (group runs first).
- [x] **P1.4** Tests (policy evaluation, SQL pushdown, every read path) and a
  live E2E with two users.

### P2 Interfaces and function-backed rules

- [x] **P2.1** Interface definitions and `implements` on object types.
- [x] **P2.2** Queries and action parameters over an interface.
- [x] **P2.3** Function-backed rules (`CallFunction`) with registered .NET
  functions; edits of many-to-many links through the join type.
- [x] **P2.4** Tests and a live E2E.

### P3 Automations

- [x] **P3.1** Automation definitions (trigger, effect), validation, UI.
- [x] **P3.2** Worker: schedules and events, run log, retries, delegated
  principal.
- [x] **P3.3** Effects: run an action type, notify, signed webhooks to
  allow-listed hosts.
- [x] **P3.4** Tests and a live E2E (schedule and event).

### P4 Evaluation suites

- [x] **P4.1** Suites and cases per agent; promote a trace to a case.
- [x] **P4.2** Runs over models and policy versions; graded results.
- [x] **P4.3** UI and a live run.

### P5 Connectors

- [x] **P5.1** Connector registration (REST, allow-listed host, credential
  reference).
- [x] **P5.2** `External` object types synced into objects; sync status.
- [x] **P5.3** Tests and a live E2E against a local mock service.

### P6 Phase 7 leftovers

- [x] **P6.1** Group conversations: trace step details, `actions.propose`
  with a confirmation card, `files.analyze` over group files.
- [x] **P6.2** PDF and DOCX text extraction and previews as derived artifacts.
- [x] **P6.3** Retention decisions (files of archived agents; a workspace for
  group conversations).
- [x] **P6.4** Full regression, docs, roadmap, summary.

## Moved to Later

| Item | Reason |
| --- | --- |
| `files.analyze` in group conversations | Group attachments are not staged with the provider; staging needs its own lifecycle (reuse, cleanup) like chat attachments. Proposals and step details in groups are done (P6.1). |
| Connectors that write, OAuth or paging | Phase 8 connectors are read-only GET + JSON with a header credential from configuration (P8-D7); writes go out through webhook automations. |
| OCR, thumbnails and page images | Text extraction covers text PDFs and Word documents (P6.2); scanned pages and CID fonts report no text. |
| Rule functions beyond `objects.increment` and `objects.copy` | The registry is in code (`OntologyRuleFunctions`); new functions are added there with tests. |
| Automation failures notifying owners, and webhook secret rotation | Failures are in the run log; a webhook is deleted and created again to change its secret. |
| Evaluation runs on a schedule, and comparisons across runs in the UI | Runs start by hand; results are listed per run. |
| P6.3 retention | Decided, not built: files of archived agents are kept while the agent is archived (archiving is reversible) and released when it is deleted; group conversation files stay in the tenant's default workspace. A purge after a retention period needs a product decision on the period. |

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-13 | P2.1–P2.4 | Interfaces (`InterfaceDefinition`, `ObjectTypeDefinition.Implements`; validation of every implementing type's properties, name clash with types), interface queries in `OntologyObjectService.QueryInterfaceAsync` (each type with its own policy, rows tagged with `objectType`, interface properties only, no pages or traversal), interface action parameters (lookup in every implementer, ambiguous keys refused) and `ModifyObject` on an interface; agents see interfaces in the runtime context. `CallFunction` rules through `OntologyRuleFunctions` (`objects.increment`, `objects.copy`; computed from the stored object, not the caller's restricted view); many-to-many `AddLink`/`RemoveLink` create and delete Native join objects (duplicate pair refused). Action results are masked with the caller's policy like the log. Tests: `Phase8Tests` interface, function-rule and many-to-many cases; live `phase8-live` steps 4. |
| 2026-11-13 | P3.1–P3.4 | `AutomationDefinition` (Schedule cron / ObjectChanged with conditions / ActionApplied → RunAction / Notify / Webhook), validation (cron at most every 5 minutes, RunAction only for confirmation `None`, no `$object` on schedules, no caller values in conditions). Applied actions write `OntologyAutomationRuns` in the same transaction (outbox; chain depth 3). `OntologyAutomationService` + `OntologyAutomationWorker`: schedules add one run per due time (unique index), runs claimed with a lease, principal (the version's publisher, or the Owner for Run now) re-checked before each run, webhooks signed `t=…,v1=HMAC-SHA256`, retried with backoff (5 attempts), outbound host allow-list checked on every call, no redirects. Tenant integrations (`OntologyIntegrationService`, settings permissions): hosts, webhooks (secret protected with Data Protection, shown once), connectors. Web: Automations tab, Integrations dialog. Tests: `Phase8Tests` automation, schedule, webhook-retry and cron cases; live `phase8-live` steps 1 and 5 (signature verified by the mock receiver, notification to the owner, Run now). |
| 2026-11-13 | P4.1–P4.3 | `AgentEvaluationService` + worker: suites, cases (expected functions, phrases, rubric), promotion of one's own chat run with emails, phone numbers and links removed, runs over up to 4 models with deterministic checks and a rubric grader (score 0–1, pass 0.7, answer passed as data), results per case and model. Web: Evaluations dialog in the agent catalog. Tests: `An_evaluation_run_answers_every_case_and_grades_it`, redaction; live: a real gpt-4.1 run answered with `objects.query`, graded 1.0, shown in the dialog. |
| 2026-11-13 | P5.1–P5.3 | `External` bindings (`source` = connector, `path`, `recordsField`); `OntologyConnectorSyncService` + worker: GET with the configured credential header, records flattened (`a.b`) and mapped through the file indexer, all objects of the type replaced in one transaction; queued after publish, hourly and on Sync now (Editor). Reads of External types use the object store. Tests: connector sync with credential, skipped record, refused host; live: local mock connector, Sync now in the Data tab, objects in the browser. |
| 2026-11-13 | P6.1–P6.4 | Groups: `actions.propose` for members (proposal card on the group message, confirmed live), step details through `GET agent-groups/{id}/conversations/{c}/agent-runs/{runId}`. `DocumentTextReader` (platform) for `.docx` and text PDFs → `Text` artifact; chat text preview route and dialog; `.docx` accepted as a chat attachment (read through file analysis). Retention decided (see Moved to Later). One migration `Phase8AutomationsEvaluationsConnectors` (9 new tables; backup `pre-phase8-20261113110001.dump`; workspace-71 and workspace-83 notified and agreed). Final pass: backend 1483 passed (4 known `PublicTenantSignupTests`, Later), platform 110/110, app kit 89/89, web 474/478 (4 known learnerPages), typecheck and lint clean. Live regression `run-regression-p8.sh`: 21 scripts; 18 passed first time, the 3 file-staging scripts failed on a Foundry upload outage (HTTP 503 and no response in the log) and passed on rerun (12/12, 15/15, 18/18); `policies-p8-live` 18/18, `phase8-live` 22/22. Bugs found and fixed in the pass: action "not found" message lost the type's display name; the pack page did not open the Automations tab from a link; chat test mocks lacked the new export. Docs: ontology-language (interfaces, rules, External, automations), agent-runtime (groups, evaluations), data-and-files, current-state, security, AGENTS.md, roadmap, app kit/web/platform pages. |
| 2026-11-13 | P1.4 | Live (`e2e/policies-p8-live.mjs`, test account as Owner plus a temporary Viewer, API restarted on the new build, no migration): version 1 with sources (offices TK1, OS1, CB1), then version 2 publishes the policy through the definition API and returns it as authored. Viewer through the API: 4 of 7 projects, all TK1, no contract value; a hidden project is 404; sorting, summing and filtering by the value are 403; a count covers 4; the sources page omits the project total (the Owner's shows 7). Object browser: the Owner's table shows "Contract value (JPY m)", the Viewer's does not and lists 4 rows; sort options leave it out. Agent (`objects.query`, private agent in the workspace, used by the Viewer through the workspace role): the function output holds only TK1 projects and no value, and the answer names no hidden project. Action log: the Owner submits a draft project outside TK1; the Owner's log shows the edit, the Viewer's does not. Promoted to Editor, the same session immediately sees the value and still only TK1 rows. No page errors; 18/18. Cleanup: workspace, pack and agent archived, sources and objects removed, the Viewer deactivated (verified in the database). Unit and integration tests are listed under P1.1 to P1.3. |
| 2026-11-13 | P1.3 | `IDelegatedPrincipalService.CanContinueAsync`: re-reads the starter's tenant membership (`ITenantMembershipService`), permissions (`IUserAccessService`, the same source as the login token) and agent access (`IAgentAccessService.AuthorizeWithPermissionsAsync`, the existing policy with those permissions instead of the token's) from the database. `AgentRunLoopRequest.CanContinue` is checked before every model call after the first and before every function call; false ends the run `Failed` with `AccessRevoked`. Group runs check before each member's turn and pass the guard into traced member turns; the run fails with `AccessRevoked` and posts "The group stopped: the person who started it can no longer use {agent}." Object reads inside the run already re-read role and policies (P1.2). Tests: `A_group_run_stops_when_its_starter_can_no_longer_use_the_next_member`, `A_member_s_functions_stop_when_its_starter_leaves_the_tenant_during_the_turn` (three checks, no search performed, trace `Failed/AccessRevoked`); backend 1466 passed (4 known signup failures). Direct chat needs no guard: it runs inside the person's own request. Automations and connector syncs (P3, P5) use the same service. |
| 2026-11-13 | P1.2 | `OntologyObjectService.QueryInScopeAsync` resolves the caller once per request when the version has policies (`IOntologyCallerResolver`: workspace role and account email read fresh from the database, never from the token, so roles changed mid-session and background work use current values) and adds `RowFilters` to the query, so the store applies them in SQL like any filter, System sources through the evaluator, aggregates over visible rows only. Every reader goes through it: object browser and single-object reads (a hidden row is NotFound), `objects.query` and its citations, link traversal (targets filtered; a link whose foreign key is restricted for the caller is refused), many-to-many joins, action parameter lookups. Restricted properties are removed from rows; filtering, sorting, aggregating, grouping or requesting them returns 403 `PropertyRestricted` (each would reveal values). The sources page omits the total of a type whose rows the caller cannot all see. Action log: `OntologySnapshotMask` applies the latest published policy to edit snapshots: restricted properties removed; an edit is shown only when the caller can see the object now (one policy-filtered key query per type) or a full snapshot (create, delete) satisfies the conditions; a snapshot missing a property a condition reads never counts as visible. Web: `visibleDefinitions` hides restricted properties from the object browser's columns, sort, filters and details for the caller's role (`pack.access.role`). Tests: `Object_security_policies_filter_rows_and_hide_properties_on_every_read_path` (caller email, exempt Owner, non-exempt Editor, aggregates, single reads, links, five refused uses of a hidden property, source counts), `The_action_log_shows_each_caller_only_the_edits_and_properties_its_policy_allows`; web `ontologyObjects` 9/9; backend 1464 passed (4 known signup failures, Later). Not covered (recorded): action results and proposal parameters are shown to the person who ran or requested the action (they supplied the values); the agent runtime context lists every property of a type (schema, not data) and a restricted one is refused when used. |
| 2026-11-12 | P1.1 | `ObjectTypeDefinition.Security` (`ObjectSecurityDefinition`: `Rows` of `RowConditionDefinition` with the `objects.query` filter operators, `AllRowsRoles`, `RestrictedProperties` with `VisibleTo` workspace roles); caller values `$user.id` and `$user.email` (`OntologyCallerValues`). Stored in the object type body, so drafts, publish, import and export carry it with no migration. Engine helper `OntologyObjectSecurity`: `RowFilters` builds the caller's filters with the engine's own `BuildFilter` (so the SQL pushdown applies unchanged; roles in `AllRowsRoles` get none; a missing caller value matches nothing), `HiddenProperties` by role, `CheckRow` for publish. Validator: shape (unknown property, operator, unknown caller value, limits 10 and 20, roles, primary key and title cannot be restricted, a property restricted twice) and references (caller values only on text properties with Equals, NotEquals, In or Contains; literal values checked by `BuildFilter`). `OntologyValues.KindsOf` shared by the service and the validator. Tests: `An_object_security_policy_is_valid_and_survives_export_and_import` (round trip, content hash changes), `Invalid_object_security_policies_are_reported_with_their_path` (9 cases), `Policy_roles_must_be_workspace_roles` (strict import), `A_policy_becomes_filters_for_the_caller_and_hides_restricted_properties_by_role`; ontology suites 148 passed. SDK `ontologyObjectSecuritySchema` on object types (zod would otherwise drop it on load) with a round-trip test (app kit 89/89); the web editor's object type form spreads the loaded body, so a save keeps the policy; web typecheck clean. Docs: [ontology-language.md](ontology-language.md#object-security-policy), security-and-observability.md. |
