# Pricing, promotions and trial management

Started 2026-11-10. Tick an item only after it is implemented and validated.

## Decisions (product owner, 2026-11-10)

- Admins manage the price of each plan, enable or disable a plan, run
  **time-limited campaigns** (automatic percentage discount) and **coupon codes**.
- A discount applies to the **first billing period only**; renewals charge the
  plan's regular price.
- Trial uses **Stripe trials with a card**: the learner enters a card, gets
  N free days, then Stripe charges the (possibly discounted) first period.
- Migration generation and a localhost apply were authorized; staging and
  production are untouched.

## Design

### Data

| Table | Purpose |
| --- | --- |
| `BillingSettings` (singleton, optimistic `Version`) | Price and enabled flag for 1, 6 and 12 months; trial enabled flag and days |
| `BillingPromotions` | Campaign or coupon: name, code (coupons), percent 1–90, plans it applies to, start/end, optional redemption cap, active flag, `Version` |
| `BillingPromotionRedemptions` | One row per checkout that used a promotion: pending until the checkout completes, then redeemed; counts toward the cap and enforces one use per account |
| `Subscriptions.TrialUsedAt` | A trial is granted once per account |

Prices are global because a subscription is account-wide. `SubscriptionPlans`
constants remain the seeded defaults and the legacy simulation price.

### Pricing rules

- Regular price comes from `BillingSettings`. A campaign applies automatically
  while active (`StartsAt <= now < EndsAt`) to its plans; with several, the
  largest discount wins.
- A coupon is checked server-side (active, in its window, plan matches, cap not
  reached, not used before by this account). Coupon and campaign do not stack:
  the larger discount applies, and the quote says which one.
- Discounted amount = regular × (100 − percent) / 100, rounded to cents. The
  price floor is $5 and the maximum discount 90%, so a charge never falls below
  Stripe's $0.50 minimum.
- Trial: offered when enabled and the account never had a Stripe subscription,
  a trial or paid access.

### Stripe

- The recurring price is created inline at the regular amount (unchanged
  approach). Existing subscriptions keep the price they were created with.
- A discount is a Stripe coupon with a fixed `amount_off` in cents (no
  rounding mismatch). It uses `duration=once` without a trial and
  `duration=repeating` for the plan's months with a trial, so it covers the
  first paid invoice but never the renewal. Coupon IDs are deterministic and
  reused.
- The subscription metadata records the expected recurring amount, first
  amount, trial days and redemption ID. Only Lumora's secret key can write it.
- Access is granted when the latest invoice is paid and equals the recurring or
  expected first amount, or when the subscription is `trialing` with a paid
  $0 invoice (access until trial end). The price no longer has to match the
  current catalog.

### API

| Route | Permission |
| --- | --- |
| `GET /api/public/pricing` (anonymous; plans, active campaigns, trial days; no coupons) | public allowlist |
| `GET /api/subscriptions/plans` (now with discount and trial fields) | `CAN_VIEW_BILLING` |
| `POST /api/subscriptions/quote` | `CAN_VIEW_BILLING` |
| `POST /api/subscriptions/checkout` (optional `couponCode`) | `CAN_CREATE_SUBSCRIPTION` |
| `GET/PUT /api/admin/billing/settings` | `CAN_MANAGE_BILLING` (existing, SuperAdmin) |
| `GET/POST /api/admin/billing/promotions`, `PUT/DELETE /api/admin/billing/promotions/{id}` | `CAN_MANAGE_BILLING` |

Every admin write is audited. A promotion with redemptions cannot be deleted;
deactivate it instead. Percent and code are immutable after creation.

## Tasks

- [x] Domain entities, EF configurations, repositories
- [x] Pricing service (catalog, quote, campaign/coupon resolution)
- [x] Admin settings and promotions services, validators, audit
- [x] Checkout with coupon, trial and redemption; Stripe coupon and metadata
- [x] Synchronization accepts discounted first invoice and trial
- [x] Controllers, routes, public pricing endpoint, permission allowlist test
- [x] Unit tests for pricing, checkout and synchronization
- [x] Migration generated, reviewed and applied to localhost after a backup
- [x] Web: admin `/admin/billing` (plans & trial, campaigns, coupons)
- [x] Web: billing page shows discount, trial and coupon input
- [ ] Browser check on localhost with Stripe test mode

## Validation (2026-11-10)

- Backend: solution build clean; full suite 1321 passed, 5 failed outside this
  work (4 `PublicTenantSignupTests` after an Auth change elsewhere, 1 existing
  Development logging-threshold test). Billing/permission subset: 47 passed.
- Migration `20261110063122_AddBillingCatalogAndPromotions` applied to the local
  `lumora-language-db-dev` after a `pg_dump` backup; additive only.
- Live API: `GET /api/public/pricing` returns seeded prices; a temporary
  15% six-month campaign showed 300 → 255 and was deleted; protected billing
  and admin routes return 401 anonymously.
- Web: typecheck and lint clean; billing tests pass (new coupon/quote and
  promotion-form tests).

## Pending verification

- Signed-in browser check of `/admin/billing` and the `/billing` coupon/trial
  flow, including a Stripe test-mode checkout with a coupon and with a trial
  (needs the local test account).
- Stripe behaviour of the repeating coupon with a trial on a real test clock.
- Mobile app: billing stays read-only (store rules); `trialing` status display
  is owned by the mobile session.

## Public pricing for the marketing site (2026-11-30)

`GET /api/public/pricing` also returns `tiers` (Free and every tier on sale:
monthly price, usage multiples of Pro, periods with live campaigns) and
`sessionWindowHours`. `plans` (Pro's periods) stays for older readers. Still
anonymous, GET only, 60 requests a minute per address, cached five minutes; it
returns no coupon, model budget, account or tenant data (covered by
`BillingPricingTests`). Checked locally: POST, PUT and DELETE answer 405 and the
limit answers 429.

