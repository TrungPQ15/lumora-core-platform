# Phase 23: Ontologies read databases directly; packs inherit; agents use several packs

Source: the user on 2026-11-25. They want questions like "how many users does the app have?" or "how much did orders
total this month?" answered from the ontology, without a hand-written function per question, for Lumora Language now and
LumoraERP later. Agreed in the discussion:

- The model never writes SQL. It writes a structured `objects.query` request. The engine builds the SQL from the pack's
  mapping and adds the tenant, the caller's permissions and the limits.
- The R2RML mapping (Phase 12) says which table or `SELECT` each object type reads. Lumora can generate it from the
  database schema; a person chooses the tables and edits the names and descriptions.
- Core describes Core's tables once (`.ttl` + `.r2rml.ttl` shipped in the package). A product imports it and adds its own
  tables (`owl:imports`).
- The safety rails below are decisions, not options.
- MCP for outside apps comes later.

Status: **built and checked end to end (2026-11-25)**; MCP for outside apps is later (P23-D8).

## What exists

| Piece | State before this phase |
| --- | --- |
| `Sql` bindings (`SqlSources`: query, key columns; mappings with `SourceName`) | Built by the Phase 12 converter from R2RML; validated; used for lineage only. `objects.query` answers "Sql sources are not connected yet" |
| Backing sources File, Native, External, System | Readable through `objects.query`; System = six Core adapters (agents, threads, messages, files, knowledgeFiles, runs) |
| Packs | One pack per agent (`Agents.OntologyPackId`); packs cannot use another pack's types |

## Decisions

- **P23-D1: Sql bindings are read live.** A binding's `Source` names a database configured in `OntologyDatabases:{name}`
  (`ConnectionString`, `Shared`, `TenantIds`, `Description`). PostgreSQL only. The engine composes
  `SELECT … FROM (<mapping query>) s0 [LEFT JOIN (<query i>) si ON key columns] WHERE … ORDER BY … LIMIT …` with
  parameters for every value; count, sum, average, min and max (with group by, top 50 groups) run in the database. Every
  column is cast for comparison by the property's kind (text, numeric, timestamp, boolean). Composite keys are joined with
  `/` as in Phase 12.
- **P23-D2: Safety rails.**
  1. The model's values only reach SQL as parameters; property and column names come from the published mapping, never
     from the request.
  2. Mapping queries are checked on import, save, publish and every read: one statement, starting with `SELECT` or `WITH`,
     no `;`, no comments or dollar quoting, none of the write, DDL or admin keywords (`INTO`, `set_config`, `dblink`…), no
     `pg_` functions, at most 50,000 characters (the Phase 12 limit).
  3. Every read runs in a `READ ONLY` transaction with `statement_timeout` 5 seconds and at most 2,000 rows read.
  4. The connection's database login should only have `SELECT` (on a replica in production). The local setup creates such
     a role. This is the rail that holds if the code has a bug.
  5. A `Shared` database (the product's own database, where every tenant's rows live) can only be used by system packs
     (P23-D4). Each of its Sql sources names a tenant column (`lumora:tenantColumn`), and the engine always adds
     `tenant = @tenant`; reference tables without tenants say `lumora:global true`.
  6. Other databases belong to the tenants listed in `TenantIds`; no other tenant can bind or read them.
  7. Connection strings live in configuration (Key Vault in production, user secrets or environment variables in
     development), never in a form or the database. The ontology pages show connection names only.
  8. Object security policies (rows, restricted properties) and pack access (Viewer) apply as for every other source.
- **P23-D3: Generate a pack from a database.** For a tenant's own database (not `Shared`), Lumora reads the schema
  (`information_schema`: tables, columns, types, primary and foreign keys), the administrator chooses tables, and Lumora
  creates a draft pack: one object type per table, one property per column (types mapped), the primary key, a title
  (a name/title column, else the key), one-to-many links from foreign keys, Sql bindings. Columns whose names suggest
  secrets (password, hash, token, secret, salt) are left out. The administrator renames and describes in the editor, then
  publishes. Publishing a pack with Sql bindings first probes each query (`LIMIT 0`) and reports missing tables or
  columns.
- **P23-D4: System packs ship with the code.** An extension point `AddLumoraOntologyPack(apiName, model.ttl,
  mapping.r2rml.ttl)` registers a pack converted from Turtle at start. Core ships `lumora_core` (members, departments,
  department memberships, invitations); Lumora Language ships `lumora_language` (courses, XP entries, study attempts),
  which imports `lumora_core`. Each tenant gets the system packs as read-only packs (`SystemKey`), published again
  whenever the shipped content changes. Ontology managers (`CAN_MANAGE_ONTOLOGY`) see them; owners can share them like any
  pack. They cannot be edited, archived or published by hand.
