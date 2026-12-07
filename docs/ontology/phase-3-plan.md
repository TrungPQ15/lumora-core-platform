# Phase 3 plan: Ontology Language and workspaces

Working tracker for roadmap Phase 3. Check a box only after the work is
implemented **and** its validation passed; record evidence in the
[evidence log](#evidence-log). Anything left unfixed or untested goes to the
roadmap's [Phase 7](roadmap.md#phase-7-hardening) list.

## Resume here

- Updated: 2026-11-10
- Current task: none; Phase 3 is complete.
- Next action: Phase 4 (Ontology Engine reads) after review. Deferred items are
  in the roadmap's Phase 7.
- Blockers: none.

## Goal

An administrator creates a workspace, imports or authors an ontology pack
such as `Estimates_Demo` (object types, properties, value types, link
types, action types, function definitions, datasource bindings and an
operational spec), validates and publishes a version, and selects it on an
agent. When a user chats with that agent, the runtime gives the model the
pack's summary and operational spec, and the run records which pack version
it used.

### In scope

- Workspaces with members and roles (`Viewer`, `Editor`, `Owner`).
- Packs, versions (`Draft`, `Published`), definitions of every kind,
  validation, publish, JSON import and export.
- Agent scope: pack plus pinned version or latest published; replaces the
  unused `AgentOntologies` JSON rows.
- Runtime context from the scoped pack; run trace records the pack version.
- SDK, Ontology builder UI in the web app, agent editor Ontology selector.

### Out of scope

- Reading objects (`queryObjects`) and backing-source adapters: Phase 4.
- Executing action types: Phase 5. They are authored and validated only.
- Moving agents and files into workspaces: Phase 6.
- Interfaces and shared properties across packs.

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P3-D1 | **Workspaces** are tenant-owned containers for ontology packs in this phase. Members have `Viewer`, `Editor` or `Owner`; the creator is the implicit Owner. Tenant permissions `Workspace.Create` and `Workspace.Manage` (administrator override on every workspace) follow the agent access pattern. Unauthorized users get NotFound so private workspaces are not disclosed. The migration creates one "Default" workspace per existing tenant. | Agreed (delegated; reversible) |
| P3-D2 | **Definitions** are rows in `OntologyDefinitions` keyed by version, kind and API name, with a typed body (jsonb) validated by Application contracts. Properties live inside their object type. References between definitions use API names and are checked at publish, which is when they matter. This keeps versions cheap to copy and avoids nine near-identical tables. | Agreed |
| P3-D3 | **Versions**: a pack has numbered versions; at most one `Draft`. A new draft copies the latest version's definitions and spec. Publishing validates and freezes the draft; a published version never changes. A draft can be discarded. | Agreed |
| P3-D4 | **Validation** has two levels: shape checks on every save (FluentValidation and typed bodies) and cross-reference checks on validate and publish (API names, keys, references, implementation keys against the function registry, mappings against properties). Issues carry a path, a code and a message. | Agreed |
| P3-D5 | **JSON format** `lumora.ontology/v1` for the ontology file and `lumora.ontology-mapping/v1` for an optional separate mapping file. Import always creates a draft (new pack, or a new draft of an existing pack). Export writes one version. Size limits: 2 MiB per file, 300 definitions per version, 200 properties per object type. | Agreed |
| P3-D6 | **Agent scope**: `Agents.OntologyPackId` and `Agents.OntologyPackVersionId` (null = latest published). Selecting a pack requires view access to its workspace. `AgentOntologies` (0 rows locally) and the `ontologies` contract are removed. | Agreed |
| P3-D7 | **Runtime context**: when the agent has a scope with a published version, the runtime appends a bounded "LumoraOntology pack" section (pack, version, object types with key properties, link types, function and action names) and the operational spec (bounded to 12,000 characters, marked as reference data). `AgentRuns.OntologyPackVersionId` records the version. Schema context is agent configuration; object data access checks arrive with Phase 4. | Agreed |
| P3-D8 | **UI**: SDK in `lumora-ai-appkit`; the builder is a web feature (`ontologyManagement`) under Administration → Ontology. Object types, properties, link types and value types use forms; action types, function definitions and datasource bindings use a validated JSON editor in this phase. | Agreed |

## Workstreams and tasks

### P1 Domain and persistence

- [x] **P1.1** Entities: `Workspace`, `WorkspaceMember`, `OntologyPack`,
  `OntologyPackVersion`, `OntologyDefinition`; enums for roles, version
  status, definition kind, visibility.
- [x] **P1.2** EF configurations with table-name constants, tenant-scoped
  composite keys and indexes (unique API names, one draft per pack).
- [x] **P1.3** Agent scope columns; remove `AgentOntologyEntity`;
  `AgentRuns.OntologyPackVersionId`.
- [x] **P1.4** Permissions (`Workspace.Create`, `Workspace.Manage`,
  `Ontology.View`) with policies and role seeds.
- [x] **P1.5** Migration with "Default" workspace backfill; back up the local
  database first.

### P2 Application

- [x] **P2.1** Typed definition bodies and the `lumora.ontology/v1` contract.
- [x] **P2.2** Workspace service and access policy (list, create, update,
  members).
- [x] **P2.3** Pack service: create, list, get, update, archive; versions:
  create draft, discard, get; definitions: upsert and delete in a draft;
  operational spec.
- [x] **P2.4** Validator (shape and cross-reference) and publish.
- [x] **P2.5** Import and export (ontology file and mapping file).
- [x] **P2.6** Agent scope on create and update, access check, response.
- [x] **P2.7** Runtime context composer and run version record.
- [x] **P2.8** Tests.

### P3 API

- [x] **P3.1** Controllers and route constants for workspaces, packs,
  versions, definitions, validate, publish, import, export.
- [x] **P3.2** HTTP tests: authentication, permissions, NotFound for hidden
  workspaces, contract shapes.

### P4 AppKit SDK

- [x] **P4.1** Types, schemas and API modules; agent `ontology` scope field.
- [x] **P4.2** Tests and build.

### P5 Web

- [x] **P5.1** Ontology area: workspaces (create, members), packs list,
  import.
- [x] **P5.2** Pack detail: version selector, overview and operational spec,
  object types and properties, link types, value types, JSON editors for the
  other kinds, validation issues, publish, export.
- [x] **P5.3** Agent editor Ontology selector; locales; navigation.
- [x] **P5.4** Tests.

### P6 Quality and handoff

- [x] **P6.1** Full regression on all repositories.
- [x] **P6.2** Mocked browser E2E for the builder and the selector.
- [x] **P6.3** Live E2E: import `Estimates_Demo`, publish, select on a new
  agent, chat that uses the operational spec, run records the version;
  remove the test data.
- [x] **P6.4** Docs and final summary; update Phase 7.

## Risks

| Risk | Mitigation |
| --- | --- |
| Large pack summaries crowd the model input | Fixed budgets per section with an explicit truncation marker; spec bounded to 12,000 characters |
| Typed JSON bodies drift from the documented format | One contract type set used by validation, import, export and the API; round-trip tests |
| Workspace permissions conflict with tenant RBAC | Same pattern as agent access, with tests for every role and the administrator override |

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-10 | P1.1–P1.5 | Entities `Workspace`, `WorkspaceMember`, `OntologyPack`, `OntologyPackVersion`, `OntologyDefinition`; enums; EF configurations with `OntologyTableNames`, tenant composite keys, unique API names and a filtered unique index for one draft per pack. Agents gained `OntologyPackId`/`OntologyPackVersionId` (FK, restrict); `AgentRuns.OntologyPackVersionId`; `AgentOntologies` (0 rows) and the `ontologies` contract removed. Permissions `CAN_CREATE_WORKSPACE`, `CAN_MANAGE_WORKSPACE`, `CAN_VIEW_ONTOLOGY` (Member gets view only). Migration `20261110035420_AddOntologyPacksAndWorkspaces` applied locally after a backup (`db-backups/lumora-language-db-dev-pre-ontology-packs-20261110105409.dump`); one "Default" workspace backfilled |
| 2026-11-10 | P2.1–P2.8 | Typed bodies and `lumora.ontology/v1` / `lumora.ontology-mapping/v1` (unknown members rejected with a JSON path). Validator split into structure (blocks saves and imports) and references (blocks publish). Canonical export and SHA-256 content hash. Workspace access policy (creator Owner, roles, `Workspace.Manage` override, NotFound for outsiders, archived workspaces read-only) and services with audit entries. Pack query/command services: create, update, archive, draft copy, discard, upsert/rename/delete definitions, validate, publish, import, export, selectable packs. Agent scope service (view access, active pack, published version; unchanged selections kept). Runtime context composer (12,000-character summary and spec budgets with markers) and provider; runs record the version. Example pack `docs/ontology/examples/estimates-demo.ontology.json` plus mapping file, kept valid by tests |
| 2026-11-10 | P3.1–P3.2 | `WorkspacesController`, `OntologyPacksController`, `OntologyImportController` with `ApiRoutes` constants, `Ontology.View` and `Workspace.Create` policies and tenant membership checks. HTTP tests: 401/403, create permission, membership, camelCase and string enums, definition route binding, export file name. Backend 1291 pass (5 pre-existing failures); `dotnet format` clean on every file changed in Phases 1–3 |
| 2026-11-10 | P4.1–P4.2 | SDK: workspace and ontology API modules, schemas for every definition kind, validation, import, selectable packs; agent `ontology` scope replaces `ontologies`. AppKit 77/77, typecheck and build pass |
| 2026-11-10 | P5.1–P5.4 | Web feature `ontologyManagement`: workspace selector, create workspace, members dialog, pack list, create pack, import (ontology plus mapping file); pack page with version selector, validate, publish and discard confirmations, export download, archive, tabs per kind, forms for object types (property table), value types and link types, JSON editor for action types, functions and datasources, operational spec with markdown preview. Agent editor Ontology selector (pack and version, unavailable stored scope shown). Navigation, permission codes, 138 strings in 5 locales. `lumora-ui` Tabs: inactive tabs use `text-muted-foreground` (axe found `text-foreground/60` below AA). Web lint, typecheck and production build pass; tests 450/454 (4 pre-existing) |
| 2026-11-10 | P6.1–P6.3 | Regression: platform 87/87, AppKit 77/77, web 450/454 (pre-existing), lumora-ui typecheck. Browser: Phase 1 mocked 16/16 and live 14/14, Phase 2 mocked 24/24 and live 12/12, Phase 3 live 21/21 with the test account: create workspace (owner), import the example plus mapping file (no errors), edit an object type, mapping binding used, a reference error reported by Validate and refusing publish, delete clears stale results, axe clean on the pack page and agent editor, no overflow at 375px, publish v1 (read-only), export file, new agent selects the pack in Agent Studio, chat answer "Director Sato" from the operational spec, run records the version; test data archived afterwards. The live run found a duplicate heading (h1 plus h2) and stale validation after delete, both fixed |

## Final summary

Phase 3 is complete. Ontology packs are first-class, versioned data in
workspaces: administrators and editors author or import packs such as
`Estimates_Demo`, validation explains every problem by path, owners publish
immutable versions, and agents select a pack (pinned or latest published).
Every reply of such an agent receives the pack's summary and operational spec,
and its run records the version used.

Not covered here (see the roadmap's Phase 7): workspace member management and
workspace archiving through the browser (service and HTTP tests only), and
unique-constraint races (the in-memory test database does not enforce unique
indexes; PostgreSQL does and the services map violations to conflicts).
