# Phase 10 plan: Reliability

Working tracker for the reliability work the Phase 7–9 regressions pointed
at. Check a box only after the work is implemented **and** validated; record
evidence in the [evidence log](#evidence-log). Open failures are tracked in
[known-failures.md](known-failures.md).

## Resume here

- Updated: 2026-11-13
- Status: **done (2026-11-13)**. Open failures stay in [known-failures.md](known-failures.md).
- Blockers: none.

## Goal

Transient provider errors stop failing replies and file staging where a retry
is safe, and the live regression reports provider flakiness separately from
real failures.

### Out of scope

KF-1 (user decision), KF-2 (another session's test harness; the fix is
recorded), KF-5 (package upgrade needs approval).

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P10-D1 | **Model call retry**: a model call is retried once (after 1 s) only when it fails before the provider created or continued a conversation and before any output, so the provider never sees the message twice. Later failures still end the reply as before. | Agreed (delegated, 2026-11-13) |
| P10-D2 | **Provider upload retry**: provider file uploads (chat and group staging, knowledge ingestion) are retried up to 2 more times with 1 s and 3 s backoff on 5xx, 408, 429 and no response; other errors fail at once. | Agreed (delegated, 2026-11-13) |
| P10-D3 | **Regression runner**: a failing script is rerun once; a pass on rerun is reported as `FLAKY` with the first failure kept, so real failures stand out. | Agreed (delegated, 2026-11-13) |

## Tasks

- [x] **P1** Model call retry before any output (P10-D1), tests.
- [x] **P2** Provider upload retry with backoff (P10-D2), tests.
- [x] **P3** Regression runner with flaky detection (P10-D3); full regression.
- [x] **P4** Known-failures register, docs, roadmap.

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-13 | P1 | `AgentRunLoop` retries a model call once, after `AgentRuntime:ModelRetryDelay` (default 1 s), only when the stream failed before any event with `IsStarted`; a failure after start or a second failure ends the reply as before. Tests `Phase10Tests`: fails-before-start then replies → 2 provider calls, completed, 1 model call counted; two failures → failed after 2 calls; failure after start → failed after 1 call. Backend 1492 passed (4 known KF-1 signup failures). |
| 2026-11-13 | P2 | Platform `FoundryRetry` (`UploadDelays` 1 s, 3 s; transient = 5xx, 408, 429, status 0 or no response: `HttpRequestException`, `IOException`, `TimeoutException`, provider timeout) used by `MicrosoftFoundryFileSearchClient.UploadFileAsync`; non-seekable streams are buffered so each attempt resends from the start; caller cancellation is never retried. Covers chat and group staging and knowledge ingestion (all go through this upload). `FoundryRetryTests`: platform Foundry 85/85. |
| 2026-11-13 | P3 | Runner `run-regression-p10.sh` (scratchpad `e2e/`): reruns a failing script once, keeps the first log, reports `PASS`/`FLAKY`/`FAIL`. Full regression (22 scripts) against the API rebuilt with P1–P2: **21 PASS, 1 FLAKY, 0 FAIL**. `files-live`, `cleanup-live`, `files-p6-live` (the KF-4 upload failures of Phase 8) passed first time. `phase9-live` FLAKY: the group member's `files.analyze` reply failed with `Foundry did not complete the response.` 5 s into the stream (conversation already started, so P10-D1 correctly did not retry; KF-3 mid-response case); rerun 12/12. |
| 2026-11-13 | P4 | `known-failures.md` (KF-1 to KF-5 open with owner and resolution; KF-3/KF-4 mitigations), agent-runtime and current-state notes on the retries, roadmap Phase 10. |
