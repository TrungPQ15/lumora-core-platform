# Phase 24: Lumora's packs are defaults you can customize

Source: the owner on 2026-11-25: "Don't hard-code it. It should be there by default; whether I customize it or rename it
is up to me." and "Don't lock anything; the admin is responsible." The six Lumora packs (Phase 23) were read-only.

Status: **built and checked end to end (2026-11-25)**.

## Decisions

- **P24-D1: no lock.** A Lumora pack is edited like any pack: drafts, definitions (types, fields, links, value types,
  actions, functions, interfaces, automations, data bindings and their SQL), operational spec, imports, policies, name,
  description, sharing, archive. `SystemKey` stays only to mark where the pack came from.
  Who may: anyone with `CAN_MANAGE_ONTOLOGY` (or a share with the matching permission), by permission, not by role. The
  owner grants that permission to roles deliberately; Lumora packs are not shared with anyone else.
- **P24-D2: the default is remembered.** Each Lumora pack stores the default it is based on (`SystemBase`, the ontology
  file of that default, and `SystemBaseHash`). A pack nobody changed follows new defaults automatically, as before.
- **P24-D3: updates keep your changes.** When the code ships a different default and the pack was customized, the pack
  shows "Update from Lumora available". Applying it builds a draft by a three-way merge per definition (and for the
  operational spec and imports), comparing the old default, the new default and the pack's working version:
  untouched → the new default; changed by you only → yours; changed by both → yours, listed as a conflict to review;
  removed by Lumora and untouched by you → removed; yours alone → kept. The draft is reviewed and published as usual.
- **P24-D4: restore defaults.** One item (a definition, the spec or the imports) or the whole pack returns to the current
  default, in a draft.
- **P24-D5:** the sync no longer overwrites the pack's name, description or archive state after creating it.

## Tasks

- [x] Core: `OntologyPacks.SystemBase` (jsonb) and `SystemBaseHash`; remove the read-only guard; sync follows the default
  only when the pack is not customized; `OntologySystemPackMerge` (three-way merge, differences); endpoints
  `GET /api/ontology/packs/{id}/lumora-default` (status, customized items, update available),
  `POST .../lumora-default/apply` (merge into a draft), `POST .../lumora-default/restore` (whole pack or one item).
- [x] Product: migration (peer told first, backup), tests.
- [x] SDK and web: Lumora packs get all four tabs and the Edit action; Overview card "Lumora default" (follows the default
  or N items customized, each with Restore; Restore all; Apply update with conflicts listed); messages in five languages.
- [x] Tests: merge cases, sync with and without customization, restore, status; then one end-to-end pass in the browser.

## Results

- Core: `OntologyPackParts` (parts, hash of definitions only, diff, three-way merge), `OntologyLumoraDefaultService`
  (status, apply, restore), the sync change, endpoints under `/api/ontology/packs/{id}/lumora-default`. The read-only
  guard and its error are gone.
- Product: migration `Phase24LumoraDefaults` (peer told first; backup `local/db-backups/pre-phase24-lumora-defaults-20261125165715.dump`).
- Web: Lumora packs show all four tabs, Edit and archive; the Overview's "Lumora default" card (follows the default or
  lists customized items with Restore, Restore all, Apply update with its changes, conflicts after applying).
- Tests: Core 886 (new: untouched packs follow new defaults and keep a rename; a customized pack keeps its changes, the
  update merges, restore works, the SQL is editable, a Viewer cannot edit; merge cases), product 870, web 248.
  `dev-tools/e2e/lumora-defaults-live.mjs` 19/19 (rename, customize Member, an update for Department merged while keeping
  Member, restore from the page, follows the default again, live reads still work); screenshots in
  `dev-tools/e2e/ui-review/lumora-defaults`.

## Pending verification

| Item | Needs |
| --- | --- |
| A real update shipped by code | The next change to a shipped `.ttl`: customized packs show the update, untouched ones follow it |
