# Known failures

Every failure seen in the test suites and live end-to-end runs that is not yet
fixed, with its cause and what resolves it. Updated: 2026-11-16. Fixed items
move to [Resolved](#resolved) with the phase that fixed them.

## Open

| ID | Where | Symptom | Cause | Resolution | Owner |
| --- | --- | --- | --- | --- | --- |
| KF-3 | Live E2E, any script that calls a model | A reply fails as `ProviderUnavailable` (`Foundry did not complete the response.`, no HTTP status), or a request waits the SDK's 100 s timeout | Transient Foundry service errors (seen in Phase 7 `system-p7-live`, Phase 9 `phase9-live`) | Mitigated (Phase 10 P1): a model call that fails before the provider started it is retried once. A failure after the provider started still ends the reply (retrying would send the message twice); the user's Retry remains the path. The regression runner reports these as `FLAKY` (Phase 10 regression: `phase9-live` group `files.analyze`, failed 5 s into the stream, passed on rerun) | Provider |
| KF-4 | Live E2E `files-live`, `cleanup-live`, `files-p6-live` | Files are not staged; the agent says it cannot read the attachment | Foundry file upload answered HTTP 503, then no response (Phase 8 regression) | Mitigated (Phase 10 P2): provider uploads retry twice (1 s, 3 s) on 5xx, 408, 429 or no response. A longer outage still fails staging | Provider |
| KF-5 | Platform: code interpreter runs that end `failed` or `incomplete` | The reply ends; since Phase 11 the user sees "The code run failed or was cut off…" (`CodeRunFailed`) instead of the general error | The `OpenAI` .NET library cannot read those statuses: still true in 2.15.0, the latest (brought in by `Azure.AI.Extensions.OpenAI` 3.0.0, upgraded in Phase 11). Only happens when the sandbox's Python run itself fails or is cut off | Wait for an `OpenAI` .NET release that reads them; the pinned test `Sdk_cannot_read_failed_code_interpreter_statuses_yet` fails when it does, then map them to failed code steps | SDK |
| KF-6 | Live E2E scripts of Phases 1–9 (`files-live`, `activity-live`, `actions-live`, …) | The scripts no longer exist | The session scratchpad was wiped on 2026-11-15 (scripts, fixtures, Azurite data). Recreated in `/Users/trungpq15/Workspace/local/dev-tools/e2e`: `pdf-analyze-live`, `phase12-live`, `phase13-live` (+ `lib/`). Blobs stored before then are gone (rows remain) | Recreate the others from their phase plans when a regression is needed (they call models: run them with `gpt-5.6-luna` and ask first) | This session |

## Resolved

| ID | Where | Cause | Fixed in |
| --- | --- | --- | --- |
| KF-R6 | Web `tests/learnerPages.test.mjs` (4 tests) | The users API mock lacked `useInviteUserMutation` after the invitation feature | Phase 14 (user approved the one-line mock fix, 2026-11-16) |
| KF-R5 | Backend `PublicTenantSignupTests` (4 scenarios) | Public signup's verification code send was commented out | Phase 11 P1 (the user decided signup sends a code; call restored) |
| KF-R1 | `actions-live` reads the action log right after Revert | The list refetches after the notice; the script read it too early | Phase 9 (script waits for the revert row) |
| KF-R2 | `activity-live` "gpt-5-mini shows reasoning text before the tool call" | gpt-5-mini now sometimes sends its reasoning summary only after the call, or none | Phase 9 (script checks the UI against the recorded trace order) |
| KF-R3 | `cleanup-live` 409 on attachment cleanup | Row-version race with the background worker | Phase 7 P8.5 (outcome re-applied on a conflict) |
| KF-R4 | Several E2E scripts with stale expectations | Contract and transport changes | Phases 7–8 |
