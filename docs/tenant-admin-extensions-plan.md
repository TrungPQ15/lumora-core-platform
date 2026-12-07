# Tenant administration extensions

Started 2026-11-17. Tick an item only after it is implemented and validated. Everything lives in Lumora Core
(`lumora-core-platform`, `lumora-ai-appkit` SDK where agent contracts change, `lumora-core-appkit`); the product only adds
the migration.

## Done in this round

- [x] Model deployment catalog: reasoning effort and token prices (input, cached input, output) per deployment; usage
  cost uses them (cached input at its own rate); one default deployment per type. Migration `AiModelCatalogPricing`.
- [x] Tenant agent settings: each tenant's ordered agent categories (replacing the five fixed categories; existing
  agents keep theirs) and the function tools its agents may call (null = all). Platform admins edit them in
  Tenants > details > Agents. Migration `TenantAgentCategories` (backup taken first).

## 1. Departments (tenant admins, nested)

- Department: tenant, optional parent (same tenant, no cycles), name (unique among siblings), description.
- Members: a user belongs to at most one department per tenant (unique index on `DepartmentMembers (TenantId, UserId)`,
  migration `DepartmentSingleMembership`, which kept the deepest department, then the latest added, before the index).
  Add many members at once from a searchable list; people already in another department are hidden unless "show people
  in other departments" is on, and adding them moves them (`moveFromOtherDepartments`). A member row's menu transfers
  the person (`POST /api/departments/{id}/members/{userId}/transfer`) or removes them.
- Permissions `CAN_VIEW_DEPARTMENT`, `CAN_MANAGE_DEPARTMENT` (new ids; peers told before seeding).
- API `/api/departments` (tree with member counts), create, update (rename, move under another parent), delete (only
  without child departments; members are released), members list (search, paged), add members, remove member,
  member candidates (tenant members not yet in the department, search).
- Web: Departments admin page: tree on the left, the selected department's details and paged member table on the
  right; dialogs for create/edit/move and for adding members (multi-select with search).
- [x] Backend + tests (`DepartmentServiceTests`)  - [x] Web + tests  - [x] E2E
- [x] People lists show departments under the name: "LHMC.LHO | email" (dot-joined path from the top level; several
  departments comma-separated). One shared component, `PersonIdentity` (`@trungpq15/lumora-core-web/features/people`),
  renders every person (users, learners, dashboard, departments, agent members, ontology sharing); the
  `PersonDepartmentsProvider` in the workspace shell batches the lookup (`GET /api/departments/user-paths`) into one
  request per screen. Change the look in that component only. E2E `dev-tools/e2e/ui-review/person-departments.mjs`.
- [x] One department per person + transfer: backend + tests, web, E2E `dev-tools/e2e/ui-review/department-transfer.mjs` (10/10).

## 2. Email templates (platform defaults + tenant overrides)

- Events are defined in code (`user.invited`, `auth.email_verification`), each with its variables (required ones block
  a send when empty), sample data and default content per language (en, vi, ja, ko, zh).
