# Plan tiers and chat usage limits

Started 2026-11-18. Tick an item only after it is implemented and validated. Builds on
[billing-pricing-promotions-plan.md](billing-pricing-promotions-plan.md) and
[billing-bank-transfer-plan.md](billing-bank-transfer-plan.md).

## Decisions (product owner, 2026-11-18)

- Four tiers: **Free**, **Pro**, **Max**, **Ultra**. Each paid tier is sold for 1, 6 or 12 months.
  Starting prices: Pro $45, Max $100, Ultra $200 per month, before tax. Paying for 6 months saves
  7% and 12 months saves 15%.
- **Every number is set by a platform admin** in *Pricing & promotions*. None is hard-coded:
  prices, period discounts, limits, multipliers, window lengths and tax.
- Learning: Free opens only the preview part (unchanged). Pro and higher open every lesson.
- **One rule for every tier (changed 2026-11-27).** Free no longer counts messages per day: it has the
  same session and weekly windows as the paid tiers, at **10% of Pro**. No tier is a special case;
  each is a multiple of Pro's allowance.
- Chat works like Claude's plans: a **5-hour session window** plus a **weekly
  window**. Usage is measured as the token cost of each model (input, cached input, output ×
  that model's price), so expensive models use the limit faster. Users see only percentages and
  reset times, never dollar amounts.
- Free = 0.1× Pro, Max = 5× Pro and Ultra = 10× Pro, in both windows. Every multiplier (session and week,
  two decimals) can be changed; Pro is the base (1×).
- Upgrades work like Claude's: they apply **immediately**, the user pays the prorated difference
  for the rest of the current period, and current usage is kept and re-measured against the
  larger limit. Downgrades and cancellations apply **at the end of the period**.
- Tax: prices are shown "excluding tax". Stripe Tax (card) and a VAT rate for VietQR bank
  transfers can each be turned on and set by the admin.
- Limits are **per account**: one budget across every tenant the person belongs to. Subscriptions
  are already account-wide.
- **Manual grant**: anyone whose role holds the new `CAN_GRANT_SUBSCRIPTION` permission (seeded on
  SuperAdmin; any role can be given it on the roles page) can set a user's tier and paid-until date by
  hand, for example after a cash payment. A reason is required, and every grant is audited and
  recorded in the payment history.
- Business tenants follow the same rules for now. Their own plan comes later.
- The full flow is authorized end to end, including the `lumora-language` migration and applying
  it to the local database after a backup.

## Design

### Tiers and periods

- New enum `SubscriptionTier { Free, Pro, Max, Ultra }`. The existing `SubscriptionPlan`
  (`OneMonth`, `SixMonths`, `OneYear`) stays as the **billing period**. No public identifier is
  renamed.
- `Subscriptions` gains `Tier` (existing rows → `Pro`), `CheckoutTier` and
  `ScheduledTier`/`ScheduledPlan` for a downgrade that waits until the period ends. The `IsActive`
  meaning is unchanged: active means a paid tier. Products that gate learning on `IsActive` keep
  working.
- Price of a tier for a period = monthly price × months × (100 − period discount) / 100, rounded
  to cents. Campaigns and coupons then apply as today to every tier (first period only, the larger
  discount wins).

### Settings (admin, *Pricing & promotions*)

| Setting | Default |
| --- | --- |
| Monthly price and enabled flag for Pro, Max, Ultra | 45 / 100 / 200, enabled |
| Discount for 6 and 12 months (%) | 7 / 15 |
| Period enabled flags (1, 6, 12 months) | existing flags |
| Pro session budget and weekly budget (USD of model cost) | set by admin (see margin preview) |
| Session window length (hours) | 5 |
| Free / Max / Ultra multipliers for session and week (× Pro) | 0.1 / 0.1, 5 / 5, 10 / 10 |
| Stripe Tax on, VietQR VAT on and rate (%) | off, off |

Stored as columns of the `BillingSettings` singleton (optimistic `Version`); the legacy period prices are kept
equal to Pro's. Every write is audited.

**Margin preview.** For each tier and period, the admin screen shows the **highest possible model
cost per month** (weekly budget × multiplier × 52 / 12) next to the **revenue per month** (after
the period discount). It shows a warning when the cost is above 70% of the revenue, so an
unprofitable Max or Ultra setting is visible before saving.

### Usage windows

- Source of truth: `AiUsageRecords`, which already hold `UserId`, `CreatedAt` and
  `EstimatedCostUsd` for direct chat, title generation and agent-team runs.
- New table `UsageWindows` (one row per user): `SessionStartedAt`, `WeeklyAnchorAt`, `Version`.
  - Session: opens on the first counted request when no window is open, and closes 5 hours later.
  - Week: anchored at the account's first counted request, then repeats every 7 days. This gives a
    fixed weekly reset time per account, like Claude.
- Used % = sum of `EstimatedCostUsd` in the window ÷ that tier's budget. Each request's cost is
  (uncached input × input price + cached input × cached price + cache writes × cache-write price +
  output × output price), so a request's share depends on its tokens. The meter shows one decimal
  below 10 % (one ordinary chat turn is often well under 1 %).
- Every tier, Free included, uses the same windows; its budget is Pro's budget × the tier's multiplier.
  An upgrade from Free keeps the open windows and re-measures them against the larger budget. (Until
  2026-11-27 Free counted messages per day in the user's time zone; that count, `User.TimeZone` and the
  time-zone endpoint were removed.)
- A model used under a limited tier must have input and output prices; this is already required
  for chat.

### Enforcement

- A new `IUsageLimitService` checks the limit in `AgentChatCommandService.PrepareAsync` and before
  a group run starts. When the session or the week is at 100% (on any tier), the
  request is refused with `usage.limit_reached` (HTTP 429), the window kind and `resetsAt`.
- A run that has already started may finish and go slightly past the limit, as on Claude.
- Agent evaluations count like chat since 2026-11-20 (the user asked for Claude's way: every model
  call counts; confirmed by the user on 2026-11-20 over "not counted"). Starting a run checks the limit; each answered case records one `AiUsageRecords` row
  (`EvaluationRunId`; its answer and its grading) for the person the run works for. Scheduled runs are
  not refused, but their usage counts.
- **Voice and product features count (2026-11-27).** Each voice response's `response.done` usage (text, audio and
  cached tokens) is recorded as an `AiUsageRecords` row with `FeatureKey` (`agentVoice`, `language.speaking`) and
  priced with the **voice agent's own prices** (text input, cached input, text output, audio input, audio output; set in
  *Agents › Configure voice agent*, stored on the voice binding). The model behind a voice agent is chosen in the
  provider's voice agent, so its prices are not on a model deployment (changed 2026-11-27; the first version put audio
  prices on model deployments). Lumora Language's writing grading (`language.writing`), speaking topics and speaking grading record
  their text calls the same way, and so does Core's AI content translation (`contentTranslation`, added 2026-11-28 by
  another session). A voice call or exam is refused at the start when the allowance is used up; when a
  response uses it up mid-call, that response plays to the end and the call ends with a notice (an agent voice chat
  ends with `USAGE_LIMIT_REACHED`; a speaking exam is interrupted with the end reason `usageLimit` and is not graded).
  Speech-to-text of the user's audio is billed by the provider separately and is not in `response.done`, so it is
  not counted. Voice usage with audio tokens on a deployment without audio prices is recorded as Unpriced and does
  not count.

