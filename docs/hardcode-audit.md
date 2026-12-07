# Hard-coding audit (2026-12-07)

The owner asked for an audit of hard-coded values and text across all Lumora code, not only new code. The rule
that came out of it is in `WORKSPACE_RULES.md` › **No hard-coding**. This page records what the audit covered, what
was changed before the first production release, and what is left for later.

Scope:
- Changed where needed: `lumora-core-platform`, `lumora-core-appkit` (web), `lumora-ads` and `lumora-ads-web`.
- Searched: the error helper in `lumora-ai-appkit`, and the AI and identity platform packages (see their section
  below).
- Searched but not changed: `lumora-language` and `lumora-language-web`, which the owner froze on 2026-12-07.

Tests, E2E scripts and seed data were not counted, because the rule allows literals there.

## What was searched

| Category | How | Result |
| --- | --- | --- |
| Text people read, written in UI code | `aria-label`, `placeholder` and `title` literals in `.tsx` | One finding: "Loading chat" in the product chat pages. The other literals are format examples (`Authorization`, `Connectors:Erp:ApiKey`). |
| Sentences the server composes for the screen | Channel notes, customer labels, error messages, job outputs | Channel notes and labels fixed earlier the same day. Error messages and job outputs: see below. |
| Error messages | `getApiErrorMessage` (core-web) and the SDK it wrapped | The SDK replaced 401/403/404 with English sentences and added "(Correlation ID: …)". Every other error showed the server's English message, whatever the reader's language. |
| Keyword lists or regexes that guess meaning | `Regex`, `RegExp`, `.includes("…")`, `Contains("…")` on free text | Only the channel handoff regex, removed earlier the same day. All other regexes check formats (ids, slugs, tokens, placeholders). |
| Branches on a tenant, product, role name or person | `== "Owner"`, `tenantId === "…"`, slug comparisons | None. Role names live in `DefaultRoles` constants. |
| Magic strings used as data | Sentinel `Error("size")` and similar | The branding image helper threw `Error("type" / "size" / …)` and the field compared the message text. |
| URLs and hosts | `https://` in source | Third-party API hosts (GitHub, Microsoft sign-in, Telegram, Graph) are fixed protocol facts or options already. The VietQR image service was a private constant. The plugin catalog lists known MCP servers as reference data. |
| Limits, timeouts, retries | `const int …` with Max, Limit, Days, Attempts | About 120 constants. Nearly all are input-size or security ceilings, which the rule allows. A few are deployment or policy settings: see below. |

## Changed

- **API errors are worded in the reader's language** (`lumora-core-appkit/packages/web/src/shared/api/apiError.ts`).
  The order is:
  1. The error's own code.
     - There are 366 `errors.code.<CODE>` keys in five locales, plus aliases to existing keys for sign-in, usage
       limit and external sign-in codes.
     - The numbers and names the server sends in `values` are filled in. A text whose values are missing is not
       shown half-filled; the next step is used instead.
     - A product's own codes are found in its message catalog (`ProductMessagesProvider` registers it for code
       outside React).
  2. The HTTP status: 401, 403, 404, 408, 429, 503.
  3. A lost connection (RTK Query `FETCH_ERROR` / `TIMEOUT_ERROR`).
  4. Errors with only a generic code:
     - English readers keep the server's message.
     - Other readers see the translated fallback that the screen passes.

  The correlation id label is translated too.
- **Sign-in errors have their own codes** (`AuthErrors`). Before, a wrong password sent `ID_NOT_FOUND` (404), so the
  screen said "not found". A wrong two-factor code sent 401, and an unverified email sent 403. The new codes are
  `AUTH_INVALID_CREDENTIALS`, `AUTH_EMAIL_TAKEN`, `AUTH_CODE_INVALID`, `AUTH_CODE_COOLDOWN`, `AUTH_EMAIL_NOT_VERIFIED`,
  `AUTH_ACCOUNT_INACTIVE`, `AUTH_TWO_FACTOR_INVALID`, `AUTH_TWO_FACTOR_ENABLED` and `AUTH_REAUTHENTICATION_REQUIRED`.
  The HTTP statuses are unchanged.
- **Every server error has its own code** (second pass, same day):
  - The 308 errors that used a generic code (`BAD_REQUEST`, `VALIDATION_ERROR`, `ID_NOT_FOUND`, …) now have a
    specific code, named after their class and field, for example `AgentErrors.NotFound` → `AGENT_NOT_FOUND`.
  - Each code has a message in five locales.
  - Errors that mention numbers or names send them with `AppError.WithValues(("max", 20))`, and the response
    carries them in `values`. There are 15 such errors: limits, names, counts.
  - `AppError` compares its values by content.
  - The HTTP statuses are unchanged.
