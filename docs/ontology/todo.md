# Open work

Everything still to do, in one place (updated 2026-11-16, Phase 14). Details live in the
linked plans; failures are in [known-failures.md](known-failures.md).

## 0. Gaps from the reference audit (2026-11-19)

Found by comparing the design with the Palantir reference pages; see
[current-state.md](current-state.md#audit-against-the-reference-material-2026-11-19).
None is started; each needs the user's decision before planning.

- Per-agent object types and properties: **built in Phase 16 P1** (live check
  pending).
- `requestClarification` tool: **built in Phase 16 P2** as `clarification.request`,
  a typed form (opt-in; live check pending).
- Function-backed retrieval context, and objects (not only types) as ontology
  context.
- Per-answer feedback (helpful / not helpful) feeding evaluation cases: **built
  in Phase 17**.
- Agent Stack: Phase 16, see [phase-16-plan.md](phase-16-plan.md) (P16-D1 to
  D3 decided by the user 2026-11-19). P1–P4 built, live checks pending. Still
  open: objects as context.
- Not adopted unless asked: markings and purpose-based access, branching of
  pack changes, project-scoped (non-human) agent identities.

Second pass over the whole AIP section (2026-11-19, see
[current-state.md](current-state.md#second-pass-the-whole-aip-section-2026-11-19)):

- Fixed: the group coordinator now knows which members read records or files;
  turns of one conversation share a prompt cache key. Live check pending: cached
  input share on the next multi-turn chats (no extra model call needed).
- Built in Phase 17 (the user chose all four, 2026-11-19): per-answer feedback
  with a helpful rate (counts only), conversation starters, skills loaded on
  demand, running one evaluation case and a pass score per suite, cache-write
  rates in pricing. Live checks pending, see [phase-17-plan.md](phase-17-plan.md).

Gap review after web search (2026-11-22, [phase-18-plan.md](phase-18-plan.md)):

- Built in Phase 18: MCP connectors, memory across conversations, a thinking-summary switch. Live
  checks pending.
- Built in Phase 19 ([phase-19-plan.md](phase-19-plan.md)): approval modes for connector calls (verified live on
  2026-11-23); its personal accounts were replaced by plugins in Phase 22.
- Built in Phases 20 and 21 ([phase-20-plan.md](phase-20-plan.md), [phase-21-plan.md](phase-21-plan.md)): plugins people sign
  in to (MCP authorization, a catalog of 14 servers) and skill packages imported from GitHub or a zip. Live checks pending.
- Built in Phase 22 ([phase-22-plan.md](phase-22-plan.md)): personal accounts are plugins (Gmail, Google Calendar, Google
  Drive from Google's own MCP servers; the built-in account functions removed); connecting happens in Settings, the agent
  points there. Google sign-in needs the owner's Google Cloud OAuth client.
- Built in Phase 23 ([phase-23-plan.md](phase-23-plan.md)): Sql bindings read databases live (parameterized SQL, read-only
  transaction, tenant filter, configured databases only); a draft pack from a database's tables; packs import packs;
  `lumora_core` and `lumora_language` ship with the code; agents read up to 5 extra packs. Checked end to end (35/35).
  Since [Phase 25](phase-25-plan.md) an agent's ontologies are equal; open there: a live model check, dropping the old
  columns.
  Later: an MCP endpoint for outside apps; production read-only logins in Key Vault.
- Not built, needs the owner: image generation (an Azure `gpt-image` deployment; not offered to this
  subscription on 2026-11-22).

## 1. Ontology area from uploaded files (Phase 12, done)

Built and tested (see [phase-12-plan.md](phase-12-plan.md)). Open:

- Data from the mapped tables (the R2RML queries):
  not read, as in the earlier product (its API returns `connector: null` for
  every type). Comes with connectors and "Enable operational".
- "Enable operational" panel: after data is connected.

## 1b. Phase 13 (done)

Names, generated spec and sharing as the earlier product
([phase-13-plan.md](phase-13-plan.md)). Sharing covers the ontology's model
pages; object data, actions and automations still follow workspace roles.

## 2. Phase 11 leftovers (done 2026-11-15)

P5 checked live with `gpt-5.6-luna` (see phase-11-plan.md). Most older E2E
scripts were lost with the scratchpad (KF-6); recreate when needed.

## 3. Decisions (Phase 14, see [phase-14-plan.md](phase-14-plan.md))

- Done: retention in Settings (per tenant, administrators).
- Later by the user: staging deployment (migrations of Phases 8–14).
- Done 2026-11-16: KF-2 fixed; images open larger in chat; `.ttl` ontologies
  stay for agents (no "Enable operational").
- Done 2026-11-16: voice does not run functions; it says so and suggests the
  text chat. Code blocks (highlighting, Copy, Mermaid) and the pinned question
  in chat.
- Done 2026-11-16: the reference files were deleted; tests use a made-up
  bike rental sample.

## 4. Provider / SDK (no action possible now)

- KF-5 code-interpreter `failed`/`incomplete` (OpenAI .NET), citations with
  page numbers (provider), KF-3/KF-4 transient Foundry errors (mitigated).

## 5. Core split and packages ([../core-split-plan.md](../core-split-plan.md))

- Publish the private packages to a private feed when the user approves.
- Move the remaining Core design notes here whenever a document still points to a product.

## 6. Hardening backlog (from the 2026-10 workspace audit, still open)

- Validate PostgreSQL serializable refresh-token rotation, cross-process behaviour and real
  providers; the in-memory tests prove deterministic concurrency only.
- Review with the owner the atomicity of identity side effects across stores (password reset,
  verification, two-factor challenges) before changing transaction or store contracts.
- Audit authenticated journeys, mobile layouts, screen reader and keyboard use, contrast and
  bundle size across every route, theme and locale.
- Propose (do not silently do) a decomposition of the large agent chat component once its
  lifecycle tests cover it; profile production performance.
- Live voice checks still open in [../voice-chat-plan.md](../voice-chat-plan.md).
- Browser checks still open in [../help-center-plan.md](../help-center-plan.md) and
  [../billing-pricing-promotions-plan.md](../billing-pricing-promotions-plan.md) (Stripe test mode).
