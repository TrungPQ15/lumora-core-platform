# Phase 17: Feedback, conversation starters, skills, evaluation details

Source: the second reading of Palantir's AIP section (2026-11-19, see
[current-state.md](current-state.md#second-pass-the-whole-aip-section-2026-11-19)).
The user chose all four items on 2026-11-19. Status: **built (2026-11-20)**; live
checks pending (below).

## Decisions

- P17-D1: feedback is counts only for managers. A person rates their own answers;
  an agent's managers see how many answers were rated helpful or not helpful, never
  which conversation or what was said (P16-D2: personal chats stay private). Only
  the person who rated an answer can turn it into an evaluation case.
- P17-D2: conversation starters and skills are part of the agent's session setup
  (JSON), so a published agent version freezes them with the instructions. No new
  table.
- P17-D3: `skills.load` is a system function, offered whenever the agent has
  skills. The skill names and descriptions are in its parameter schema, so they stay
  in the cacheable prompt prefix; the body reaches the model only when loaded.
  Loaded skills are the author's instructions, unlike other function results.
- P17-D4: cache writes are priced only when the deployment has a cache-write price;
  otherwise they cost the input price (what the estimate did before).

## Tasks

### P1 Per-answer feedback

- [x] `AgentChatMessages.Feedback` (`Helpful`, `NotHelpful`, null) and `FeedbackAt`.
- [x] `PUT .../chat/sessions/{sessionId}/messages/{messageId}/feedback` for the
  session owner, assistant answers only; history returns the rating.
- [x] `GET /api/agents/{agentId}/feedback/summary` for the agent's managers: helpful
  and not-helpful counts, all time and last 30 days.
- [x] `GET /api/agents/{agentId}/feedback/mine`: the caller's own rated answers
  (question and answer previews, run ID) so the Evaluations panel can add one as a
  case without pasting a run ID.
- [x] Web: thumbs next to Copy; summary on the agent's Evaluations panel; "Add to
  suite" on one's own not-helpful answers.

### P2 Conversation starters

- [x] Session setup: `inputPlaceholder` (up to 120 characters) and `starterPrompts`
  (up to 4, up to 200 characters each); returned with the agent for chat.
- [x] Web: fields in the agent editor; the empty chat shows the starters as buttons
  that send the prompt; the composer uses the placeholder.

### P3 Skills

- [x] Session setup: `skills` (up to 10: `name` in lowercase letters, digits and
  `-`, up to 40; `description` up to 300; `content` up to 8,000).
- [x] `skills.load` system function (chat, groups, evaluations); the run trace shows
  the loaded skill. The function-result rule tells the model that skills are its own
  instructions.
- [x] Web: a Skills editor in the agent editor.

### P4 Evaluation details and cache-write prices

- [x] Run one case: `StartEvaluationRunRequest.CaseIds` (optional subset).
- [x] Pass score per suite (`AgentEvaluationSuites.PassScore`, 0.1 to 1, default 0.7).
- [x] Cache-write tokens from the provider (`CacheWriteTokenCount`) through the run
  loop to `AiUsageRecords.CacheWriteTokenCount`; deployment
  `CacheWriteUsdPerMillionTokens` in the model catalog; estimate includes it.
- [x] Web: play button per case, pass score in the suite form, cache-write price in
  the deployment form.

### P5 Migration, tests, documentation

- [x] One product migration for P1, P4 (peers told first).
- [x] Unit tests for each item; Core, platform, product and web suites.
- [x] Documentation: current-state, agent-runtime, todo.

## Evidence log

- 2026-11-20 unit suites: `Lumora.AI.Platform` 128 passed (cache-write tokens read
  from `cache_write_tokens`; prompt cache key per conversation); `Lumora.Core.Tests`
  803 passed, 7 skipped (new `Phase17Tests`: feedback ownership and counts, deleted
  chats leave the counts, starter and skill rules, setup JSON and version snapshot,
  `skills.load` schema and execution, system offering through the registry, no
  grounding rules for skills-only agents, pass score and one-case runs, cache-write
  estimate and price version; `AgentGroupTests` coordinator abilities);
  `lumora-core-web` 233 tests passed (cleaning keeps starters and skills), its
  typecheck and lint of the changed files clean; `lumora-language-web` typecheck clean.
  `Lumora.Language.Tests` 868 passed, 4 skipped, with the new packages.
- Migration `20261119161407_Phase17FeedbackEvalsCacheWrites` (lumora-language):
  seven added columns and one check constraint, nothing else; applied to the local
  database; peers told.

## Follow-up (user, 2026-11-20)

- [x] The agent opens on its own page (`/agents/{id}`, `/agents/new`) instead of a dialog, one concern
  per tab (`?tab=`, user 2026-11-20): General (name, role, instructions, category, visibility,
  models), Functions & ontology, Session setup (with the preview beside it), Knowledge files,
  Evaluations, Sessions, Members. The first three share one sticky Save and keep unsaved edits while
  another tab is open; knowledge files upload on their own. Spacing reviewed on screenshots at
  1440 px and 390 px: session setup parts divided, headings above field labels, buttons wrap, the
  default model shows its name (it showed the deployment ID). The list links each agent's name; its row menu opens the matching tab. Rights are
  shared by the list and the page (`useAgentRights`).
- [x] Usage meter: the percentage shows one decimal below 10 %. The cost was already token-based;
  at the test prices (1 USD per million tokens in, cached and out) one turn costs about 0.0045 USD,
  0.6 % of the 0.75 USD Pro session, which the meter rounded to 1 %.
- [x] Evaluations count against the limits (start refused at the limit; one usage row per answered
  case with its grading, `AiUsageRecords.EvaluationRunId`). Migration `20261120031331_EvaluationUsageRecords`, added
  after the peer session's Jobs migration so each holds only its own changes; applied locally after a
  backup (`local/db-backups/pre-evaluation-usage-20261120101338.dump`); API rebuilt and restarted;
  `Lumora.Language.Tests` 868 passed.
- [x] Fixed (found by the user in the browser): a rating answered 200 but was not saved, because the
  API's context does not track queries by default and the repository read the answer untracked. The
  repository now asks for tracking; the feedback test runs with no-tracking as in the API.
- [x] Members (user, 2026-11-20): one search box picks several people and whole departments at once,
  with one role. A department invitation (`AgentDepartmentGrants`, migration
  `20261120042511_AgentDepartmentGrants`) gives the department's direct members its role, also to
  people who join later; leaving the department removes it. A personal invitation can raise it: the
  effective role is the highest of both (`AgentMemberRepository.GetRoleAsync`/`GetRolesForUserAsync`,
  so every access check and agent list follows). API: `/api/agents/{id}/members/departments`
  (list, candidates, add, change role, remove). Sub-departments do not inherit.
- [x] Evaluations tab reorganised: a three-step "how it works", a suite picker with a settings dialog
  (name, pass score), and two sub-tabs: cases (list, an "Add case" dialog explaining each check, one's
  own not-helpful answers to add) and runs and results. The raw run-ID promotion field was dropped
  from the UI (the API remains).
- [x] Instructions open in the shared Markdown field's split view at full width; split view now keeps a
  fixed height and scrolls each side (it grew with the text), for every page that uses the field.
- [x] Fixed (2026-11-22, user report): every reply failed with `ProviderUnavailable` after the answer
  had streamed, because the local blob storage (Azurite) was not running and storing a file the code
  interpreter wrote threw out of `ChatGeneratedFileService`, which promised never to fail the reply. A
  failed upload now discards its pending `Files` row (`IFileRepository.Discard`) and the file is
  skipped and logged; the answer is kept. Azurite restarted. Test: `A_file_the_storage_cannot_take_...`.
- [x] The code an agent ran is shown highlighted in the activity panel (`AgentStepDetails.renderCode`
  with the chat's `CodeBlock`), as code in answers is.
- [x] Web search (user, 2026-11-22: "an agent should be able to search the web if I choose it"): a
  selectable `web.search` function, opt-in, hosted by the provider (Azure web search through the
  Responses API `web_search` tool). Trace step per search with its query and pages; cited pages are
  `Web` citations with their URL, listed under the answer. See
  [agent-runtime.md](agent-runtime.md#web-search-existing-2026-11-22). No schema change. Tests:
  platform `WebSearchTests` (tool offered only on request; query, pages and cited pages read from the
  stream), Core chat test (offered only when selected, step, citations, stored citations), group
  coordinator test, web `assistantMarkdown` test. Suites: platform 133, Core 822 (7 skipped),
  product 869 (4 skipped), web 239, AI appkit 101.
- [x] Missing attachments (2026-11-22, user report "the PowerPoint answer had no file"): the API
  started from the IDE had no `Storage` section, so generated files could not be stored and were
  skipped. `appsettings.Development.json` (and the example) now name the local Azurite connection.
- [ ] Realtime voice usage: not counted (no token usage from the realtime session, no audio prices).

## Pending verification

| Item | Needs |
| --- | --- |
| Feedback buttons, starters, skills editor, pass score and one-case run in the browser | The web app against an API restarted with the new packages (no model call for feedback and starters) |
| `skills.load` chosen by the model and the prompt cache key accepted by Azure | One `gpt-5.6-luna` chat turn with an agent that has a skill; `CachedInputTokenCount` on its next turn |
| Cache-write tokens reported by Azure | The same turn: `AiUsageRecords.CacheWriteTokenCount` |
| Evaluation usage rows in PostgreSQL | One evaluation run (migration applied 2026-11-20) |
| Agent page in the browser | Restart the web app with the new package |
| `web.search` on Azure: the tool accepted by `gpt-5.6-luna`, search steps and web citations | One luna chat turn with an agent that has Web search selected (API restarted with the new packages); Azure web search is billed per search |
