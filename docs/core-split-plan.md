# Core split plan: Lumora Core and Lumora Language

Working tracker for the user's direction of 2026-11-16. Every product
(Lumora Language now, Lumora ERP later) will be its own repository with its
own database, and the shared platform ("Lumora Core") will be installed as
packages, never handed over as source. Step 1 split the code inside the
existing repositories so Core no longer knows about Language. Step 2 (approved
by the user on 2026-11-16) moved Core to its own repositories,
`lumora-core-platform` (NuGet) and `lumora-core-appkit` (npm), so the product
repositories install packages and hold no Core source.

Check a box only after the work is implemented **and** validated; record the
evidence in the [evidence log](#evidence-log).

## Resume here

- Updated: 2026-11-16
- Status: **done (2026-11-16)**, waiting for the user's review. Deferred items are listed below.
- Blockers: none.

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| CS-D1 | **One database per product.** Lumora Language has its own database and Lumora ERP will have another; products share nothing at runtime. Each product database holds the Core tables (users, tenants, billing, agents, ontology…) next to the product's tables. In code, Core owns `CoreDbContext` (Core entities and configurations); the product's context inherits it and adds its own tables (Language: `AppDBContext : CoreDbContext`, adding the 16 study tables). Migrations stay in the product repository, so the 26 existing migrations and the database are unchanged; when Core changes its tables later, the product updates the Core package, generates a migration (`dotnet ef migrations add`) and applies it; a build check fails when the model has changes without a migration. | Decided by the user (2026-11-16) |
| CS-D2 | Step 1: split inside `lumora-language` and `lumora-language-web`. Step 2: move Core to `lumora-core-platform` (packages `Lumora.Core.*`) and `lumora-core-appkit` (package `@trungpq15/lumora-core-web`); products install them from local folders (`local/packages/nuget`, `local/packages/npm`) until a private feed is approved. No publishing. | Decided by the user (2026-11-16) |
| CS-D3 | **Web Core** = workspace shell, sign-in, agents and chat, ontology, billing, tenants, user management, roles and permissions, audit logs, notifications, help center, settings, profile, AI models, system pages, and the **dashboard as a framework**: the page, its views (administration, personal), the layout, the stat and widget cards, quick actions and the Core widgets (agents, chat agents, recent activity, users, tenants, notifications, plan). Products add their own widgets, stats, quick actions, menu entries, Settings sections and user management tabs through registries. **Web Language** = study, study management, English Lab, learner insights (including the per-user learner dashboard), leaderboard and the Language widgets (learner overview, learning progress, leaderboard, course catalog). | Decided by the user (2026-11-16) |
| CS-D4 | No other session is working in these repositories; no coordination needed. | Confirmed by the user (2026-11-16) |
| CS-D6 | **The Palantir-style architecture stays whole in Core**: ontology language and packs, objects and links, the engine (queries, security policies, indexing), actions and writeback, rule functions, automations, integrations, the agent runtime and its functions, the activity trace. Products never fork it; they extend it only by registering what Core offers: ontology pack templates (data), `System` object types, agent functions, rule functions and notification types. | Decided by the user (2026-11-16) |
| CS-D7 | **Every Core package is private**: never published to a public feed. Publishing to a private feed is a later, separately approved step. | Decided by the user (2026-11-16) |
| CS-D5 | No behaviour change: API routes, contracts, permission IDs and codes, table names and data stay as they are. Core namespaces were renamed to `Lumora.Core.*` in this step (the user asked for best-practice structure; renaming while every file moved anyway costs nothing later). String identifiers stay: the data protection name `Lumora.Language` (passed by the product), logging categories under `Lumora`. | Decided (2026-11-16) |

Out of scope: new repositories, packages, namespace renames, Lumora ERP,
learning several languages.

## Measured coupling (2026-11-16)

Backend (Core code that uses Language code):

- `AppDBContext`: 78 tables, 16 of them study tables.
- `Auth/Repositories/UserRepository.cs` reads `UserProgress` (does the user have learning data).
- `Domain/Features/Shared/Constants/Permissions.cs` (`Learning` group) and the permission seed `AccessControl/Configurations/PermissionConfiguration.cs`.
- `Api/Features/Shared/Startup/TaskManagerApiExtensions.cs` (916 lines; registers everything).
- `Api/Features/Shared/Constants/ApiRoutes.cs` (study routes) and `Agents/Constants/AgentFunctionKeys.cs` (`speakingExaminer`).
- Functions: `LeaderboardRefresh` worker.

Web (Core code that uses Language code):

- `workspaceShell.tsx`: menu entries `/dashboard`, `/english-lab`, `/leaderboard`, `/admin/study`; breadcrumb to `/dashboard`.
- `settingsPage.tsx`: `LeaderboardSchedulePanel`, `StudyLearningSettingsPanel`.
- `userManagement` (Core): `allUsersPanel.tsx`, `userManagementPage.tsx`, `usersViewParams.ts` use the learner tab and link.
- `dashboard` (Core framework): the administration and personal views hard-code the learner overview, learning progress, leaderboard and course catalog cards and the `learning` capability (`dashboardAccess.ts`).
- Shared: learning permission codes, `endpointPaths.ts`, locales (2,969 lines in `en.ts`, about 980 of them for Language).

## Tasks

### Backend (`lumora-language`)

- [x] **B1** Projects `Lumora.Core.Domain`, `Lumora.Core.Application`, `Lumora.Core.Infrastructure`, `Lumora.Core.Api` (controllers loaded with `AddApplicationPart`). Each `Lumora.Language.*` project references its Core project; Core never references Language.
- [x] **B2** Move the Core features (AccessControl, Agents, Attachments, Audit, Auth, Billing, Files, HelpCenter, Notifications, Ontology, System, Tenants, Workspaces, Shared) and the common code (Result, errors, base repository, unit of work, constants, middleware, health) to Core. Study, IntegratedStudy, Learning, ReadingListening, LearnerInsights and Leaderboard stay in Language, with the hosts (API `Program.cs`, Functions).
- [x] **B3** `CoreDbContext` in Core with the Core tables and configurations; `AppDBContext : CoreDbContext` in Language with the study tables. Core repositories depend on `CoreDbContext`. The model snapshot stays the same: a new migration would be empty.
- [x] **B4** Extension points instead of the couplings: a "user still has data in a product" check (Language implements it for `UserProgress`); each part registers its permissions and seed rows (same IDs); Language registers its agent function keys; study route constants move to Language; startup becomes `AddLumoraCore()` + `AddLanguageStudy()`; the leaderboard worker moves to the Language part of Functions.
- [x] **B5** Boundary test: no Core assembly references a Language assembly or type.

### Web (`lumora-language-web`)

- [x] **W1** Folders `src/core/` (`components`, `shared`, Core features) and `src/language/` (Language features, `shared`, `i18n`, `product`); imports rewritten by a script to `@/core/...` and `@/language/...` (the existing `@/` alias, so the test loader needed no change); `app/` (routes) stays as the product's host.
- [x] **W2** Registries in Core, filled by Language: menu entries, Settings sections, user management additions (learner tab and link).
- [x] **W2b** Dashboard framework in Core: a widget registry (id, view, kind `stat` / `widget` / `quickAction`, order, width, required permissions, component); the views lay registered widgets out by width instead of fixed column spans; Core registers its widgets; Language registers its widgets and the `learning` stat; the per-user learner dashboard (`/users/[userId]/dashboard`) moves to Language.
- [x] **W3** Split the learning permission codes, `endpointPaths.ts` and the locales (a Core and a Language bundle in each of the 5 languages, merged at start).
- [x] **W4** Lint rule: `@core` must not import `@language`.

### Validation (one combined pass at the end)

- [x] **V1** Backend build and tests (1,502 before the split); boundary test; empty migration diff (database unchanged). Web typecheck, lint, tests (488 before the split). Live smoke test on localhost without model calls: sign in, chat, ontology, study, study administration, settings, users, leaderboard.

### Step 2: Core as packages (approved 2026-11-16)

- [x] **P1** `lumora-core-platform`: the five `Lumora.Core.*` projects, one version in
  `Directory.Build.props`, `scripts/pack-local.sh`; packages contain only the DLLs.
- [x] **P2** Local NuGet folder feed `local/packages/nuget` (`dev-tools/pack-local-nuget.sh` also
  packs `lumora-ai-platform` and `lumora-identity-platform`, which Core depends on);
  `lumora-language` uses `PackageReference` (`LumoraCoreVersion`, `nuget.config` with source mapping)
  and holds no Core source.
- [x] **P3** `lumora-core-appkit/packages/web` (`@trungpq15/lumora-core-web`): Core web sources,
  self-imports by package name, `tsc` build to `dist` (no source maps), generated `exports`,
  `scripts/pack-local.sh` packing **dist only** to `local/packages/npm`; its own lint config and the
  36 Core-only tests (plus the sidebar half of an accessibility test).
- [x] **P4** `lumora-language-web` installs the tarball, imports `@trungpq15/lumora-core-web/...`,
  Tailwind `@source` for the package; Language tests load Core from the package through the loader.
- [x] **P5** Live smoke test on localhost after the switch (web dev server restarted on the new
  `node_modules`).
- [x] **P6** Core backend tests in `lumora-core-platform/tests/Lumora.Core.Tests` (Core model through
  `CoreTestDbContext`); product tests stay in `lumora-language` (Study, Language permissions and
  routes, the Language host and its migrations, `CoreBoundaryTests`).

## How a product extends Core

Backend (`Program.cs` of the product):

```csharp
builder.Services
    .AddLumoraCore<AppDBContext>(builder.Configuration, builder.Environment, options =>
    {
        options.ApiTitle = "Lumora Language API";
        options.DataProtectionApplicationName = "Lumora.Language"; // never change it once released
    })
    .AddLumoraLanguage(); // product services, AddLumoraPermissionPolicies, AddAgentProductFunction, IUserDataReference
app.UseLumoraCore();
```

- Database: `AppDBContext : CoreDbContext` adds the product tables and calls `HasLanguagePermissions()`
  (`HasPermissionSeed`); every host registers it with `AddLumoraDbContext<AppDBContext>()`.
- Functions host: `AddLumoraCoreFunctions<AppDBContext>(configuration)`; the Core triggers in
  `Lumora.Core.Functions` are indexed by the worker (checked in `functions.metadata`).

Web (`src/language/product/languageProduct.ts`, mounted by `LanguageProductProvider` in the root
layout): `navigation`, `dashboard` (stat blocks, stats, widgets, quick actions), `settingsSections`,
`userManagement` (views, row actions), `messages` (keys declared by augmenting `ProductMessages`) and
`agentFunctions`. See `lumora-language-web/docs/engineering/projectArchitecture.md`.

## Deferred

- Publish the packages to a private feed (GitHub Packages or Azure Artifacts): needs the user's
  approval. Until then products restore from the local folders.
- The `ProductMessages` augmentation makes product keys type-check in Core code too; the lint rule
  catches imports only, so a review keeps Core free of product message keys.
- Pre-existing `dotnet format` whitespace findings in files that only moved (for example
  `RoleService.cs`); the files created or rewritten in this step are clean.

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-16 | B1–B5 | Backup `local/code-backups/pre-core-split-20261116125334`. 651 files moved to `src/Core/Lumora.Core.{Domain,Application,Infrastructure,Api}` with namespaces `Lumora.Core.*`; `Lumora.Core.Functions` from `Common.Functions` plus the three Core triggers. Couplings replaced: `CoreDbContext` (62 tables) with `AppDBContext : CoreDbContext` (16 study tables); `IUserDataReference` (Language: `LearningUserDataReference`); `LanguagePermissions` with `AddLumoraPermissionPolicies` and `HasPermissionSeed` (same IDs and grants); `AgentProductFunctionCatalog` with `AddAgentProductFunction`; `LanguageApiRoutes` (37 routes); `AddLumoraCore<T>()`/`UseLumoraCore()` and `AddLumoraLanguage()`; `AddLumoraDbContext<T>()`; `AddLumoraCoreFunctions<T>()`. `CoreBoundaryTests` (6). `dotnet ef migrations has-pending-model-changes`: "No changes have been made to the model since the last migration". Build clean; tests **1508/1508** (11 skipped, as before). Functions `functions.metadata`: 4 functions, 3 from `Lumora.Core.Functions.dll`. Local API restarted: health ready, Core and Language endpoints answer, `speakingExaminer` still listed in agent mappings, 9 learning permissions on the super admin. |
| 2026-11-16 | W1–W4 | `src/core` and `src/language`; `LumoraProduct` (`@/core/features/product`) with `navigation`, `dashboard`, `settingsSections`, `userManagement`, `messages`, `agentFunctions`; dashboard blocks (`DashboardBlocks`, widths, `@/core/features/dashboard/widgets`); `languageDashboard`; learner dashboard moved to `learnerInsights`; `LanguagePermissionCode`, `languageEndpoints`; locales split (1,057 keys per locale to `src/language/i18n`); ESLint rule: Core may not import `@/language` or `@/app`. Typecheck, lint and `next build` clean; tests **489/489** (488 before, plus the agent-function label test). Live `dev-tools/e2e/core-split-live.mjs` **19/19** (no model calls): menu order, both dashboard views, Settings panels and "Speaking examiner", Users learners tab and row link, Language and Core screens load, no raw message keys, no page errors. |
| 2026-11-16 | P1–P2 | Backup `local/code-backups/pre-core-packages-20261116140824`. `lumora-core-platform` builds on its own; 14 packages in `local/packages/nuget` (5 Core, 9 platform); `Lumora.Core.Application.0.1.0.nupkg` holds only `lib/net10.0/Lumora.Core.Application.dll`. `lumora-language/src` has only `Lumora.Language.*`; build clean; tests **1508/1508** (11 skipped); `has-pending-model-changes`: no changes; `functions.metadata`: 3 functions from `Lumora.Core.Functions.dll` (package). Local API restarted on the package build: health ready, endpoints answer. |
| 2026-11-16 | P3–P4 | `@trungpq15/lumora-core-web` 0.1.0: typecheck clean, 269 JS modules with declarations, 290 export entries, `"use client"` kept; the tarball holds `package/package.json` and `package/dist/**` only. Core repo: lint clean, tests **175/175**. `lumora-language-web`: `node_modules/@trungpq15/lumora-core-web` has `dist` and `package.json` only; typecheck and lint clean; tests **316/316**; `next build` compiled successfully. |
| 2026-11-16 | P5 | Web dev server restarted on the package; `dev-tools/e2e/core-split-live.mjs` **19/19** (menu order, both dashboard views, Settings panels and "Speaking examiner", Users learners tab and row link, Language and Core screens, no raw keys, no page errors); screenshots show the Core components styled (Tailwind `@source` on the package). |
| 2026-11-16 | P6 | 54 test files moved to `lumora-core-platform/tests/Lumora.Core.Tests` (namespaces `Lumora.Core.Tests`, `CoreTestDbContext`, `UserRepository` without product references, bike rental samples, example packs); the migration back-fill test stays in Language (`MigrationBackfillTests`); shared doubles in Language `TestStubs`. Core **640 passed, 7 skipped**; Language **868 passed, 4 skipped**: together 1,508 passed and 11 skipped, the same as before the move (no test lost or duplicated). `phase12-live`/`phase13-live` read the samples from the Core repository. |