- **P23-D5: Packs import packs.** A version lists the packs it imports (`imports`, API names; `owl:imports` in Turtle).
  The latest published version of each is used. Imported object types, links, value types, interfaces and bindings can be
  read, followed and linked to from the importing pack; they cannot be edited, and actions and automations cannot change
  them. A name used by two different packs is an error; the same pack imported twice is read once. At most 5 imports,
  3 levels deep, no cycles. Reading an imported type needs Viewer on the pack it comes from.
- **P23-D6: An agent uses several packs.** (Superseded by [Phase 25](phase-25-plan.md): no main pack.) Besides its main pack, an agent can read up to 5 more published packs (their
  object types and links, with their imports). Actions, functions and the operational spec come from the main pack. Two
  packs that define the same name differently cannot be combined.
- **P23-D7: Mappings follow migrations.** Core and each product test that every table and column named in their shipped
  mappings exists in their EF model, so a migration that renames a column fails the build, not the agent.
- **P23-D8 (later):** an MCP endpoint that exposes the same objects and actions to outside apps.

## Tasks

- [x] Core engine: `OntologySqlComposer` (parameterized SQL, typed casts, joins on key columns, aggregates in SQL),
  `OntologySqlQueryCheck`, `IOntologySqlReader` (Npgsql, `READ ONLY`, 5 s `statement_timeout`, UTC, 2,000 rows),
  `OntologyDatabaseOptions` / `IOntologyDatabaseCatalog` (`OntologyDatabases:{name}`), the Sql branch of `objects.query`
  with the tenant filter and pack access; actions cannot write Sql types; bindings gained `tenantField` and `global`.
- [x] Core composition: `Imports` on versions and in the file format, `OntologyModelComposer` (origin pack per type,
  conflicts, cycles, depth 3, at most 5), used by the object service, the agent context, validation and publish; actions
  and automations cannot change imported types; `OntologyObjectScope.TypePacks`.
- [x] Core system packs: `AddLumoraOntologyPack`, `OntologySystemPackCatalog`, `OntologySystemPackSync` (on listing),
  `OntologyPacks.SystemKey`, read-only guard (`SystemPackReadOnly`); `lumora_core` (Member, Department,
  DepartmentMembership, Invitation) embedded in Infrastructure; the Turtle converter reads `owl:imports`,
  `lumora:database`, `lumora:tenantColumn`, `lumora:global` and links to imported classes.
- [x] Core database tools: `GET /api/ontology/databases`, `GET /api/ontology/databases/{name}/schema` (keys from
  `pg_constraint`, because `information_schema` hides constraints of tables the read-only login does not own),
  `POST /api/ontology/databases/packs` (`OntologyDatabasePackService.Generate`: secret-looking columns left out, link
  names kept apart from properties and from each other); publish probes each own Sql query with `LIMIT 0`.
- [x] Core agents: `Agents.OntologyExtraPackIds` (at most 5, checked for access, publication and conflicts), kept in agent
  versions; the runtime combines them with the main pack.
- [x] Product: `lumora_language` (Course global, XpEntry, StudyAttempt, linked to `lumora_core` Member) registered in
  `AddLumoraLanguage`; migration `20261125054611_Phase23OntologyDatabases` (peer told first; backup
  `local/db-backups/pre-phase23-ontology-databases-20261125124101.dump`); local setup in `dev-tools/ontology-db`
  (`lumora_ontology_reader` with column-level `SELECT` on the app tables the packs read, the made-up bike rental database,
  user secrets `OntologyDatabases:app` Shared and `OntologyDatabases:bikes` for the Lumora tenant).
- [x] SDK and web: system pack badge and read-only pack page, Imported ontologies section on a draft, "From a database"
  dialog, the agent's "More ontologies to read", messages in five languages.
- [x] Tests: Core 883 passed, 7 skipped (`Phase23Tests`: query check, SQL composition, shipped pack conversion,
  mappings vs the EF model, system pack sync and read-only guard, imports and conflicts, agent extra packs, live Sql reads
  through fakes, schema to draft); product 870 (`Phase23LanguageOntologyTests`: both shipped packs vs the product's EF
  model); web 248; SDK and web typecheck and lint clean; `lumora-language-web` typecheck clean.
- [x] End to end (`dev-tools/e2e/phase23-live.mjs`, 35/35, one `gpt-5.6-luna` turn): shipped packs per tenant and
  read-only; Member count, group by, filter, injection attempt, computed invitation status, global courses, tenant XP sum
  and the member → XP link across the import, all equal to SQL; bikes schema with the secret column marked; a seven-table
  draft published after the probe; live trip count, payment sum, station → bikes; a writing mapping refused; a tenant pack
  refused the shared app database; the reader login cannot select password hashes; an importing pack reads members; a
  conflicting import blocked; the browser list, dialog, read-only pack and the agent's extra pack; the agent answered
  "Members: 63, bike trips: 60" with two `objects.query` calls; no page errors. Screenshots `phase23-*.png` in `dev-tools/e2e`.

