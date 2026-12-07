# Billing emails

Status: **Existing** (2026-12-06). Core sends the subscriber an email when their plan changes or is about to end.
Workspaces edit these emails like every other template (Email › Email templates).

## Emails

| Template key | When | Sent by |
|---|---|---|
| `billing.plan_activated` | Free → a paid tier (bank transfer, Stripe checkout or trial, simulated checkout) | `BillingNotifier` |
| `billing.plan_renewed` | Same tier, later end date (another paid period) | `BillingNotifier` |
| `billing.plan_upgraded` | A higher tier applies now | `BillingNotifier` |
| `billing.plan_change_scheduled` | A tier is booked for the period end (downgrade) | `BillingNotifier` |
| `billing.plan_canceled` | Stripe renewal turned off (cancel at period end) | `BillingNotifier` |
| `billing.payment_failed` | Stripe status becomes `past_due` or `unpaid` | `BillingNotifier` |
| `billing.plan_granted` | An admin set a paid tier or end date by hand | `BillingNotifier` |
| `billing.expiring_soon` | The plan ends within 3 days and does not renew by itself | `billing.send-reminders` job |
| `billing.plan_expired` | The plan ended (on its date, or an admin ended it) | job, or `BillingNotifier` for an admin |

Values: `recipient_name`, `workspace_name`, `tier`, `previous_tier`, `expires_at`, `effective_at` (UTC,
`yyyy-MM-dd HH:mm UTC`) and `billing_url` (the web app's `/billing`). The language is the workspace's preferred
language, falling back to English, as for every Core email.

## How it works

- `BillingEmailRules.Decide` compares a `SubscriptionSnapshot` taken before the change with the subscription after
  it, so a repeated webhook or an unchanged save sends nothing. An admin's change is never worded as a purchase.
- The five places that change a subscription call `IBillingNotifier` **after** their transaction commits:
  `BankTransferService` (SePay webhook), `SubscriptionService.CompletePaymentAsync` (simulated), `RecurringBillingService`
  (checkout confirmation and Stripe webhook), `SubscriptionChangeService` and `SubscriptionGrantService`. The notifier
  never fails the change. The parameter is optional, so tests and products that build these services by hand still
  compile.
- `BillingEmailWorker` (API process, in memory, like the support emails) sends through `IEmailDispatcher`, so the
  workspace's sender, suppression list, rate limit, test mode and delivery log apply. Emails still queued when the
  process stops are lost; the plan change itself is saved.
- `BillingRemindersJob` (`billing.send-reminders`, hourly at minute 15, Job schedule page) finds plans ending in the
  next 3 days that will not renew by themselves (no Stripe subscription, or cancelled) and plans that ended in the last
  3 days. The delivery log says what was already sent, so runs repeat safely and no table was added.
- No database change: `ISubscriptionRepository.ListEndingBetweenAsync` is the only new query.

## Not done

- No in-app (bell) notification for billing yet.
- A delivery-log search matches the recipient by substring, so in one workspace a reminder for `an@x.com` can be
  skipped when `lan@x.com` got one in the same window. Rare; an exact-recipient query would fix it.
- Template names in the web's Email templates and Job schedule pages need the next `@trungpq15/lumora-core-web`
  release; until then the pages show the English names the API sends.

Tests: `tests/Lumora.Core.Tests/BillingNotificationTests.cs`; live check on the Ads API:
`dev-tools/e2e/lumora-ads/billing-emails.mjs`.
