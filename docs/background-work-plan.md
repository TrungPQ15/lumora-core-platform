# Background work on messages, not on polling

Source: the owner on 2026-11-25, after starting the API with SQL logging on and seeing queries every few seconds with
nobody using the app: "Nobody calls like that: it wastes resources and is hard to debug. We use Azure throughout."

Status: **built (2026-11-25)**; tested end to end on the Local transport and on the real Azure Service Bus.

## What was there

About ten `BackgroundService` loops asked the database "is there work?" every 2 to 15 seconds: roughly 130 queries a
minute while idle, multiplied by the number of API instances.

| Loop | Every | Looked for |
| --- | --- | --- |
| `AgentGroupRunWorker` | 2 s | queued agent group runs |
| `OntologySourceIndexWorker` | 3 s | queued ontology source files |
| `OntologyAutomationWorker` | 3 s (+30 s schedules) | due automation runs, cron automations |
| `AgentEvaluationWorker` | 3 s (+1 min schedules) | queued evaluation runs, scheduled suites |
| `UserInvitationDeliveryWorker` | 5 s | invitations to hand to Service Bus (outbox) |
| `OntologyConnectorSyncWorker` | 5 s (+60 s schedules) | queued connector syncs, due syncs |
| `IntegratedSpeakingEvaluationWorker` (Language) | 5 s | speaking attempts to grade |
| `JobSchedulerWorker` | 15 s | due jobs |
| `ChatCleanupWorker` | 1 min | deleted chat sessions, expired uploads |

Service Bus already carried three queues (file ingestion, email verification, invitation emails), consumed by Azure
Functions.

## Decisions

- **BW-D1: work is announced by a message.** When work is saved, a message ("doorbell") goes to the work's queue; the
  consumer takes the work with the existing claim (lease) logic. No loop asks the database while idle. A message names
  no data; a duplicate is harmless because claims are atomic.
- **BW-D2: announced on save.** An EF Core save interceptor sees saved rows that are waiting (a queued group run,
  evaluation run, source file, automation run or connector sync; a speaking attempt waiting to be graded; an invitation
  not yet handed to Service Bus) and sends the doorbell after the save commits. A row waiting until later (an
  automation retry) gets a scheduled message for that time. Products register their own waiting rows
  (`AddLumoraBackgroundWork`).
- **BW-D3: consumed by the API.** These queues need the agent and ontology runtime, which only the API registers, so
  the API consumes them: Service Bus pushes the message (`ServiceBusProcessor`), nothing polls. In development the
  local transport (`Messaging:Transport = Local`) delivers the same messages in-process, now several at a time. The
  three Function queues stay as they are. A queue can move to a Function later: the handler is one class.
- **BW-D4: periodic work is a job.** Cleaning up deleted chats, queuing scheduled automations, scheduled evaluations
  and connector syncs, and a "Resume background work" sweep (every 5 minutes: one doorbell per queue, for work left by
  a crash or a missed message) are jobs on the Job schedule page, where their timing can be changed.
- **BW-D5: the job scheduler sleeps until the next job is due** (at most 5 minutes, for changes made on another
  instance), and wakes at once when a job is changed or run from this instance.
- **BW-D6:** long agent group runs keep their lease and heartbeat; a run interrupted mid-way is resumed from its last
  saved step by the next doorbell (the sweep at the latest).