## Follow-up (2026-11-25): the Ontology pages, rebuilt for people who are not data engineers

The owner could not understand the Ontology area (four area tabs, ten sections per ontology, jargon) and saw a wrong
answer ("62 active users"). Audit and fixes:

- [x] `lumora_core` Member status combines the account (`User.IsActive`) with the membership: Active, Invited, Suspended,
  Removed or Disabled; `account_active` added; the reader login got the one extra column. 12 active, as the People page.
  The shipped packs have readable English and Vietnamese names.
- [x] The list has no Objects/Actions/Automations tabs; archived ontologies are behind "Show archived"; the 42 archived E2E
  packs were deleted from the local database.
- [x] One page per ontology with four tabs: Overview (what it is, status and the next step: publish, validate, discard,
  start a draft; the agents that read it, from the new `GET /api/ontology/packs/{id}/agents`; what agents can answer
  about; where the data comes from), Data (records with names in the reader's language, the title as the link, hidden key
  columns left out), Structure (data types, fields, links, value lists, diagram) and Advanced (versions, row and field
  access, actions, automations with Integrations, data sources, functions and spec). Lumora packs show only the first
  three. `/ontology/objects|actions|automations` and older chat citations forward to the matching tab.
- [x] The agent's box is "Data this agent can read": main ontology, version, what each chosen ontology lets the agent
  answer, "Also read" with the same preview, a warning with a one-click fix when Object query is off, and a note on who
  sees the data in chat.
- [x] Checks: Core 883, product 870, web 248, typecheck and lint clean; `dev-tools/e2e/ontology-redesign-live.mjs` 15/15
  and `phase23-live.mjs` 32/32 before its model turn (screenshots in `dev-tools/e2e/ui-review/ontology-redesign`).

## Follow-up (2026-11-25): Lumora's own data, pack by pack

The owner: "Core has much more than four types." Agreed split, one pack per area so each can be shared with the people
who need it (an agent reads up to five more):

| Pack | Data types |
| --- | --- |
| `lumora_core` Lumora people | Member, Department, DepartmentMembership, Invitation, Role (shared rows), RoleAssignment |
| `lumora_billing` | Subscription (tier, active now: premium = active Pro, Max or Ultra), Payment, Promotion (shared rows), PromotionRedemption |
| `lumora_ai` | AgentCategory, Agent, ChatSession (counts only), AgentRun, AiUsage (cost), KnowledgeFile, EvaluationRun |
| `lumora_support` | SupportTicket, HelpArticle (shared rows) |
| `lumora_operations` | EmailDelivery, Notification (per person) |
| `lumora_language` Lumora learning | Course, Level, Unit, Lesson, Workbook, GrammarTopic, Exercise (shared catalog); LearningProgress, StudyPath, StudyLesson, StudyAttempt, PlacementAttempt, ReadingListeningLesson, ReadingListeningAttempt, IntegratedLevel, IntegratedUnit, IntegratedAttempt, SpeakingAttempt, WritingAttempt, XpEntry, XpStreak |

- Never mapped: password hashes, tokens and codes, two-factor data, chat and ticket message contents, agent instructions,
  exercise answers, submitted writing, memories, audit logs. A Core test fails if a mapping reads one of them.
- `OntologySystemPackRegistration.PersonalRows`: per-person types (learning records, notifications) carry a row policy:
  a Viewer sees only their own rows; Editors, Owners and ontology managers see all.
- The Turtle files are written by `dev-tools/ontology-db/gen_system_packs.py` (one compact description per type); the
  read-only login's column grants by `gen_grants.py` from the mappings (43 tables).
- Fixed on the way: an extra pack that imports the main pack (every Core pack imports `lumora_core`) was reported as a
  name conflict; the main pack's own names now carry its ID (test `An_extra_pack_may_import_the_main_pack`).
- Checks: Core 884, product 870; `dev-tools/e2e/phase23-packs-live.mjs`: every data type of the six packs answers;
  premium members, revenue, AI cost, the busiest agent, open requests, emails, role counts and lessons equal SQL; luna
  answers three admin questions and, asked by a learner the learning pack is shared with, counts only the learner's XP.
  A plain member cannot open the Ontology pages or API (by design); they reach their data through agents.

## Pending verification

| Item | Needs |
| --- | --- |
| Production databases | A read-only login (on a replica) per database and its connection string in Key Vault (`OntologyDatabases--{name}--ConnectionString`); nothing was created in Azure |
| Large tables | Filters cast columns to text or numeric for comparison, which can skip indexes on big tables; measure on real data and add typed comparisons or indexes where needed |
| MCP endpoint for outside apps (P23-D8) | Later phase |
