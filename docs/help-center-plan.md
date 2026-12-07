# Help Center

Started 2026-11-10. Tick an item only after it is implemented and validated.

## Decisions (product owner, 2026-11-10)

The Help Center lives in the app (not the landing page) and has two parts:
help articles written by admins, and support requests that learners send and
admins answer inside the app. Migration generation and a localhost apply were
authorized.

## Design

### Articles

- Global content, like the curriculum. Fixed categories (no category CRUD):
  Getting started, Learning, AI tutors, Billing, Account, Schools.
- Title, summary and Markdown body are localized (en, vi, ja, zh, ko). English
  or Vietnamese is required to save; publishing needs English and Vietnamese
  complete. Readers get their locale, falling back to English, then Vietnamese.
- Unique slug, sort order, publish/unpublish, optimistic `Version`, audit on
  every write. Search matches title, summary and body of the reader's locale.
- Markdown is rendered with the app's sanitized renderer.

### Support requests

- Tenant-owned: `TenantId` + requester. Learners see only their own requests in
  the current workspace; managers see the current workspace's requests.
- Status: `Open` (waiting for support), `Answered` (waiting for the learner),
  `Closed`. A learner reply reopens to `Open`; a support reply sets `Answered`
  and sends the learner an in-app notification (new `Support` type).
- Messages are plain text (max 5,000 characters), shown escaped.
- The people who handle requests are told (bell and email), a request can be
  given to one person or one department, and each topic can have a default
  owner. See [support-routing-plan.md](support-routing-plan.md).

### Permissions

| Code | Grants | Seeded to |
| --- | --- | --- |
| `CAN_VIEW_HELP_CENTER` | read articles, own requests | SuperAdmin, Member |
| `CAN_MANAGE_HELP_CENTER` | article CRUD, answer and close requests | SuperAdmin |

### API

- `GET /api/help/articles`, `GET /api/help/articles/{slug}`
- `GET/POST /api/help/tickets`, `GET /api/help/tickets/{id}`,
  `POST /api/help/tickets/{id}/messages`, `POST /api/help/tickets/{id}/close`
- `GET/POST /api/admin/help/articles`, `GET/PUT/DELETE /api/admin/help/articles/{id}`
- `GET /api/admin/help/tickets`, `GET /api/admin/help/tickets/{id}`,
  `POST /api/admin/help/tickets/{id}/messages`, `POST /api/admin/help/tickets/{id}/close`

### Web

- `/help`: search, categories, articles; "My requests" tab with a new-request
  dialog. `/help/articles/[slug]`, `/help/requests/[ticketId]`.
- `/admin/help`: Articles (table and localized editor with preview) and
  Requests (queue by status, thread, reply, close).

## Tasks

- [x] Domain, EF configurations, repositories, permissions and seeds
- [x] Article read/admin services, validators, audit
- [x] Ticket learner/support services, notification on reply
- [x] Controllers, routes, tests
- [x] Migration generated and applied to localhost
- [x] Web learner pages and admin pages, five locales
- [ ] Browser check on localhost

## Validation (2026-11-10)

- 8 Help Center service tests pass (locale fallback, accent-insensitive search,
  publish rules, version conflicts, ticket visibility, reply notification,
  reopen, open-ticket limit). `DefaultMemberRoleTests` updated for the new
  Member grant.
- Migration `20261110063927_AddHelpCenter` applied locally after a backup.
- Anonymous calls to Help Center routes return 401.
- Web typecheck and lint clean; all new keys exist in the five locale catalogs.

Decision during implementation: English **and** Vietnamese are required to
publish an article (Japanese, Chinese and Korean fall back to English).

## Pending verification

- Signed-in browser check of `/help`, `/help/requests/[id]`, `/admin/help`.
- Help Center on mobile is built by the mobile session (lumora-language-mobile).
