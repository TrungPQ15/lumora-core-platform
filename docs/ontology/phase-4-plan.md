# Phase 4 plan: Ontology Engine reads

Working tracker for roadmap Phase 4. Check a box only after the work is
implemented **and** its validation passed; record evidence in the
[evidence log](#evidence-log). Anything left unfixed or untested goes to the
roadmap's [Phase 7](roadmap.md#phase-7-hardening) list.

## Resume here

- Updated: 2026-11-11
- Current task: none; Phase 4 is complete.
- Next action: Phase 5 (actions and writeback) after review. Deferred items
  are in the roadmap's Phase 7.
- Blockers: none.

## Goal

An editor uploads the workbook a pack's datasource bindings name (for
example `estimates_2026.xlsx`). Its sheets are parsed and mapped into
objects. An agent scoped to the pack answers "What is the win rate of the
Tokyo 1 office?" by calling `objects.query`; the activity trace shows the
query, the answer cites the objects, and a user without access to the
pack's workspace gets an explicit refusal instead of data. In the web app,
authors browse objects per type, filter them and follow links.

### In scope

- Tabular reader in `lumora-ai-platform` (`.xlsx`, `.csv`), bounded.
- Ontology source files per pack, stored in private Blob Storage, indexed
  into an object store with per-row error reporting.
- `System` adapters for `agents`, `threads`, `messages`, `files`,
  `knowledgeFiles` and `runs`, enforcing the owning feature's visibility.
- Object read service: get, query (filters, sort, limit, projection),
  aggregate (count, sum, average, min, max, group by), traverse a link.
- Link types gain an optional `foreignKeyProperty` so one-to-one and
  one-to-many links can be traversed.
- `objects.query` ontology function with object citations.
- REST API, SDK, and web views: data sources tab and object browser.

### Out of scope

- Writing objects (Phase 5 actions); `Native` objects are read if present.
- Many-to-many traversal (needs a join source) and `External` sources.
- Object security policies (row-level rules beyond workspace access).

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P4-D1 | **Object store**: `OntologyObjects` rows keyed by tenant, pack, object type and primary key, with typed values in `Properties` (jsonb), a title, and the source file. Objects belong to the pack, not a version; indexing uses the latest published version's bindings. Publishing a version re-indexes the pack's files. | Agreed |
| P4-D2 | **Source files**: `OntologySourceFiles` per pack (name must match a binding's `source`), up to 10 MiB, stored in private Blob Storage at `{tenantId}/workspaces/{workspaceId}/ontology/{packId}/sources/{fileId}/{contentHash}/{safeName}`. Upload goes through the API and is indexed synchronously within bounds (50,000 rows per sheet, 200 columns, 4,000 characters per cell); the Service Bus worker path stays for knowledge files. | Agreed (delegated; reversible) |
| P4-D3 | **Values** are converted by the property's base type (value types resolve to their base type); Excel date serials become ISO dates. Invalid or missing primary keys and conversion failures skip the row and are reported (first 100 errors). Duplicate primary keys keep the first row and are reported. | Agreed |
| P4-D4 | **Queries on the object store** are pushed down to PostgreSQL with parameterized jsonb predicates; nothing loads a whole table. `System` adapters read through EF with the owning feature's scope (a user's own threads, files, messages and runs; agents the user can see) and evaluate filters on at most 2,000 scoped rows; a result says when it is truncated. | Agreed |
| P4-D5 | **Access**: schema (definitions) is agent configuration; object data needs the invoking user to have at least Viewer on the pack's workspace for `File` and `Native` types, and the adapter's own rules for `System` types. An agent only reaches object types of its scoped pack version. Refusals are explicit errors, never empty results. | Agreed |
| P4-D6 | **`objects.query`** is an app-executed function (selectable like the others, granted to existing agents by the migration). It is offered when the agent's pack version has at least one object type with a binding. Results are bounded (50 objects, 12,000 characters) and each returned object gets a run-wide citation marker (`[S3]`) whose label names the type, key and title. | Agreed |

## Workstreams and tasks

### P1 Reader and storage

- [x] **P1.1** Platform `TabularDataReader` (`.xlsx` shared and inline
  strings, numbers, booleans; `.csv` RFC 4180), bounds, tests.
- [x] **P1.2** Entities, configurations and repository for source files and
  objects; link `foreignKeyProperty` in contracts and validation.