- Azure: eight new queues (`agent-group-runs`, `agent-evaluation-runs`, `ontology-source-index`,
  `ontology-automation-runs`, `ontology-connector-syncs`, `user-invitation-outbox`, `chat-cleanup`, and Language's
  `speaking-evaluations`) must exist in the Service Bus namespace. Created on 2026-11-25 (with the owner's approval) in
  `sb-global-solution-ai-stg-sea` (Basic tier), together with `email-verification` and `user-invitations`, which the
  Functions listen on and were missing. Lock 1 minute (renewed by the consumer), 10 deliveries, messages live 1 day
  (`user-invitations`: 2 days). Another namespace needs the same queues.

## Tasks

- [x] Core: queue names, doorbell message, `AddLumoraBackgroundWork`, scheduled messages in both publishers, the save
  interceptor, concurrent local delivery, the Service Bus consumer, the group run executor, the jobs, the sleeping
  scheduler; remove the polling loops.
- [x] Language: speaking evaluation registered as background work; its loop removed.
- [x] Tests, then one end-to-end pass: idle query count, and work done through messages (invitation email, source
  indexing, automation, a group run with one luna turn, Run now on the sweep).

## What was built

- `Lumora.Core.Application/Common/BackgroundWork/BackgroundWork.cs`: `AddLumoraBackgroundWork` (queue, one piece of
  work, the saved rows that announce it), `IBackgroundWorkSignal`, `BackgroundWorkRunner`. A product registers its own
  work the same way (Language: `speaking-evaluations`).
- `BackgroundWorkSaveInterceptor` on every Core database context: after a save commits, one message per queue that got
  waiting rows (a scheduled message when the row waits until later).
- API consumers: `ServiceBusQueueConsumer` (Service Bus processors, 4 messages at a time per queue, lock renewed up to
  30 minutes) and, in development, `LocalQueueWorker` (8 at a time).
- Jobs on the Job schedule page (feature "Background work", "Ontology", "Agents"): Resume background work (every 5
  minutes), Start scheduled automations (5), Start scheduled evaluations (15), Refresh connected data (5). Five minutes
  is the shortest schedule the page accepts.
- `JobSchedulerWorker` sleeps until the next due job (1 second to 5 minutes); `IJobRunner.NextDueAsync`.
- Removed: `AgentGroupRunWorker` loop (now `AgentGroupRunExecutor`), `OntologySourceIndexWorker`,
  `OntologyAutomationWorker`, `OntologyConnectorSyncWorker`, `AgentEvaluationWorker`, `UserInvitationDeliveryWorker`,
  the `ChatCleanupWorker` loop, Language's `IntegratedSpeakingEvaluationWorker`.
- `IUserInvitationDeliveryDispatcher.DispatchPendingAsync` now returns how many invitations it handed on.
- No database change, no migration.

## Results (2026-11-25)

- Tests: Core 892 passed (7 skipped), Language 870 passed (4 skipped), web 248 passed; typecheck and lint clean.
- Idle API (SQL debug logging on): **0 queries** in 90 seconds between job times; 75 queries in one burst at a
  5-minute job time (5 jobs, mostly the scheduler's own bookkeeping). Before: about 130 queries a minute.
- `dev-tools/e2e/background-work-live.mjs` against one API instance, throwaway account (disabled afterwards):
  15/15 on the final run, which skipped the model step; the group run step (one gpt-5.6-luna turn, done in 9 s) passed
  on the first run. Invitation
  email in about 0.3 s (up to 5 s before), a 1.4 MB source file taken from its queue in under 0.1 s, a run written
  straight to the database picked up by Run now on "Resume background work", every piece logged as
  `RunBackgroundWork` with its queue on that instance.

### On the real Service Bus (2026-11-25)

API with `Messaging:Transport = ServiceBus` (`dev-tools/start-api-servicebus.sh`) and the Language Functions host
(`dev-tools/start-functions.sh`, `func host start`): `background-work-live.mjs` 18/18, the group run with one luna
turn included. The verification and invitation emails went through the Functions (`EmailVerificationFunction`,
`UserInvitationFunction`) to the local SMTP sink; every queue empty afterwards, no dead letters; **0 API queries in
90 seconds idle**. A scheduled message (Basic tier) was delivered on time.

### Two API instances at once (2026-11-25)

API A on :5091 and API B on :5093 (`PORT=5093 ./start-api-servicebus.sh`), both on Service Bus, with the Functions host:
`dev-tools/e2e/multi-instance-live.mjs` 15/15. Six invitations sent at once through both instances: each email arrived
exactly once. Six 1.4 MB source files: each indexed once. Forty waiting automation runs and twelve doorbells sent at
once (`e2e/tools/doorbells.cs`): every run taken exactly once (Attempts = 1), split 11 / 29 between the instances.
Run now on B: the job ran once. No scheduled job ran twice in the same minute. Queues empty, no dead letters.

The test first found a gap: the invitation outbox sent before it marked, with no claim, so two messages handled at
the same time (two instances, or one instance handling several messages) could send the same invitation twice. Fixed:
`IUserInvitationRepository.ClaimDeliveryAsync` takes each invitation atomically before the email is queued, gives it
back if the queue refuses (`ReleaseDeliveryAsync`), and a claim left unfinished for 5 minutes (a crash) is taken again.

## Pending verification

| Item | Needs |
| --- | --- |
| (none) | |