- **One locale reader** (`shared/i18n/currentLocale.ts`): the storage key, change event and default language are
  defined once and used by both `useLocale` and the error helper.
- **Chat loading placeholder**: `AgentChatRouteLoading` in core-web, with a translated `aria-label`. The Ads chat
  page uses it. The frozen Language web app keeps its own copy.
- **Branding image errors** use a typed `BrandingImageError` with a `problem` field instead of message text.
- **VietQR image service**:
  - `Billing:BankTransfer:QrImageBaseUrl` and `QrTemplate` options, with the old values as defaults.
  - `IsConfigured` requires an absolute https address.
  - The web still shows QR images only from `https://vietqr.app/img`. That is a safety allowlist, so change both
    together.
- **Parallelism**: two new settings, both with default 4.
  - `Jobs:MaxParallelRuns` is clamped to 1–32.
  - `Messaging:ConcurrentCallsPerQueue` is clamped to 1–64.
- **Numbers in texts come from settings**. Each value is a setting with the old value as default, and the server
  sends it to the web, which fills it into the text with `{days}`:
  - Trusted browsers: `Auth:DeviceTrust:IdleDays` (30). The web reads `GET api/auth/devices/trust-settings`.
  - Plan reminders: `Billing:Reminders:ReminderDays` and `ExpiredLookbackDays` (3 and 3).
  - Job history: `Jobs:HistoryKeepDays` (90).
  - The two job values arrive as the job's `descriptionValues`. Jobs declare them with
    `AddLumoraJob<T>(definition, provider => …)`.
  - `Jobs:MaxParallelRuns` moved into the same `JobOptions` class.
- **Job results are stored as a kind and a count**:
  - `JobRuns.OutputKind` and `OutputCount` were added; Ads migration `20261207072640_JobRunOutputKind`.
  - The migration fills both columns for runs recorded before it, from their English text.
  - Core's jobs return `CoreJobs.Counted(JobOutputs.Deleted, n)`. The English `Output` stays for the CSV export and
    for product jobs that report free text.
  - The web words a run from its kind and no longer parses text. The old parser missed `Sent`, so billing reminder
    runs showed untranslated "Sent 3".
- Earlier the same day:
  - Channel limits moved to `ChannelOptions`, and sign-in lockout to `Auth:SignInLock`.
  - Rate limits moved to `RateLimits:*`.
  - Channel webhook routes are defined once.
  - Channel notes and message kinds are typed.
  - The handoff keyword regex was removed.

## Third pass (same day): the rest of the list

- **Errors whose message was chosen where they occur** (`OntologyErrors.Invalid("…")` and similar; 114 call sites):
  - Each call site now has its own code. The names and numbers it mentions are sent as values.
  - The same goes for the string-returning checks behind them: evaluation cases, email settings, layouts, template
    variables, content translation, outbound URLs, session inputs, skill packages (`SkillPackageException` carries
    a code), action plans and email campaign tests.
- **Schedules (cron):**
  - `CronSchedule.TryParse(expression, timeZone, out AppError?)` returns `CRON_*` codes: field count, too frequent,
    and per field (minute … day of week) step, value and range.
  - The job schedule preview sends `errorCode` and `errorValues`; the web words them with `wordErrorCode`.
- **Form rules (FluentValidation):**
  - The 91 rules with their own message now have `.WithErrorCode("…")`. The numbers they mention are attached with
    `.WithValues(("max", …))`.
  - `ValidationErrors.From` turns a result into a coded `AppError`; services use it.
  - For the automatic request validation, `ValidationResultCapture` (a FluentValidation interceptor) keeps the
    failures, so the invalid-request response carries the first coded rule's code and values.
  - Rules without their own message keep `VALIDATION_ERROR`, and the screen's fallback is shown.
- **Ontology authoring diagnostics** stay technical on purpose. They are model issues, SQL mapping checks, Turtle
  parse errors and the database's own message, which people building an ontology need verbatim, like compiler
  output. Each has one code (`ONTOLOGY_MODEL_INVALID`, `ONTOLOGY_MAPPING_INVALID`, `ONTOLOGY_TTL_INVALID`,
  `ONTOLOGY_FILE_UNREADABLE`, `ONTOLOGY_DATABASE_ERROR`): the web translates the framing and shows the detail as
  sent. Model issues also keep their own issue codes in the editor.