### Upgrades and downgrades

- **Stripe**: change the subscription item to the new tier's price with
  `proration_behavior=always_invoice`. The new limits take effect when that invoice is paid. A
  downgrade or a switch to a shorter period is scheduled for `current_period_end`.
- **VietQR**: an upgrade quote = (new monthly price − old monthly price), prorated by the days left
  until `ExpiresAt`, plus VAT when enabled. Once paid, the tier changes and `ExpiresAt` stays the
  same. Renewing with a transfer extends the current tier as today.

### API

| Route | Permission |
| --- | --- |
| `GET /api/subscriptions/plans` (gains tiers, period discounts, tax-exclusive flag) | `CAN_VIEW_BILLING` |
| `GET /api/subscriptions/usage` (tier, session/week % and `resetsAt`, the same for every tier) | `CAN_VIEW_BILLING` |
| `GET /api/subscriptions/offers` (every tier with its periods) | `CAN_VIEW_BILLING` |
| `GET /api/admin/billing/subscribers`, `…/subscribers/{userId}/payments`, `POST …/grants` | `CAN_GRANT_SUBSCRIPTION` (91; seeded on SuperAdmin, assignable to any role) |
| `POST /api/subscriptions/quote`, `/checkout`, bank transfer (gain `tier`) | existing |
| `POST /api/subscriptions/change/preview`, `POST /api/subscriptions/change` (upgrade now or schedule a downgrade) | `CAN_VIEW_BILLING` / `CAN_CREATE_SUBSCRIPTION` |
| `GET /api/public/pricing` and `/plans` (unchanged: Pro only, for older clients) | public allowlist / `CAN_VIEW_BILLING` |
| `GET/PUT /api/admin/billing/settings` (tiers, limits, tax) | `CAN_MANAGE_BILLING` |