- [x] **P1.3** Migration (after coordination), with `objects.query` granted
  to existing agents; back up the local database first.

### P2 Engine

- [x] **P2.1** Value conversion and the indexer (mapping, errors, replace).
- [x] **P2.2** Source file service: upload, list, delete, re-index;
  re-index on publish.
- [x] **P2.3** Object read service: get, query, aggregate, traverse; access
  checks; PostgreSQL pushdown.
- [x] **P2.4** `System` adapters.
- [x] **P2.5** `objects.query` function and object citations.
- [x] **P2.6** Tests, including PostgreSQL tests for the pushdown.

### P3 API

- [x] **P3.1** Routes and controllers: sources (multipart upload, list,
  delete, re-index), objects (query, get, links).
- [x] **P3.2** HTTP tests.

### P4 AppKit and web

- [x] **P4.1** SDK: sources, object query, object citations.
- [x] **P4.2** Web: Data tab (sources, upload, index status and errors),
  object browser (type, filters, table, detail with links), link type
  foreign key field; locales.
- [x] **P4.3** Tests.

### P5 Quality and handoff

- [x] **P5.1** Full regression.
- [x] **P5.2** Live E2E: upload the estimates workbook, browse objects, ask
  the agent a data question answered through `objects.query` with object
  citations; a user without workspace access is refused; clean up.
