# Job schedule

Platform admins decide when background jobs run, run one at once, stop or remove a job, and read what ran and who
changed what. Requested 2026-11-20 (parity with the owner's older app: edit, run now, un-assign, history), built in
the Lumora look (list + centred dialogs, labelled row menu), not the older app's look.

## Decisions

- **Platform-wide.** Background jobs serve every tenant, so the page and its data have no tenant. Permission
  `CAN_MANAGE_JOBS` (id 92), granted to SuperAdmin. Menu: `/admin/jobs` under administration.
- **Jobs are declared in code.** `services.AddLumoraJob<TJob>(definition)` registers a job class (`ILumoraJob`)
  with a stable key, its feature, names, a default cron and a default maximum duration. Products use the same
  extension point. The page lists only declared jobs; a stored schedule whose job is no longer declared is hidden.
- **Assigned or not.** A declared job runs only while it is assigned (has a schedule). New jobs that declare
  `AssignByDefault` are assigned with their default schedule the first time the scheduler sees them, so moving an
  existing worker onto the scheduler keeps it running. Un-assigning keeps the row (marked removed), so a restart does
  not assign it again; Assign brings it back.
- **Schedule.** Five-field cron (`CronSchedule`, at most every 5 minutes) read in the platform time zone (one
  setting, default `Asia/Ho_Chi_Minh`, IANA ids). Quick pick in the UI builds the cron: every N minutes, every N
  hours, daily, weekly, monthly; "Enter cron" for anything else. Off = runs only with Run now. Missed runs are not
  caught up: after a run (or a restart) the next run is the next matching time.
- **Running.** One `JobSchedulerWorker` per API instance ticks every 15 seconds (and at once after Run now on the same
  instance). It claims a due schedule with a conditional update and a 2-minute lease renewed while the job runs, so
  two instances never run the same job together. A run that outlives its lease (instance stopped) is marked
  Interrupted by the next claimer. A run longer than its maximum duration keeps running and is marked Overtime.
- **History.** Runs: time, job, trigger (schedule / Run now by whom), result, duration, short output. Schedule
  changes: assigned, schedule changed, turned on/off, maximum duration changed, un-assigned, time zone changed, with
  before → after. Both filterable, paginated and exportable as CSV. Runs older than 90 days are deleted by the job
  "Clean up job history" (daily 03:30); schedule changes are kept.
- **Moved onto the scheduler:** `OntologyProposalExpiryWorker` → job `ontology.expire-action-proposals` (every 5
  minutes) and `AgentFileRetentionWorker` → job `agents.release-archived-files` (every 6 hours). Queue workers
  (automations, connector syncs, evaluations, group runs, chat clean-up, invitations, support email, local queue,
  source indexing) stay as they are: they react to work, not to a clock.

## Tasks

- [x] Domain: entities `JobScheduleEntity`, `JobRunEntity`, `JobScheduleChangeEntity`, `JobSettingsEntity`; enums;
      repository interface. Permission 92 + SuperAdmin grant.
- [x] Application: `ILumoraJob`, `JobDefinition`, `AddLumoraJob`, `JobCatalog`, `JobCron` (cron in a time zone),
      `JobScheduleService` (list, assignable, assign, update, un-assign, run now, preview, time zone, history, CSV),
      `JobRunner` (seed, claim, run, finish), errors.
- [x] Infrastructure: configurations (tables `JobSchedules`, `JobRuns`, `JobScheduleChanges`, `JobSettings`),
      repository.
- [x] Api: `JobScheduleController` (`api/admin/jobs`), `JobSchedulerWorker`, the three jobs, startup wiring;
      old workers removed.
- [x] Tests: cron in a time zone, assign/edit/un-assign/run-now history, claim and run, overtime, interrupted.
- [x] Web (Core appkit): feature `jobSchedule` (contracts, API, cron quick-pick model, Jobs and History panels,
      edit/assign/time-zone dialogs), nav entry, permission code, five locales, tests.
- [x] Product: route `/admin/jobs` in lumora-language-web; migration `JobSchedule` in lumora-language.

Changing these entities changes every product's database: each product adds a migration after updating Core.

## Progress

| Date | Item | Notes |
|---|---|---|
| 2026-11-20 | All tasks | Built as planned. Additions found while testing: a `JobKeys` history filter (the web matches the search against translated job names and sends the matching keys), Core job outputs translated on the web (the server keeps the shapes "Nothing to do", "Expired n", "Deleted n", "Agents processed: n"), and browser time zone names mapped to current IANA names (Chromium lists `Asia/Saigon`). Migration `20261120031001_JobSchedule` in lumora-language (backup `local/db-backups/pre-job-schedule-20261120101246.dump`); workspace-54 added `EvaluationUsageRecords` on top. Tests: Core 815 passed (7 skipped), `JobScheduleTests` 10; Core web 238 (`jobSchedule.test.mjs` 5); lumora-language 868 (4 skipped); lumora-language-web 316; live E2E `dev-tools/e2e/ui-review/job-schedule.mjs` 30/30 (list, quick pick edit, cron check, run now, un-assign and assign, time zone, history runs and changes, CSV, View history, dark mode, phone width, members blocked). |
| 2026-11-20 | Fix | A session signed in before permission 92 existed got 403 on the page while the menu showed it: requests kept only the token's permissions that the roles still had, so new grants waited for a new token (up to an hour). `PermissionClaims.Reconcile` now makes the request's permissions equal the current roles both ways. Tests: `PermissionClaimsTests` (Core 817 passed), `AccountJwtLifecycleTests` in lumora-language (869 passed; the Manage-only test now gives the roles only Manage, plus a grant-after-sign-in case); live `dev-tools/e2e/ui-review/permission-grant-live.mjs` 3/3 (same member session: 403, granted 200, revoked 403). |

Later: a product's own scheduled work (for example lumora-language's leaderboard refresh, an Azure Functions timer with
its own setting) can move onto `AddLumoraJob` when the product wants it managed here.