- Template content per event, language and scope (platform default, or one tenant's override): subject, preheader,
  body (HTML inside the shared layout); a draft and the published version; publishing snapshots a version.
- Rendering: `{{variable}}` substitution with HTML escaping, inside the shared layout (tenant name, logo, footer).
  Language: the recipient's language when known, else English. Scope: the tenant override when published, else the
  default.
- Delivery: the existing invitation and verification emails are rendered from the templates (HTML with a text
  alternative). Test send goes through the same SMTP sender; when SMTP is not configured (local), it says so.
- Permissions `CAN_VIEW_EMAIL_TEMPLATE`, `CAN_MANAGE_EMAIL_TEMPLATE` (tenant overrides),
  `CAN_MANAGE_EMAIL_TEMPLATE_DEFAULTS` (platform defaults).
- Web: list (event, languages with status, version, last modified, enabled) and editor (languages sidebar; tabs Content,
  Test & Preview, Version history; save draft, publish, discard; variables click to insert).
- [x] Backend + tests (`EmailTemplateTests`)  - [x] Delivery uses templates (Functions render HTML + text)  - [x] Web + tests  - [x] E2E

## 3. Tenant domains

- A tenant answers on several host names (for example `localhost` and a staging host). Creating a tenant accepts a list
  of host names (first one primary); the list and the details show every host name, not only the primary one.
- [x] Backend + tests  - [x] Web + tests  - [x] E2E

## 4. Tenant logo and user avatar

- Blob layout follows the existing `tenants/{tenantId}/…` structure:
  - tenant logo: `tenants/{tenantId}/branding/logo/{imageId}`
  - user avatar: `users/{userId}/avatar/{imageId}` (users are not tenant-scoped)
  A new upload gets a new image id (so cached URLs change); the previous blob is deleted after the record points at
  the new one.
- PNG, JPEG or WebP, checked by content (not only the extension), at most 1 MB; the browser crops and resizes to a
  square (avatar) or keeps the ratio (logo) before upload.
- API: upload and remove (`PUT`/`DELETE`) for the tenant logo (platform admin) and the signed-in user's own avatar; read
  through the API (`GET`) with cache headers, never a public blob URL.
- [x] Backend + tests (`BrandingImageTests`)  - [x] Web + tests  - [x] E2E

## 5. Email settings and delivery log (SMTP)

Everything Lumora's SMTP sending can honour; no open/click tracking and no delivered/bounced events (SMTP does not
report them).