- **Action criteria** (`ONTOLOGY_ACTION_CRITERION_FAILED`) show the message the action's author wrote, which is
  content, not code text.
- **AI SDK** (`lumora-ai-appkit/packages/sdk`, source only):
  - `ApiError` has `values`, and `HttpClient` and `normalizeApiError` keep them.
  - Typecheck of the changed files passes, and `httpClient.test.mjs` passes (17/17, run on a scratch build, because
    that repository has no `node_modules` here).
  - It takes effect after the owner publishes a release. Until then the web reads `values` from RTK Query
    responses and shows the fallback for SDK errors that need values.
- **Product jobs:** the web words a product's jobs from its own catalog (`jobs.job.<key>.name` / `.description`,
  `jobs.feature.<key>`). Ads has no jobs of its own yet.
- **Turtle import title:** the "contains name" guess is gone. A mapping can say `lumora:title "<property>"` on a
  triples map. Without it, the first visible text property is used, then the key.
- **AI platform** (`lumora-ai-platform-main`, source only):
  - Upload retry delays are an option: `MicrosoftFoundry:UploadRetryDelays`, up to 5 delays of at most 60 s each.
    The default is still 1 s and 3 s.
  - Not repacked into the local package feed, because that would replace the 0.1.0 build Core uses.
- **Catalog:** 653 `errors.code.*` keys in five locales.

## Still open

| Item | Why |
| --- | --- |
| Form rules without their own message (FluentValidation defaults such as "'Name' must not be empty.") | The forms check the same rules first; the screen's translated fallback is shown. |
| Middleware errors (invalid JSON, database constraint, timeout) | Generic by nature; the fallback fits. |
| `FoundryDanglingCalls` reads the call id from the provider's English error text | The provider gives no specific code for it that could be checked without a paid call. It is a format match on a third-party message, which the rule allows; it breaks if Microsoft rewords the message. |
| Built-in plugin catalog (`AgentPluginCatalog`) | Reference data that admins pick from; they can add their own servers. |
| SDK and AI platform releases | Publishing is the owner's step. |
| `lumora-language`, `lumora-language-web` | Frozen by the owner. They lack the `JobRunOutputKind` migration and would need test updates. |

## AI and identity platform packages

The AI platform package is in the `lumora-ai-platform-main` folder, and the identity platform package is in
`lumora-identity-platform`. Both were added to the workspace on 2026-12-07 and searched the same way. Nothing needed
changing:

- **Identity:** token, two-factor and setup lifetimes are already options (`IdentityTokenOptions`,
  `TwoFactorOptions`). The 30-second TOTP step is fixed by the standard.
- **AI:** retries are an option (`MicrosoftFoundry:MaxRetries`). The other constants are size or security ceilings
  (MCP output, voice chunk, file counts), and the regexes check formats.
- **Errors:** both packages fail with English messages meant for developers and logs (`AiResult.Error`, argument
  exceptions). Core turns failures into its own coded errors and never shows the package text.
- **Notes for later:**
  - `FoundryDanglingCalls` reads the call id out of the provider's English error text ("No tool output found for
    function call …"). That is a format match on a third-party message, so it breaks if the provider rewords it.
  - The upload retry delays became an option in the third pass (see above).

## Validation

- Core: build, and `dotnet test` 1043 pass. `ConfiguredValuesTests` covers settings, error values, validation codes and
  job kinds; `Phase12Tests` covers the Turtle title hint.
- Web (core-web): `yarn typecheck`, `yarn lint` (0 errors) and `node --test`: 290 pass.
- Ads:
  - `dotnet test`: 42 pass.
  - Migration `JobRunOutputKind` applied locally after a backup
    (`db-backups/lumora-ads-pre-job-output-kind-20261207-142616.dump`). 569 existing runs got their kind.
  - ads-web: typecheck, lint and tests (4) pass with the packed core-web.
- AI platform: `dotnet test` 154 pass (40 ingestion, 114 Foundry).
- AI SDK: changed files typecheck, and `httpClient.test.mjs` 17/17.
- Live E2E against the Ads API and web (`dev-tools/e2e/lumora-ads`):
  - `configured-text.mjs`: 13/13. It now also covers a form rule code, a service check code and the schedule preview
    code.
  - `error-wording.mjs`: 3/3.
  - `release-hardening.mjs`: 5/5.
  - `department-authority.mjs`: 9/9.
  - `channels/channels-e2e.mjs`: 33/33, run again after the third pass.
- Not checked: `lumora-language` and `lumora-language-web` (frozen).
