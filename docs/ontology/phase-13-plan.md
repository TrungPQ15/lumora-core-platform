# Phase 13 plan: Parity with the earlier ontology product

Working tracker for the three behaviours of the user's earlier product
that Phase 12 did not have, compared through its API (a copy the user
provided on 2026-11-14, deleted on 2026-11-16). The user: "depend on the earlier app, it is the
standard". Check a box only after the work is implemented **and** validated;
record evidence in the [evidence log](#evidence-log).

## Resume here

- Updated: 2026-11-15
- Status: **done (2026-11-15)**.
- Blockers: none.

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P13-D1 | **Names as the model writes them**: object types keep their local name (`BikeModel`), properties and links their snake name (`frame_size`, `home_station`), value types the code list name (`BikeStatus`). API names may be `^[A-Za-z][A-Za-z0-9_]{0,99}$` (existing camelCase names stay valid). A link's API name is `{Type}_{property}` (unique in the pack); the pointing side is named by the property, the other side by the pointing type in snake plural (`bikes`). | Agreed (user, 2026-11-15) |
| P13-D2 | **Sharing per ontology** as the earlier product: the creator is the owner and has every permission; others get `ONTO_VIEW`, `ONTO_MANAGE` (edit the working model, upload files, policies), `ONTO_PUBLISH`, `ONTO_DELETE` (archive, purge) and `ONTO_SHARE` (manage shares). Workspace roles still grant permissions (Viewer → view; Editor → view, manage; Owner → all); a share adds to them. Only active tenant members can be shared with; the Ontology area still needs the tenant `Ontology.View` permission. Pack responses carry the owner and the caller's permissions. | Agreed (user, 2026-11-15) |
| P13-D3 | **Generated operational spec**: each upload generates the operational spec from the model and mapping (markdown for agents, at most 24,000 characters): names in other languages, units, source systems, code lists with their labels, and the tables each type is read from. The generation is recorded (time, status, spec SHA-256, source SHA-256 of model and mapping). A spec edited by hand after generation is not overwritten; Advanced shows that it was edited and offers to regenerate. | Agreed (user, 2026-11-15) |

## Tasks

- [x] **P1** Names as the model writes them (P13-D1): validator, converter, SDK, web; tests.
- [x] **P2** Generated operational spec (P13-D3): generator, generation record, regenerate; tests.
- [x] **P3** Sharing per ontology (P13-D2): shares table, access checks, API, SDK, Share dialog; tests.
- [x] **P4** Tests, live E2E (no model calls), docs, roadmap.

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-15 | P1 | Name rule `^[A-Za-z][A-Za-z0-9_]{0,99}$` (validator and SDK); the converter keeps local names (`Name`, `Snake`): types such as `BikeModel`, properties such as `frame_size`, links such as `Bike_home_station` with sides `bikes` / `home_station`, value types such as `BikeStatus`, hidden keys by column name, `object_id`/`object_key`. Tests `Names_stay_as_the_model_writes_them`, sample test; Phase 12 tests updated to the names. |
| 2026-11-15 | P2 | `OntologySpecGenerator` (names in other languages, units, source systems, code-list values, tables per type; drops English alternatives, then detail, to fit); `OntologyPackContext.MaxSpecLength` 12,000 → 24,000 so a large model's names in other languages fit (the user's 328-property sample: 17,595 characters, not shortened). The upload service records each generation (`Generated`, `KeptEdited`, `Cleared`; spec, model and mapping SHA-256) and keeps a hand-edited spec; `POST …/model-files/regenerate-spec`; Settings shows the status and Regenerate. Tests: spec content and table filtering, upload → generated, hand edit kept, regenerate, next upload replaces. |
| 2026-11-15 | P3 | `OntologyPackPermission` flags (ONTO_VIEW, MANAGE, PUBLISH, DELETE, SHARE); `OntologyPackShares` table (migration `Phase13OntologyPackShares`, backup `pre-phase13-20261115113754.dump`); every pack check now combines workspace role, owner (creator) and share — archive and purge need DELETE, publish PUBLISH; `OntologyPackShareService` (list, candidates, set exactly, remove; only active members; owner and self unchangeable; no granting beyond one's own permissions; audit `OntologyPackShared`); `GET ontology/packs/shared-with-me`. Pack responses carry `ownerUserId` and the caller's permissions. Web: Share dialog, Shared with you on the list page, archive/purge by DELETE. Test `Sharing_grants_permissions_per_ontology_without_escalation`; four older tests updated to the owner rule (the creating Editor now owns the pack). |
| 2026-11-15 | P4 | Backend 1509/1509; platform 126/126; app kit 89/89; web 478/482 (4 known KF-2), typecheck and lint clean; 29 new strings in 5 languages. Live `phase13-live` 13/13 (owner permissions, spec generated with Vietnamese names and tables, model names kept, hand-edited spec kept then regenerated, member shared and given Manage then removed, owner row locked, archive) and `phase12-live` 19/19 again; no model calls. |
| 2026-11-16 | Cleanup | The user's reference files were deleted; the tests and live scripts use a made-up sample instead (`tests/Lumora.Language.Tests/Samples/Ontology/bike-rental.ttl` and `.r2rml.ttl`: 6 types, 24 properties, 8 links, 2 code lists, Vietnamese names, units, source systems, CTE/JOIN queries). The sample tests now always run. |