- **Sender** (per tenant): sender name (empty = workspace name), sender address `local@domain` on a domain the server
  lists in `Email:SenderDomains` (else the server's `Email:From`), reply-to. **Domain records**: for each sender domain
  the SPF, DKIM (`<selector>._domainkey`) and DMARC TXT records to add, checked by a live DNS lookup (DnsClient,
  no cache): verified, not found, different value, could not check, or "ask your mail provider" without a selector.
- **Branding**: show the tenant logo (absolute URL from `Email:PublicApiBaseUrl`), accent colour, support address and
  footer text, placed by the layout.
- **Delivery rules**: log retention (7-730 days, default 90; old rows are deleted as new ones are written), emails per
  minute (default 60; above it the dispatcher returns "rate limited" without logging and the Functions queue retries),
  test mode (every email goes to one address, subject "[Test mode → original]"), only send in the workspace language
  (skips an email with no text in that language; all five languages have built-in text today).
- **Suppression list**: addresses added by hand plus addresses the server refused permanently (SMTP 550/553/551),
  which are added automatically. Suppressed emails are logged as skipped.
- **Layout** (platform, `CAN_MANAGE_EMAIL_TEMPLATE_DEFAULTS`): HTML with slots (`{{body}}` exactly once, plus
  subject, preheader, brand, workspace_name, accent_color, support_email, footer, language), saved as numbered
  versions, restore any version or the built-in layout, preview with the workspace's branding.
- **Delivery log**: every attempt (sent, failed, skipped) with a reason code, filters (status, email, search, dates),
  counts, CSV export (up to 10,000 rows, formula-safe cells); `scope=default` shows platform emails without a tenant.
- One `EmailDispatcher` sends every email (Functions' invitations and verification codes, template test sends).
- Permissions: the email template ones (view, manage, manage defaults). Tables `EmailSettings`, `EmailSuppressions`,
  `EmailLayoutVersions`, `EmailDeliveries` (migration `EmailSettingsAndDeliveries`, additive).
- [x] Backend + tests (`EmailSettingsTests`)  - [x] Web + tests  - [x] E2E `dev-tools/e2e/ui-review/email-settings.mjs`
  (25/25, against `dev-tools/smtp-sink.py`; start the API with `start-api-with-smtp-sink.sh`)

## 6. Billing page: Free vs Premium

- `/billing` shows Free and Premium side by side with a 1 / 6 / 12 month switch (saving against monthly when the
  prices give one), what each plan includes, the current plan marked, and a current-plan strip for subscribers.
  Choosing Premium opens the checkout dialog (period, coupon, card or bank transfer); Stripe subscribers get
  "Manage billing", transfer subscribers "Extend Premium".
- The comparison lists only what the API enforces. Core supplies its lines (agent chat, Help Center); products add
  theirs through `LumoraProduct.billingFeatures`. Lumora Language: course lessons (Free = 1 preview lesson, Premium =
  every lesson, enforced by `LearningAccessService`), the learning space (progress-based on both), XP and leaderboard.
- [x] Web + tests (`billingPlans.test.mjs`)  - [x] E2E `billing-plans.mjs` 22/22, `bank-transfer.mjs` 12/12

## 7. Settings page

Laid out like the earlier product (the user's reference, 2026-11-18): a menu card on the left grouped by what uses the
settings, and one card per area on the right with its title, description and actions, summary cards, and a footer
"Updated {time} by {name}" when known. Each area has a link (`/settings?section=…`); a phone shows the menu as a
scrolling row.

- Personal: Account (profile card, language, theme), Security and sessions, Notifications.
- Platform: Menu (the tenant's menu groups; footer from `GET /api/navigation-layout` `updatedAt`/`updatedByName`),
  Email (sender, branding and sending rules at a glance, with links to the full Email settings page and the delivery
  log), and General for product panels without an area.
- AI: Agents (categories and function tools, agents per feature, archived agents' files).
- The product, headed by `LumoraProduct.name` (Lumora Language: Learning = leaderboard refresh and practice settings).
  Products declare areas with `LumoraProduct.settingsAreas` and put panels in them with `settingsSections[].area`
  (or `"agents"`).
- Only the areas a role may open are listed.
- [x] Web  - [x] E2E `settings-page.mjs` 15/15, `settings-agents.mjs` 8/8

## 8. Privacy Policy and Terms of Use

- Public pages `/privacy` and `/terms` in the reader's language (built-in text in all five languages, version 0),
  with a table of contents; linked from sign-up, accept-invitation and every email footer
  (`Email:PublicWebBaseUrl`, slots `{{privacy_url}}`, `{{terms_url}}`).
- Platform admins (`CAN_MANAGE_LEGAL_DOCUMENTS`, id 87, SuperAdmin) edit each language as a draft at
  `/admin/legal` and publish versions (all languages together; languages without a draft keep their text). A version
  can ask everyone to agree again.
- Agreement is recorded per user, document and version (`LegalAcceptances`): at sign-up and new-account invitation
  (`acceptLegal`), and in a prompt after sign-in for anyone who never agreed or when a newer version asks for it.
  Every existing account sees that prompt once.
- Tables `LegalDocumentDrafts`, `LegalDocumentVersions`, `LegalDocumentTexts`, `LegalAcceptances` (migration
  `LegalDocuments`). The text is a draft: have a lawyer review it before going live.
- [x] Backend + tests (`LegalDocumentTests`)  - [x] Web + tests  - [x] E2E `legal-documents.mjs` 19/19 (clean-up
  `legal-documents-cleanup.sql`)

## 9. Agent settings in Settings, Markdown editor, agents without provisioning

- Settings > Workspace > Agents: the workspace's categories and allowed function tools as chips; people with
  `CAN_MANAGE_AGENT_TOOLS` edit them in a centred dialog (category list, tool list with search). API
  `GET/PUT /api/agent-settings` (current workspace); the platform admin still edits any tenant under Tenants.
- One Markdown field for Core (`MarkdownEditor` in `components/controls`): toolbar (bold, italic, heading, quote,
  code, link, bulleted, numbered and task lists; ⌘/Ctrl+B, I, K), Write / Preview / Split, copy, full screen and a
  character count. Used for agent instructions, help articles, the ontology spec and legal documents.
- Agents run from their prompt and are Ready as soon as they are saved, so the Agents page no longer shows
  provisioning or failed: tabs All / Ready / Published / Archived, "Configure voice agent" only for working agents,
  no "errors while provisioning" figure on the dashboard. The backend enum keeps its old values.
- [x] Web + tests (`markdownFormat.test.mjs`)  - [x] E2E `settings-agents.mjs` 8/8, `markdown-editor.mjs` 14/14

Validation 2026-11-17: Core 680 tests, Language 868, Core web 193, web app 316, typecheck and lint clean. Migration
`TenantAdminExtensions` (additive; backup `db-backups/pre-tenant-admin-extensions-*.dump`). E2E
`dev-tools/e2e/ui-review/tenant-admin-extensions.mjs` 20/20; Member access audit blocks /departments and
/admin/email-templates; earlier suites (tenants, interact, model catalog, tenant agent settings) still pass.
Second round (departments one per person, email settings): Core 689, Language 868, Core web 202, web app 316; E2E
department transfer 10/10, person departments 7/7, email settings 25/25; the Member access audit blocks
/admin/email-settings and /admin/email-deliveries.
Third round (billing, settings, legal documents): Core 693, Language 868, Core web 207, web app 316; E2E legal 19/19,
billing plans 22/22, bank transfer 12/12, settings 11/11, department transfer 10/10, person departments 7/7, email
settings 25/25; the Member access audit also blocks /admin/legal.

Decisions made while building:

- Tenants have an email language (`PreferredLanguage`): emails use it when translated, otherwise English. The email
  verification code has no tenant yet, so it is English.
- Image reads are anonymous but need the exact image version in the URL (an unknown version is 404), so plain image
  tags work without credentials and URLs change on every upload.
- Deleting a tenant stays a soft deactivation (existing behaviour); test tenants are removed with SQL locally.
- Test send is disabled with an explanation when the server has no SMTP settings (`Email:SmtpHost`, `Email:From`).

## 10. Workspace frame: grouped menu, account menu, signing out

- [x] Signing out really leaves: `useSignOut` (auth feature) drops the cached profile, ends the session and reloads
  `/login`. Before, the cached profile restarted the session and the sign-in page sent the person back in. The profile
  page and the legal prompt use the same hook.
- [x] Account menu at the top right, next to the notifications bell (`WorkspaceUserMenu`): avatar, name, email and
  roles, then My profile, Account settings, Security and sessions, Help center and Sign out. The profile block at the
  foot of the sidebar is gone.
- [x] The menu, arranged per tenant (the user chose "Admin sắp xếp cho cả tenant", 2026-11-18): everyday pages flat;
  admin pages under one "Administration" heading; only the groups the tenant sets fold (default: People, AI and
  agents, Email). A group shows where its first page is; a group with one page the viewer may open shows as that page,
  so a member's short menu has no groups. Billing, Help and Settings stay at the foot. Settings > Workspace > Menu
  (permission 88 `CAN_MANAGE_NAVIGATION`, SuperAdmin) edits the groups in a centred dialog (name, pages, add or remove
  groups, restore default). API `GET/PUT /api/navigation-layout` (GET for every signed-in member), table
  `TenantNavigationLayouts` (migration `TenantNavigationLayout`, backup `pre-navigation-layout-20261118125908.dump`).
  Products place entries with `ProductNavItem.section` (`workspace` or `management`).
- E2E `dev-tools/e2e/ui-review/shell-navigation.mjs`: 27/27; `settings-page.mjs` 13/13.

## 11. Forgot password

- [x] "Forgot password?" on sign-in opens `/forgot-password` (email filled in): a 6-digit code by email, then a new
  password (8+ characters, typed twice). The page answers the same for unknown emails. After the reset the account is
  signed out on every device, its email counts as verified, and sign-in opens with the email filled in and a note.
- Built on the email-verification pipeline: the same code table (`EmailVerificationCodes.Purpose`: 0 verification,
  1 password reset; migration `EmailCodePurpose`, backup `pre-email-code-purpose-20261118230714.dump`), lifetime,
  60 s cooldown, 5 attempts, queue and worker; the message names its template (`auth.password_reset`, 5 languages,
  editable in Email templates). API `POST /api/auth/password-reset/request` and `/confirm` (public, rate limited).
- Tests: Core `PasswordResetTests`; E2E `password-reset.mjs` 10/10 (plants a known code in the test DB, restores the
  test account's password).

## Pending verification

- Delivery through a real mail provider (local runs use the SMTP sink), including DKIM signing by that provider and the
  DNS records of a real sender domain.
- The Language product's own emails (if any are added later) need their events added to `EmailTemplateCatalog`.
