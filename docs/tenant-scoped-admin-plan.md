# Tenant-scoped administration

Source: the owner on 2026-12-04. Billing, legal documents, help articles and jobs are still administered once for the
whole platform. The owner wants each tenant administered on its own, so that a tenant such as "Lumora Ads" can sell its
own plan at its own price, publish its own Terms of Use and Privacy Policy, and run its own jobs, while other tenants
are unaffected. Language's learning content stays platform-wide.

Status (2026-12-04): the owner asked for **billing and legal documents first**; help articles and jobs later. TA-D1, TA-D2,
TA-D3 and TA-D5 taken as recommended. Backend B1–B4 and B8 are built (Core tests and Language tests pass, migration
`TenantScopedBillingAndLegal` applied locally). Web W1–W3 for billing and legal are next.

This reverses part of **TR-D1** in [tenant-roles-plan.md](tenant-roles-plan.md), which made jobs, legal documents and
billing administration platform permissions.

## What is there (2026-12-04)

Entities in `Lumora.Core.Domain` without a tenant (Agents and Ontology not listed):

| Area | Entity | Today | Effect |
| --- | --- | --- | --- |
| Billing | `BillingSettingsEntity` | One row (`SingletonId`) | One price list, one set of billing periods, chat limits and tax for every tenant |
| Billing | `BillingPromotionEntity` | Global | A promotion applies in every tenant |
| Billing | `SubscriptionEntity` | Per account (`UserId`); `BillingTenantId` only records where it was bought | **Pro bought in one tenant counts in every tenant** |
| Billing | `UsageWindowEntity` | Per account | Chat allowance is shared across tenants |
| Billing | `BankTransferReceiptEntity` | Global inbox | SePay receipts; matched to a payment (payments have `TenantId`) |
| Legal | `LegalDocument*`, acceptance | Global documents; acceptance per account | One Terms of Use and Privacy Policy for everyone |
| Help center | `HelpArticleEntity` | Global | One set of articles (tickets and routing are already per tenant) |
| Jobs | `JobScheduleEntities` | Global (`SingletonId` settings) | One schedule list; jobs act on all tenants |

Already per tenant: roles, users and invitations, departments, audit log, data lifecycle (retention), email settings,
email templates (custom), email campaigns, files, notifications, support tickets and routing, navigation layout,
branding, payments.

## Proposed model

**Platform default, tenant override.** Every setting that becomes per tenant keeps today's row as the platform default.
A tenant has no row of its own until someone saves one; until then it uses the default. Existing tenants therefore keep
today's behaviour with no data copied, and a new override changes only that tenant.

| Area | Proposal |
| --- | --- |
| Billing settings | `TenantBillingSettings (TenantId, …)` with the same fields as `BillingSettingsEntity` plus currency; resolver returns the tenant row, else the default. Includes which tiers are on sale, prices, periods, chat limits, tax, bank transfer on/off |
| Promotions | `TenantId` (null = platform-wide); a tenant sees platform-wide promotions only if its settings allow it |
| Subscriptions | Scoped to **(account, tenant)**: `BillingTenantId` becomes the required `TenantId`; entitlement and chat limits read the subscription of the current tenant (`X-Tenant-Id`) |
| Chat usage windows | Per (account, tenant), following the subscription |
| Bank transfer receipts | Stay one inbox (one SePay account); matching by payment code already leads to a tenant's payment |
| Legal documents | Documents and versions get `TenantId` (null = platform default); acceptance becomes per (account, tenant, kind, version); sign-up and the acceptance prompt use the current tenant's documents |
| Help articles | `TenantId` (null = platform-wide); a tenant shows its own articles plus the platform-wide ones it has not hidden |
| Jobs | Split by kind: **platform jobs** (retention purge, email sender, usage windows, …) stay global and platform-only; **tenant jobs** (work on one tenant's data, e.g. a tenant's campaign sends, later Lumora Ads' daily writes) get a schedule per tenant, shown on that tenant's Jobs page |
| Learning content (Language) | Unchanged, platform-wide |

## Decisions to take

- **TA-D1 Who edits a tenant's settings.** Option A: only platform administrators (the owner chooses the tenant in the
  admin pages); tenant owners see but cannot change prices or legal text. Option B: the tenant's Owner/Admin edits its
  own settings with new tenant permissions. *Recommended: A now* (a customer must not set its own price); B can be
  added later per area.
- **TA-D2 Existing subscriptions.** When subscriptions become per tenant, each existing one moves to its
  `BillingTenantId`, else the account's default tenant. An account that used Pro in several tenants keeps it only
  there. *Recommended: yes, after listing the affected accounts before the migration.*
- **TA-D3 Legal acceptance.** After the move, existing acceptances count for the platform default documents. A tenant
  that publishes its own documents asks its members to accept them on their next visit. *Recommended: yes.*
- **TA-D4 Jobs split.** Which existing jobs are tenant jobs. *Recommended: list every registered `AddLumoraJob` and
  mark each; only those that touch one tenant's data become tenant jobs.*
- **TA-D5 Stripe.** Card payments use one Stripe account with price IDs; per-tenant prices would need per-tenant
  Stripe prices. *Recommended: per-tenant prices apply to bank transfer; card payment stays on the platform price list
  until needed.*

## Steps (to tick when built and validated)

Backend (`lumora-core-platform`, migration in `lumora-language`):

- [x] B1 Billing settings per tenant with default fallback; resolver used by every billing read
- [x] B2 Subscriptions per (account, tenant); entitlement and chat limits by current tenant (usage windows stay per
      account: the tier and allowance come from the current tenant)
- [x] B3 Promotions with optional tenant
- [x] B4 Legal documents and acceptance per tenant with default fallback
- [ ] B5 Help articles with optional tenant
- [ ] B6 Jobs: platform/tenant kind, per-tenant schedules for tenant jobs
- [ ] B7 Permissions per TA-D1; audit entries name the tenant
- [x] B8 Migration (backup first, coordinate with other sessions) and data move per TA-D2/TA-D3 (billing and legal)

Web (`lumora-core-appkit`):

- [ ] W1 Admin billing, legal, help and jobs pages work on the current tenant (tenant name shown; "Using the platform
      default" with "Customise for this tenant" and "Back to default")
- [ ] W2 Sign-up, acceptance prompt, pricing and checkout read the current tenant
- [ ] W3 Messages in all five locales

Validation: Core and product tests, web typecheck/lint/tests, migration has no pending model changes, and a live check
with two tenants (different price, legal text and help article; Pro bought in one tenant does not unlock chat in the
other).
