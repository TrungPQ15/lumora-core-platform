# Phase 12 plan: Ontology from uploaded model files

Working tracker for redoing the Ontology area the way the user's earlier
product works: an ontology is an uploaded OWL/Turtle model plus an R2RML
mapping, browsed as object types, properties, link types and value types, with
a model canvas and lineage. Check a box only after the work is implemented
**and** validated; record evidence in the [evidence log](#evidence-log).

## Resume here

- Updated: 2026-11-14
- Status: **done (2026-11-14)**. P12-D7 decided from the earlier app's API
  list: browse the model only.
- Blockers: none for what is built.

## Goal

An admin uploads an OWL/Turtle model (`.ttl`) and its R2RML mapping
(`.r2rml.ttl`) and sees the same information the earlier product shows for
the user's sample files: 21 object types, 328 properties, 25 link types, value
lists, the model canvas, lineage per type, policies, versions and
publications. Agents keep using the ontology through the existing engine.

### Out of scope

- "Enable operational" (title expression, lifecycle, ingest source, owned or
  pass-through, conflict strategy): after data is connected (user, 2026-11-14).
- Reading the mapped database: later, with connectors (P12-D7).

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P12-D1 | **The `.ttl` model is the source** of an ontology. Uploading it replaces the working draft, converted to the internal definitions, so agents, policies, versions and publishing keep working. The JSON definition editor and the `lumora.ontology/v1` file upload leave the UI. | Decided by the user (2026-11-14) |
| P12-D2 | **Supported OWL subset**: `owl:Class` → object type; `owl:DatatypeProperty` (domain, range `xsd:*`) → property; `owl:ObjectProperty` (domain → range) → link type; `rdfs:label`/`skos:prefLabel` (per language) → display names; `rdfs:comment` → description; `skos:ConceptScheme` + `skos:Concept` (`skos:notation`, `skos:prefLabel`) → value types with allowed codes, tied to properties by a `hasCodeList` annotation (any namespace); other annotation properties (`source`, `unit`) are kept on the property. Anything else is reported as a warning, never silently dropped. | Agreed (delegated, 2026-11-14) |
| P12-D3 | **Text repair**: labels that are UTF-8 read as Latin-1 (`TÃ i khoáº£n`) are repaired on upload when the repaired text is valid UTF-8; the upload result says how many were repaired. | Agreed (delegated, 2026-11-14) |
| P12-D4 | **R2RML mapping** (uploaded separately): per object type the SQL query, the subject template's key column (the primary key) and column → property maps; per link the column whose IRI template points at another type's key (a foreign key). Keys that are not model properties become hidden key properties. Stored as a new `Sql` datasource binding used for lineage (tables and columns read from the query). | Agreed (delegated, 2026-11-14) |
| P12-D5 | **UI like the earlier product**: an ontology list (name, group, resource count) and a detail page with a left menu: Object Types, Properties (grouped by type, with backing column), Link Types, Value Types, Model (canvas: types, links, counts, colour by group / datasource / status, side panel), Lineage, Policies, Versions, Publications, Settings (the two files and what was read). | Agreed (delegated, 2026-11-14) |
| P12-D6 | The area needs `Ontology.View` (Phase 11 P7). | Done |
| P12-D8 | **What the model cannot express stays authored in Lumora**: action types, functions, interfaces, automations, the operational spec and File source uploads move to an "Advanced" section; type, property, link, value type and datasource definitions come only from the files. | Agreed (delegated, 2026-11-14) |
| P12-D7 | **Datasource: browse the model only**, as the earlier product does: its API (the copy the user provided on 2026-11-14) returns `connector: null` and `operational: null` for every object type, and its UI shows "No datasource" for all 21. Reading the mapped tables belongs to the later connector / "Enable operational" work. | Decided from the earlier product's API (2026-11-14) |

## Tasks

- [x] **P1** Turtle reader (platform, pure): prefixes, IRIs, prefixed names, `a`, literals with language and datatype, long strings, `;` `,` `.`, nested blank nodes; tests on both sample files.
- [x] **P2** OWL → definitions converter (P12-D2, P12-D3) with warnings; R2RML → `Sql` bindings (P12-D4); tests with the sample files (21 / 328 / 25, keys, links, code lists).
- [x] **P3** API: upload model / mapping per ontology (stored as Files), read summaries (types, properties with backing column, links, value types, lineage); permissions; SDK.
- [x] **P4** Web: list and detail pages with the left menu (P12-D5), model canvas, lineage, settings; policies / versions / publications on the existing services; remove the JSON editor UI; 5 languages.
- [x] **P5** Tests, live E2E with the sample files (no model calls), docs, roadmap.

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-14 | P1 | Platform `TurtleReader` (prefixes, IRIs, prefixed names, literals with language and datatype, long strings, numbers, nested blank nodes; collections reported as unsupported; errors with line numbers). `TurtleReaderTests` 5; Ingestion 40/40. Both sample files read: 2,722 and 2,016 triples. |
| 2026-11-14 | P2 | `OntologyTurtleConverter`: classes → object types (labels per language, group from the ontology label), datatype properties → typed properties (unit and source system kept), object properties → links (domain points at range), SKOS code lists → value types, R2RML → `Sql` bindings (`SqlSources`: class map plus additional maps that add columns to the same objects, key columns from the subject template, hidden key properties, foreign keys from object templates). Mojibake repair, including the 0xA0 bytes the sample file lost to spaces. Samples: 21 types, 328 properties, 25 links, 3 value types, 21 of 21 bound, 401 labels repaired, no validation errors. `Phase12Tests` (model, mapping, invalid input, samples). |
| 2026-11-14 | P3 | Pack columns `ModelFileId`, `MappingFileId`, `ModelSummary` (migration `Phase12OntologyModelFiles`, backup `pre-phase12-20261114133522.dump`; files stay referenced so they are never released while in use); `FileService.ReadAsync`; `OntologyModelFileService` (upload/remove model or mapping, rebuild the draft in place, keep policies, writeback, interfaces, actions, functions and automations); `GET/PUT/DELETE ontology/packs/{id}/model-files[/{model|mapping}]`; SDK `getModelFiles`, `uploadModelFile`, `deleteModelFile`, `Sql` kind, labels, unit, source system, `sqlSources`. Test `Uploading_the_model_and_mapping_rebuilds_the_draft_and_keeps_policies_edited_in_lumora`. Backend 1504/1504; platform 126/126; app kit 89/89. |
| 2026-11-14 | P4 | Web: detail page with the left menu (Object Types, Properties, Link Types, Value Types, Model, Lineage, Policies, Versions, Publications, Objects, Actions, Automations, Settings, Advanced); the type side panel; model canvas (deterministic layout without overlaps, fits the frame, zoom, full screen, search, colour by group / datasource / status); lineage (tables read from each query, key, column → property); policies editor (row policy, property mask, roles); settings (two files, read summary, warnings); JSON import removed from the list page, Group column added; 121 strings in 5 languages. Helper tests `ontologyModelView.test.mjs` (views, links, tables, layout). Web 478/482 (4 known KF-2), typecheck and lint clean. |
| 2026-11-14 | P5 | Live `e2e/phase12-live.mjs` 19/19 with the sample files (no model calls): model read 21/25/328, labels repaired, 21 of 21 bound, the 21-type list and side panel (SQL datasource, Vietnamese name), properties with backing columns, 25 links, 3 value types, canvas with 21 types and its panel, lineage, a row policy created, kept across a re-upload and deleted, published version listed as in use, no page errors; cleanup leaves no files. Docs: this plan, roadmap, todo. |
| 2026-11-14 | P12-D7 | The earlier app's API (`overview`, `object-types`, `properties`, `link-types`, `value-types`, `policies`, `versions`, `publications`) compared: same counts (21 types, 328 properties, 25 links); every type has `connector: null` and `operational: null`; properties carry `backingColumn` and `isKey`; value types, policies, versions and publications are empty lists. Lumora shows the same, plus the SKOS code lists as value types and the R2RML bindings in lineage. |
| 2026-11-16 | Cleanup | The user's sample files and API copy were deleted. Tests and `e2e/phase12-live.mjs` now use the made-up bike rental sample (`tests/Lumora.Language.Tests/Samples/Ontology/`); see the Phase 13 evidence log. |
