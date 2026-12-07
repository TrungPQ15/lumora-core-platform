# Phase 25: every ontology of an agent counts alike

Source: the owner on 2026-11-28, about the agent editor: "why is there a primary ontology, can all of them look like the
cards below?" They chose equal ontologies over changing only the look.

Status: **built and checked (2026-11-28)**: unit suites, a browser check and a live run with `gpt-5.6-luna`.

## Decisions

- **P25-D1: no main ontology (supersedes P23-D6).** An agent has a list of ontologies. Each gives its object types,
  links, value types, interfaces, actions, functions and operational spec, each has its own version choice (latest or
  pinned) and its own action allow-list. Order only decides the order in the instructions.
- **P25-D2: names are unique across the selection.** Two ontologies that define the same type, link, value type,
  interface, action or function name differently cannot be saved together. Only allowed actions are compared. A conflict
  that appears later keeps the earlier ontology's definition and logs a warning.
- **P25-D3: shared room.** With several ontologies, the summary (20,000 characters; 12,000 for one, as before; the
  owner raised it on 2026-11-28) and the specs (24,000) are split:
  shorter ones take what they need and the rest is shared. The editor names the ontologies that are sent only in part.
  With one ontology the text is what it was before.
- **P25-D4: no practical count limit.** The old limit of 6 is gone; a request holds at most 50.
- **P25-D5: actions go home.** `actions.propose` creates the proposal in the ontology and version that define the action.
  Object citations open the ontology the type comes from (before, always the main one).
- **P25-D6: old data is kept.** `Agents.OntologyPackId`, `OntologyPackVersionId`, `OntologyActionTypes`,
  `OntologyExtraPackIds` and `AgentRuns.OntologyPackVersionId` stay until a later migration drops them; they are no
  longer read. Former extra ontologies, also in older published agent versions, allow no actions, as before.

## Contract

- `ontology` on agent create, update and read is `{ packs: [{ packId, versionId?, actionTypes? }] }`. On update an
  omitted `ontology` keeps the list and `packs: []` removes it. API and web must ship together.
- `POST /api/agents/ontology-check` returns `{ issues, truncatedPackIds }` for an unsaved selection.
- `GET /api/ontology/packs/{id}/agents` returns `{ id, name }` (no `main`).

## Data

- New table `AgentOntologyPacks`; new column `AgentRuns.OntologyPackVersionIds`. Each product adds a migration that
  also copies the old data (`lumora-language`: `20261128092122_AgentOntologyPacks`). Its `Down` writes the old columns
  again for agents changed since; the old shape keeps no pinned version or actions for extra ontologies.

## Tasks

- [x] Core: entity, mapping, repositories, purge handlers, save checks, composer, instructions, actions, citations,
  run trace, agent versions, check endpoint; tests.
- [x] SDK: schemas, `agents.checkOntologies`; tests.
- [x] Web: one card list with version and actions per card, conflict and truncation notices, five locales.
- [x] `lumora-language`: migration (rehearsed up and down on a copy of the local database), applied locally.
- [x] Browser check on localhost (desktop and phone widths): choose, pin, save, reload, remove.
- [x] Live check with `gpt-5.6-luna` (2 turns, about 18,000 input and 300 output tokens) on seven ontologies, the six
      Lumora packs and a made-up bike fault pack chosen last: all fit whole; counts across two ontologies were right;
      the run recorded seven versions; the action was proposed in the bike pack and created the object once confirmed.
      The citation check had no object to cite (no `Unit` rows locally), so it is covered by a unit test instead.
- [ ] A later migration drops the old columns.

## Fixed on the way

- Object citations opened the agent's main ontology whatever the type's own (P25-D5).
- `objects.query` told the model "No X objects match" under a total read live from a database, and the model made up
  `[S1]` labels for totals. A total no longer says so, and a result without objects says it has no labels. Checked
  with one live `gpt-5.6-luna` turn (about 2,200 input tokens).
- `lumora-language-web` production build failed on `/`: the start page's store reads random values while rendering and
  had no Suspense boundary. Core exports `StartSplash` as its fallback; the build passes (52 pages).
- The action list on a card came from the latest published version even when an older one was pinned. It now lists the
  chosen version's actions and drops allowed names that version does not have.
- The name-conflict message told an agent editor to "import only one"; for agents it says "choose only one".

## Browser check of actions (2026-11-28)

Two made-up bike ontologies, one with two published versions, no model call: shared action name reported and refused,
cleared by not allowing one; separate allow-lists saved; pinned older version lists and saves only its actions; kept
after reload; phone width; ontology page lists the agent. 14 of 14 passed.

