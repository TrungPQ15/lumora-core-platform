# Phase 9 plan: Integration depth and operations

Working tracker for the Later items Phase 8 left that can be built and tested
locally. Check a box only after the work is implemented **and** validated;
record evidence in the [evidence log](#evidence-log). Items that cannot be done
here stay in the roadmap's Later list with their reason.

## Resume here

- Updated: 2026-11-13
- Status: **done (2026-11-13)**. Remaining items are in the roadmap's Later
  list (user decisions, or Azure/SDK/library work).
- Blockers: none.

## Goal

Group members analyze the group's files; connectors read paged APIs and
authenticate with OAuth client credentials; automation failures reach the
owners and webhook secrets can be rotated; rule functions cover more edits;
evaluations run on a schedule and runs can be compared; the retention decision
for archived agents' files becomes a configurable purge.

### Out of scope (stay in Later, with reason)

- Public signup verification sending and the agent-management permission model:
  product decisions for the user.
- OCR, thumbnails, storage lifecycle rules, citation page numbers, realtime
  voice functions, code interpreter `failed` items: need Azure resources, new
  libraries or provider/SDK support.
- Connector writes: writes go out through webhook automations (P8-D7).

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P9-D1 | **Group file analysis**: a member with `files.analyze` gets the group conversation's files staged with the provider the same way chat attachments are (content-hash reuse within the agent, cleanup when the conversation or group is deleted); provider file ids live on the group attachment. | Agreed (delegated, 2026-11-13) |
| P9-D2 | **Connector paging and OAuth**: a binding may name a `nextField` (JSON path of the next URL or cursor) and `cursorParameter`; at most 100 pages per sync. A connector may use OAuth 2.0 client credentials (token URL on the allow-list, client id and secret as configuration keys); tokens are cached until expiry. | Agreed (delegated, 2026-11-13) |
| P9-D3 | **Automation operations**: a run that ends `Failed` notifies the workspace Owners once (in-app, System type); a webhook's signing secret can be rotated (new secret shown once, the old one stops at once). | Agreed (delegated, 2026-11-13) |
| P9-D4 | **Rule functions**: add `objects.multiply` (property, by) and `objects.stamp` (property set to now: Date or Timestamp). | Agreed (delegated, 2026-11-13) |
| P9-D5 | **Evaluation schedules and comparison**: a suite may have a UTC cron and model list; the worker starts runs for its last editor; the UI compares two runs case by case. | Agreed (delegated, 2026-11-13) |
| P9-D6 | **Retention**: `Retention:ArchivedAgentFileDays` (default 0 = off). When set, the files (chat attachments and knowledge) of agents archived longer than that are released by a worker; nothing else is deleted. | Agreed (delegated, 2026-11-13) |

## Tasks

- [x] **P1** Group file analysis (P9-D1): staging, `files.analyze` for members, cleanup.
- [x] **P2** Connector paging and OAuth client credentials (P9-D2), API, SDK, UI.
- [x] **P3** Automation failure notifications and webhook secret rotation (P9-D3), API, SDK, UI.
- [x] **P4** Rule functions `objects.multiply` and `objects.stamp` (P9-D4).
- [x] **P5** Evaluation schedules and run comparison (P9-D5), API, SDK, UI.
- [x] **P6** Retention purge for archived agents (P9-D6).
- [x] **P7** Tests, live E2E, full regression, docs, roadmap.

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-13 | P1 | `GroupFileStagingService` stages the conversation's attached files (newest 10) for members with `files.analyze` (now in `AgentGroupRunProcessor.GroupFunctions`); provider ids on `AgentGroupAttachments.ProviderFileId`; staged files go to the code interpreter and the instructions; group attachment cleanup deletes the provider copy first (a failure keeps the row pending). Test `Group_files_are_staged_once_for_file_analysis`; live: a member answered 9 from a group CSV through `files.analyze`, the file was staged once and removed when the group was deleted. |
| 2026-11-13 | P2 | Bindings `nextField`/`cursorParameter` (absolute next links must stay on the first page's host; at most 100 pages); connector credential header `OAuth2` with a configuration section (`TokenUrl`, `ClientId`, `ClientSecret`, `Scope`), token URL allow-listed, token cached until 60 s before expiry; `OutboundRequest.FormBody`. Test `Connectors_follow_cursor_pages_with_an_oauth_token_and_refuse_links_to_other_hosts`; live: local mock token endpoint + two pages → 3 objects, one token request. |
| 2026-11-13 | P3 | A run that ends `Failed` notifies the workspace Owners (`AutomationNotifyAsync`, System type); `POST ontology/integrations/webhooks/{id}/rotate` returns a new secret once. Web: rotate button, OAuth hint. Test `Webhook_secrets_rotate_and_failed_automations_notify_the_owners`; live: rotation in the dialog, owner notified of a failed run. |
| 2026-11-13 | P4 | `objects.multiply` and `objects.stamp` in `OntologyRuleFunctions` with type checks. Tests `Multiply_and_stamp_rules_*` (540 × 1.1 = 594; submittedOn = today). |
| 2026-11-13 | P5 | Suite schedule (`ScheduleCron`, `ScheduleModelIds`, `ScheduleUserId`, `LastScheduledFor`; `PUT …/schedule`), `ScheduleDueAsync` in the evaluation worker (latest due time only, runs for the person who set it); web schedule form and run comparison (score before/after and change per case and model). Test `Evaluation_schedules_start_one_run_per_due_time_for_the_person_who_set_them`; live: schedule saved with its next run, two runs compared in the dialog. |
| 2026-11-13 | P6 | `AgentFileRetentionService` + worker: with `Retention:ArchivedAgentFileDays` > 0, releases chat attachments (`ReleaseForAgentAsync`) and knowledge entries (`DeleteForRetentionAsync`) of agents archived longer than that; off by default. Test `Retention_releases_files_of_agents_archived_longer_than_the_period_only` (unset, 0 and 30 days). Not run live: enabling it in the shared dev database would release real archived agents' files. |
| 2026-11-13 | P7 | Migration `Phase9GroupFilesEvaluationSchedules` (columns only; empty-array default added for existing suites; backup `pre-phase9-20261113141204.dump`; workspace-71 and workspace-83 agreed). Backend 1490 passed (4 known signup failures), platform 110/110, app kit 89/89, web 474/478 (4 known learnerPages), typecheck and lint clean. Live `phase9-live` 12/12. Full regression `run-regression-p9.sh` (22 scripts): 19 passed first; `phase9-live` failed once on a Foundry "did not complete the response" error and passed on rerun; `actions-live` had a race reading the log before it refetched (script now waits for the revert row) and passed; `activity-live` assumed gpt-5-mini always sends a reasoning summary before its tool call, which the stored traces show it no longer always does (script now checks the UI against the recorded order) and passed. Docs: ontology-language, agent-runtime, data-and-files, current-state, roadmap. |