Older clients keep working: `plan` stays, and `tier` defaults to Pro.

### Web (lumora-core-appkit)

- **Billing page, paid tier:** a *Your plan* card (tier, period, status, renewal date, payment
  method, Manage billing, Cancel), a *Usage* card (session and week bars with reset times), then
  *Need more?* with only the higher tiers and an Upgrade button. No period switch and no
  promotions here.
- **Billing page, Free:** a *Your plan: Free* card, the same *Usage* card (session and week), then a period
  switch and Pro / Max / Ultra cards, then a collapsible comparison of the tiers.
- Remove the "Stripe test mode" footnote from user-facing text. Use product-neutral copy instead of
  "your learning"; the product adds learning lines through `billingFeatures`.
- **Chat:** at ≥ 80%, a small line above the message box ("80% of your session limit used ·
  resets 19:10"). At the limit, the message box is disabled and shows the reset time and an
  Upgrade link.
- **Admin › Pricing & promotions › Plans:** tier prices, period discounts, limits (one table of all four tiers:
  multipliers per session and week, Pro as the base, the resulting USD allowance), tax, margin preview with
  the highest monthly model cost of a Free account.
- Translations: en, vi, zh, ko, ja.

### Database

Changing these entities changes every product's database. `lumora-language` needs one migration
after it updates the Core packages: `Subscriptions` columns, `BillingTierSettings`,
`UsageWindows`, the user's time zone, promotion tiers and the tax settings. It is additive, and
existing subscribers become Pro. Back up with `pg_dump` first and tell the other sessions before
running it.

## Tasks

- [x] Domain: `SubscriptionTier`, subscription tier/scheduled change, tier settings, usage window,
      user time zone, manual payment method and grant fields, tax settings
- [x] Pricing: tier × period price, period discounts, tax, upgrade proration quote
- [x] Usage: window service, Free daily count, limit check in direct chat and group runs, usage API
- [x] Stripe: tier prices, Stripe Tax flag, upgrade with proration, scheduled downgrade
- [x] VietQR: tier on transfers, VAT, upgrade transfer
- [x] Admin settings service, validators, audit, margin preview data
- [x] Manual grant: permission 91, service, validator, payment + payment audit + admin audit, subscriber list
      and history
- [x] Unit tests (pricing, windows, enforcement, upgrade and downgrade, synchronization, grants)
- [x] Migration `20261118091735_BillingTiersAndUsageLimits` in `lumora-language`, applied locally after a backup
- [x] Web: billing page per state (Free cards + comparison; paid plan card, usage, other plans), plan change dialog
- [x] Web: chat usage notice and limit-reached state (direct and group chat)
- [x] Web: admin plans panel (tiers, periods, limits, tax, cost check) and Subscribers tab with manual grant
- [x] Web: browser time zone sync (removed 2026-11-27 with the Free daily count)
- [x] Uniform limits (2026-11-27): Free gets the session and weekly windows at 0.1× Pro; Free/Max/Ultra
      multipliers are decimals set in one admin table; migration `20261127023409_UniformUsageAllowances`
- [x] Voice prices per voice agent and a model per agent function (2026-11-27): migration
      `20261127050704_AgentVoicePricesAndFunctionModels`; "Gán agent cho chức năng" chooses the agent and one of its
      enabled models (default model when none), text functions no longer need a provider agent name
- [x] Voice and features (2026-11-27): realtime usage read from `response.done`, audio prices on model deployments
      (API, SDK schema, admin dialog), `IAiFeatureUsageRecorder`, agent voice limit/notice, Language writing and
      speaking (writing reviewer agent, limits, live-exam stop), migration `20261127031831_VoiceAndFeatureUsage`
- [x] Translations (5 locales), typecheck, lint, tests
- [x] Browser check on localhost (`dev-tools/e2e/ui-review/billing-tiers.mjs`, no model calls)
- [ ] Stripe test-mode run of a tier checkout, an upgrade and a downgrade (needs the Stripe test account)

## Validation (2026-11-27, voice agent prices and function models)

- Core 920 passed, 7 skipped; product 873 passed, 4 skipped; web Core 255 tests, product web 314, AI SDK 78; typecheck
  and lint clean. Migration applied after `pg_dump` (`local/db-backups/pre-agent-voice-prices-20261127-120731.dump`).
- Browser 6/6: the voice agent dialog requires its four prices and stores all five; model deployments no longer show
  audio prices; the writing reviewer offers the agent's default model and its enabled models and says which is used.
- Local data note: `gpt-5-mini`, the voice agent's default model, is disabled in the model catalog, so saving that voice
  agent's settings is refused until it is enabled again (it was enabled only for the check and disabled afterwards).

## Validation (2026-11-27, voice and features)

- AI platform: 111 + 40 tests (new: `response.done` usage with text/audio/cached details, totals-only fallback).
- Core: 913 passed, 7 skipped (new `VoiceUsageTests`: voice pricing, pricing version, recorder, voice refused at
  the start, voice ended after the response that used up the allowance). Product: 870 passed, 4 skipped (writing
  graded with the writing reviewer's model and refused at the limit; live exam refused at the start and stopped
  with `usageLimit`). Web Core 253 tests, product web 314 tests, typecheck and lint clean; AI SDK 78 tests.
- Migration `20261127031831_VoiceAndFeatureUsage` applied after `pg_dump`
  (`local/db-backups/pre-voice-feature-usage-20261127-101856.dump`); Down deletes feature-sourced usage rows first.
- Browser: audio prices saved, shown again and cleared on a model deployment; the usage card names voice and
  AI-graded exercises. No real voice session was run (no Azure cost); the usage shape follows the Voice Live API
  reference.

## Validation (2026-11-27, uniform limits)

- Core: 906 passed, 7 skipped (new tests: Free windows at 0.1× Pro, upgrade from Free keeps the windows,
  admin multipliers, settings validator).
  Product (`lumora-language`): 865 passed, 4 skipped.
- Web (`lumora-core-appkit`): typecheck, lint, 253 tests. Product web (`lumora-language-web`): typecheck, lint, 314 tests.
- Migration `20261127023409_UniformUsageAllowances` applied locally after `pg_dump`
  (`local/db-backups/pre-uniform-usage-allowances-20261127-093459.dump`). Generated `UpdateData` calls were removed
  so the admin's Max/Ultra multipliers are kept (int → numeric cast) and Free starts at 0.10; Down restores the
  dropped columns with their old defaults, but stored user time zones and the day's Free counts are lost.
- Live E2E 29/29: Free shows session and week usage, the comparison says "10% of Pro", a Free session used up by
  cost (a marked evaluation-run usage row, deleted afterwards) is refused with 429 before any model call, the
  admin table lists all four tiers and saves Free's multiplier, the cost check shows a Free account's monthly cost.
- Deploy note: ship the Core packages, the API and the web together (the web no longer calls the removed
  time-zone endpoint and reads the new usage, offers and settings shapes).

## Validation (2026-11-18)

- Core: solution build clean; full suite 744 passed, 7 skipped (billing, usage, grant and Stripe-change tests
  included). Product (`lumora-language`): 868 passed, 4 skipped, after the usage endpoints got `CAN_VIEW_BILLING`.
- Web (`lumora-core-appkit`): typecheck, lint, 216 tests pass. Product web (`lumora-language-web`): typecheck,
  lint, 316 tests pass.
- Migration applied to `lumora-language-db-dev` after `pg_dump` (`local/db-backups/pre-billing-tiers-*.dump`);
  existing subscriptions and payments are Pro.
- Live E2E 26/26: Free layout and prices (Black-Friday campaign shown), a used-up Free day refused with 429
  before any model call and not counted twice, paid layout with session/week usage, upgrade preview by transfer,
  settings saved (found and fixed: the settings update did not persist the new columns), cost check, manual
  grant with reason, payment history and audit row, phone width without sideways scroll.
- Local data: Pro weekly allowance set to $2.70 (clears the cost check); `uiqa@` and `uiqa-member@` are Ultra
  until 2027-11-18 (manual grant) so other E2E chats are not limited.

## Out of scope / later

- Landing pricing page (`lumora-landing`) showing the tiers.
- Mobile app: billing stays read-only (store rules); the mobile session owns any display change.
- Usage limits for business tenants on a contract (see the open question below).
- Speech-to-text (input transcription) cost of voice sessions: not reported in `response.done`.

## Open questions

- Business tenants: decided 2026-11-18 — same rules for everyone for now (no exemption, SuperAdmin included;
  a platform admin can grant themselves a tier). A business plan comes later.
- Stripe paths (tier checkout, prorated upgrade, scheduled downgrade, Stripe Tax) are unit-tested with a fake
  provider; a Stripe test-mode run is still pending.
