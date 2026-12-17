# Bank transfer (VietQR) payments

Started 2026-11-16. Tick an item only after it is implemented and validated.

## Goal

Next to Stripe card checkout, a learner can pay a plan by bank transfer: Lumora shows a VietQR code with
the exact amount and a unique payment code in the transfer memo; when the money reaches the merchant
account, the bank-feed provider calls Lumora's webhook and the subscription is activated without anyone
checking statements by hand.

## Provider: SePay

SePay reads the merchant's bank account and POSTs every incoming transaction to a webhook.

- Free plan: 0 VND, **50 incoming transactions per month** (more are allowed and billed afterwards).
- Payload (JSON): `id` (int, the dedup key; repeats on retries and replays), `gateway`, `transactionDate`
  (`YYYY-MM-DD HH:mm:ss`, Vietnam time), `accountNumber`, `subAccount`, `code` (payment code SePay
  extracted, or null), `content` (raw memo), `transferType` (`in`/`out`), `transferAmount` (VND, positive),
  `accumulated`, `referenceCode`, `description`.
- Authentication chosen per webhook. Lumora accepts **HMAC-SHA256** (recommended by SePay):
  `X-SePay-Signature: sha256=<hex>` over `{X-SePay-Timestamp}.{raw body}` with the secret key (`whsec_…`),
  and **API Key**: `Authorization: Apikey <key>`. Either one configured is enough (added 2026-12-17).
- Success means HTTP 200/201 **and** body `{"success": true}`, within 8 seconds (one guide says 8, others
  30; plan for 8). With auto-retry on, SePay retries up to 7 times over about 33 minutes.
- Payment code detection is configured in my.sepay.vn: prefix **`LMR`**, suffix 8 characters, letters
  and digits. QR image: `https://vietqr.app/img?acc=…&bank=…&amount=…&des=…&template=compact`.

Sources: developer.sepay.vn (sepay-webhooks: tich-hop-webhook, xac-thuc, xu-ly-loi,
cau-hinh-ma-thanh-toan, tao-qr-va-form-thanh-toan) and sepay.vn/bang-gia.html, read 2026-11-16.

## Decisions

- **One-time payment.** A transfer pays one period of the chosen plan and activates or extends access
  (`SubscriptionEntity.ActivateOrExtend`); it never renews by itself and never starts a trial. It is
  refused while a Stripe subscription is live (manage that one in the card portal instead).
- **Amount in VND** = the quote's first-period USD amount (campaigns and coupons apply exactly as for
  card checkout) × the admin-set rate `BillingSettings.VndPerUsd`, rounded **up** to the next 1,000 VND.
  The amount and code are fixed when the payment is created.
- **Payment code** `LMR` + 8 characters from `ABCDEFGHJKLMNPQRSTUVWXYZ23456789` (no 0/O/1/I), unique
  in `Payments.PaymentCode`. A payment expires after 30 minutes; starting a new one cancels the user's
  earlier pending transfer and releases its promotion reservation.
- **Matching** (webhook): `transferType` must be `in`, the account must be the configured one, the code is
  SePay's `code` or the first `LMR` + 8 match in `content`. Paid amount ≥ expected → payment
  `Succeeded`, subscription extended, promotion redeemed, audit logged. A late transfer for an expired
  but still pending payment is honoured (the money arrived). Less than expected → receipt `Underpaid`,
  payment stays pending for support. Unknown code → receipt `Unmatched`.
- **Every webhook transaction is stored** in `BankTransferReceipts` (unique provider transaction id), so
  retries and replays are idempotent and unmatched money can be reconciled. The webhook answers
  `{"success": true}` for processed, duplicate, unmatched and outgoing transactions (nothing to retry) and
  401 for a wrong key.
- **Configuration** (`Billing:BankTransfer`): `BankName` (VietQR short name), `AccountNumber`,
  `AccountHolder`, `WebhookSigningSecret` (SePay's HMAC secret key) and/or `WebhookApiKey` (secrets, never
  committed, at least 16 characters), `CodePrefix` (`LMR`), `ExpiryMinutes` (30). A signed delivery's timestamp
  must be within a day of now; replays inside that window are harmless because each transaction is stored once.
  The webhook reads the raw body, since the signature covers it byte for byte.
  Admins switch the method on and set the rate in Pricing & promotions; it is offered only when the
  configuration is complete **and** the admin switch is on.
- Learners see the QR, amount, account and memo with copy buttons and a countdown; the page polls the
  payment every 3 seconds and confirms as soon as the webhook lands.

## Work

- [x] Domain: `PaymentEntity` method, code, expiry, redemption and provider transaction; `BankTransferReceiptEntity`; `BillingSettings.BankTransferEnabled` and `VndPerUsd`
- [x] Infrastructure: EF configuration, repositories, unique indexes
- [x] Application: `BankTransferService` (start, get, cancel, webhook), options, errors, validators
- [x] API: learner endpoints under `/api/subscriptions/bank-transfers`, anonymous SePay webhook, admin settings fields
- [x] Product migration in `lumora-ads` (`20261116164417_BillingBankTransfer`, peers told first; applied to the local database only)
- [x] Web: payment method choice on Billing, transfer dialog with QR, countdown and polling; admin switch and rate
- [x] Tests: Core unit tests for matching, amounts, idempotency and auth (`BankTransferServiceTests`); web tests; live E2E with a simulated webhook (`dev-tools/e2e/ui-review/bank-transfer.mjs`, 11/11 on 2026-11-17)
- [x] Reconciliation view: Pricing & promotions > Bank transfers lists every receipt (newest first, 20 per page)
  with tabs All / Needs review (underpaid, unknown code, paid twice, closed payment) / Activated / Ignored,
  search over code, memo, bank reference and payer email, and a detail dialog that says what to do.
  `GET /api/admin/billing/bank-transfer-receipts` (`Billing.Manage`); no schema change. Tests:
  `BankTransferReceiptServiceTests`, web `bankTransferReceipts.test.mjs`, E2E
  `dev-tools/e2e/ui-review/transfer-receipts.mjs` (12/12 on 2026-11-17).

## Pending verification

- A real transfer through SePay (needs the owner's SePay account, bank link and webhook; local tests simulate the webhook).
- Refunds and settling stay manual (in the bank app); the view does not mark a receipt as handled. Add a
  "handled" state (needs a migration) if the volume makes that necessary.

## Going live (owner)

1. Create a SePay account, link the bank account, set the payment code structure (`LMR`, 8, letters and digits).
2. Add a webhook to `https://<api-host>/api/billing/bank-transfer/webhook`, type "money in", JSON,
   "used for payment verification", "only when a payment code exists" filtered to `LMR`, authentication
   HMAC-SHA256 (or API Key), auto-retry on.
3. Put the account details and the secret key (`Billing--BankTransfer--WebhookSigningSecret`, or
   `Billing--BankTransfer--WebhookApiKey` for API Key) in Key Vault, then restart the API.
4. Turn the method on and set the rate in Pricing & promotions.