- [x] **P5.3** Docs, Phase 7 list, final summary.

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-10 | P1.1 | Platform `TabularDataReader` (`Lumora.AI.Platform.Ingestion`): `.xlsx` shared and inline strings, numbers, booleans, error cells as null, DTD prohibited, byte, row, column and cell budgets; RFC 4180 `.csv` with UTF-8 BOM; `TabularReadErrors` codes. The first version skipped nodes after `ReadElementContentAsString`; the loops were rewritten and covered. Platform 98/98 |
| 2026-11-10 | P1.2–P1.3 | `OntologySourceFile` and `OntologyObject` entities, configurations (unique file name per pack, unique type and key per pack, objects cascade with their file), repositories; link `foreignKeyProperty` in contracts, validation (target property, not many-to-many), codec and example pack. Migration `20261110065141_AddOntologyObjectStore` created after the other session's Billing and Help Center migrations (coordinated), applied locally after a backup (`db-backups/pre-ontology-objects-20261110135133.dump`); it granted `objects.query` to the 13 existing agents; `has-pending-model-changes` reports none |
| 2026-11-10 | P2.1–P2.6 | `OntologyValues` (base types through value types, Excel date serials, arrays split by `;`, value type constraints), `OntologyIndexer` (bindings per file, row errors, first 100 kept, duplicates keep the first row), `OntologySourceService` (signature check, blob path from `BlobPathSegments`, replace on re-upload, re-index, delete, re-index on publish), `OntologyObjectService` (filters, sort, projection, keyset paging, aggregates, traverse both ways through the foreign key, messages that list valid types, properties and links), PostgreSQL pushdown with parameterized jsonb (`COLLATE "C"`, numeric `CASE` on `jsonb_typeof`, escaped `ILIKE`, `?|` for arrays) and the reference evaluator for `System` types, six `System` adapters, `objects.query` with object citations (`kind: "Object"`), nested argument validation. `OntologyEngineTests` 29 pass; `OntologyObjectStorePostgresTests` 2 pass against `lumora_ontology_verify_1` (pushdown equals the evaluator for 14 filter and sort cases, paging and four aggregates; hostile property names and values stay parameters) |
| 2026-11-10 | P3.1–P3.2 | `OntologyDataController` with `ApiRoutes` constants, `Ontology.View` policy and tenant checks: sources list, multipart upload (request size limit), re-index, delete; object query and get. HTTP test binds multipart uploads and query bodies (camelCase, string enums). Runtime test: an agent reads pack objects with `objects.query`, cites three objects and history restores the citation kind |
| 2026-11-10 | P4.1 | SDK: source and object query schemas, enums, `ontologyApi.listSources/uploadSource/reindexSource/deleteSource/queryObjects/getObject`, chat citation `kind`, `objectType`, `objectKey`, `packId`, link `foreignKeyProperty`. AppKit 78/78, typecheck and build pass |
| 2026-11-11 | P4.2–P4.3 | AppKit UI `CitationChip`: object citations show type and key and take an `objectHref` link (test added, AppKit 79/79). Web: RTK endpoints with source and object tags (upload, re-index, delete and publish invalidate objects); Data tab (expected files with uploaded or missing, client-side type and size checks, upload, status, row errors, re-index, delete with confirmation; viewers get no write actions); object browser (type, typed filter builder that mirrors the service's operator rules, sort, keyset pages, object panel with properties and links both ways); link type foreign key select; chat chips link to `/ontology/packs/{id}?tab=objects&objectType=…&key=…`; 73 strings in 5 locales. Status badges use an outline badge with a colored dot (tinted success badges fail AA, as found in Phase 1). `tests/ontologyObjects.test.mjs` 7 pass; web lint and typecheck pass; tests 461/465 (4 pre-existing `learnerPages`) |
| 2026-11-11 | P5.1 | Backend 1362 pass, 5 pre-existing failures (`PublicTenantSignupTests` 4, `LoggingConfigurationTests` 1), 4 skipped, with the PostgreSQL tests enabled; platform 98/98; AppKit 79/79; web 461/465. `dotnet format whitespace` clean on the files changed here |
| 2026-11-11 | P5.2 | Live browser E2E with the test account (`e2e/objects-live.mjs` in the session scratchpad), 34/34 twice in a row: import the example pack with its mapping file and publish; Data tab lists both expected files as missing; a PDF is refused before upload; `estimates_2026.xlsx` indexes 10 objects with 4 row errors (sheet and row shown) and `offices_master.csv` 3 objects; axe clean; object browser lists 7 projects, `Office = TK1` leaves 4, a bad number is refused, `> 200` leaves 3, sort descending `P-101, P-102, P-103`, removing a filter widens to 5; the object panel shows properties (Excel serial 46083 as 2026-03-02) and follows `lines` forward and `office` back to its 4 projects; axe clean in the panel; no overflow at 375px; an agent with `objects.query` answers Tokyo 1's win rate (2 / 3, about 66.7%) through `objects.query`, its answer shows object chips, and a chip opens that object in the pack; a new tenant member outside the workspace gets 404 and a safe message, and as a Viewer reads the 3 won projects, sees no upload or delete actions and gets 403 when deleting through the API; deleting the CSV in the UI removes its objects. Clean-up archives the agent, pack and workspace, deletes source files, and deactivates the temporary viewer (accounts with sign-in audit history cannot be deleted, by design) |
| 2026-11-11 | P5.2 fixes | The live runs found and fixed: (1) a client disconnect during a slow step was logged as `NotSupportedException` because the SSE loop disposed the async iterator while `MoveNextAsync` was pending; the controller now waits for the pending step before disposing (regression test `A_client_disconnect_during_a_slow_step_ends_the_stream_without_an_error`, red without the fix); (2) the runtime asked the model to cite knowledge passages only and `objects.query` results had no citation footer, so answers often had no object chips; both now cover objects (asserted in the runtime test); (3) tinted badges below AA on the Data tab; (4) a 6px misalignment from `space-y` margins on the `Select` hidden input. Environment: `DefaultAzureCredential` hung on the managed identity probe (`169.254.169.254` drops packets on this network), so every chat stalled; the local API now runs with `AZURE_TOKEN_CREDENTIALS=dev` (recorded in Phase 7) |
| 2026-11-11 | P5.3 | `current-state.md`, roadmap (Phase 4 done, pending verification, Phase 7 additions), `AGENTS.md`, AppKit and web `docs/lumora-ontology.md` updated |

## Final summary

Phase 4 is complete. A pack's data is now real objects: editors upload the
workbook and CSV files its datasources name, the Ontology Engine indexes them
into typed objects with row-level error reports, and anyone with access to the
workspace browses, filters, sorts and follows links between objects in the web
app. Agents scoped to the pack answer data questions through `objects.query`
(filters, aggregates, traversal pushed down to PostgreSQL), and their answers
cite the objects they used; each citation opens the object. Members outside
the workspace get an explicit refusal, viewers can read but not change data.

Not covered here (see the roadmap's Phase 7 and pending verification):
`System`-backed types and re-index on publish in a live run, in-memory
filtering for `System` adapters, many-to-many traversal, synchronous indexing,
a purge path for archived packs, and citation reliability when the model
omits markers.
