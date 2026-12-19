# Phase 14 plan: Settings and open product decisions

Working tracker for the user's answers of 2026-11-15. Items that wait for the
user stay unchecked with what is needed. Check a box only after the work is
implemented **and** validated; record evidence in the [evidence log](#evidence-log).

## Resume here

- Updated: 2026-11-16
- Status: **done (2026-11-16)**. Staging deployment is the user's (P14-D2).
- Blockers: none.

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P14-D1 | **Retention in Settings**: an administrator sets, per tenant, how many days the files of archived agents are kept (0 = kept while archived; presets 1, 7, 15, 30, 60, 90 or any number up to 3650). Changing it needs `CAN_DELETE_AGENT` (it deletes files), viewing it `CAN_VIEW_AGENT`. Replaces the `Retention:ArchivedAgentFileDays` configuration key. | Decided by the user (2026-11-15) |
| P14-D2 | Staging deployment, including the migrations of Phases 8–14: the user checks and deploys later. | Decided by the user (2026-11-15) |
| P14-D3 | Do nothing the earlier product does not do (no reading of the mapped database); delete the reference files (the API copy and the two sample `.ttl` files) when the parity work ends. | Decided by the user (2026-11-15) |
| P14-D4 | Ontologies from `.ttl` files are for agents to use (names, structure, generated spec), not the operational runtime; they stay as they are. "Enable operational" is not needed now. | Decided by the user (2026-11-16) |
| P14-D5 | No thumbnails or page images: the user meant viewing an image larger. Clicking an image attachment in chat opens it fitted to the screen, with Download. No new package. | Decided by the user (2026-11-16) |
| P14-D6 | Fix KF-2 (the other session's work has stopped). | Approved by the user (2026-11-16) |
| P14-D7 | Voice with function calls: **not supported**. When the user asks for something that needs functions (knowledge, files, business data, actions), the voice agent says in the user's language that this is not available in voice mode yet and suggests the text chat. Superseded on 2026-12-19: voice runs the Lumora agent with its conversation functions (`docs/voice-chat-plan.md`). | Decided by the user (2026-11-16) |
| P14-D8 | Code blocks in chat: Shiki highlighting (light and dark themes), the language in lowercase (`python`, `c#`), Copy; ` ```mermaid ` blocks switch between the code and the diagram (Mermaid, strict security) in a viewer with download (SVG), full screen, pan, zoom and reset. New packages `shiki@4.6.0`, `mermaid@12.2.0` (latest versions at least two weeks old), loaded only when a block appears. | Requested by the user (2026-11-16) |
| P14-D9 | Pinned question in chat (as in Claude): while scrolling, the user message whose reply is being read stays at the top, cut to two lines with "…"; clicking it scrolls to the message. | Requested by the user (2026-11-16) |

## Tasks

- [x] **P1** Retention in Settings (P14-D1): table, per-tenant worker, API, SDK, Settings panel, 5 languages, tests.
- [x] **P2** Enable operational: not needed (P14-D4).
- [x] **P3** View images larger in chat (P14-D5).
- [x] **P4** KF-2 mock fixed (P14-D6).
- [x] **P5** Reference files deleted; tests use a made-up sample (P14-D3).
- [x] **P6** Voice says functions are not available and suggests chat (P14-D7).
- [x] **P7** Code blocks: highlighting, language, Copy, Mermaid viewer (P14-D8).
- [x] **P8** Pinned question in chat (P14-D9).

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-15 | P1 | `AgentRetentionSettings` (one row per tenant; migration `Phase14AgentRetentionSettings`, backup `pre-phase14-20261115234318.dump`); the worker joins each tenant's period (`ListArchivedWithFilesAsync(now)`), tenants without a row or with 0 are skipped; `GET/PUT /api/settings/agent-retention` (`CAN_VIEW_AGENT` / `CAN_DELETE_AGENT`, 0–3650, audit `AgentRetentionSettingsUpdated`); SDK `getRetentionSettings`/`updateRetentionSettings`; web `AgentRetentionPanel` in Settings (presets, custom, read-only without delete permission); 16 strings in 5 languages. Tests: Phase 9 retention test rewritten (off by default, 0 does nothing, out of range refused, 30 days releases only this tenant's old agent); web `agentRetentionSettings.test.mjs` (visible only with `CAN_VIEW_AGENT`; messages in 5 languages). Backend 1509/1509; app kit 89/89; web 480/484 (4 known KF-2); typecheck and lint clean. Live `dev-tools/e2e/retention-live.mjs` 6/6 (no Azure calls): 15 days saved, 4000 refused in the form and by the API, 45 days saved, restored to 0. |
| 2026-11-16 | P3 | `ChatAttachmentList`: the inline image preview is a button that opens a dialog with the image fitted to the screen (max 95vw × 78vh) and a Download link; shared by agent and group chat. 2 strings in 5 languages. `chatAttachmentLifecycle.test.mjs` finds the close button by its label (the image button now comes first) and checks the view-larger button. Not checked live: showing a sent attachment needs a sent message (a model call) and the pre-reset blobs are gone. |
| 2026-11-16 | P4 | `tests/support/learnerPagesHarness.mjs` mocks `useInviteUserMutation`. Web **484/484** (first fully green run), typecheck and lint clean. |
| 2026-11-16 | P6 | `AgentVoiceChatService.VoiceLimitsInstruction` is added once as a system message when the voice session is first ready (the same `AddSystemInstructionsAsync` the speaking runner uses). Voice agents are existing Foundry agents, so this is the one place Lumora can add it. Test: the voice chat test checks the instruction is sent exactly once; voice and speaking tests 73/73. Not checked live (realtime voice costs Azure credit). |
| 2026-11-16 | P7 | `codeHighlight.ts` (Shiki, aliases such as `c#`/`py`/`ts`, unknown languages stay plain); `codeBlock.tsx` (`CodeBlock`, `MermaidDiagram`, `DiagramViewport`: opens fitted to the box, drag or arrow buttons to pan, zoom buttons or Ctrl+wheel, reset, SVG download, full-screen dialog); `AssistantMarkdown` renders fenced blocks through it (agent chat, group chat, spec preview), inline code unchanged. 17 strings in 5 languages. Tests in `assistantMarkdown.test.mjs` (labels, Copy, Mermaid toggle, escaping, Shiki output with `--shiki-dark`). Live `dev-tools/e2e/code-blocks-live.mjs` on a seeded thread (no model calls): highlighting, `c#` label, Copy to clipboard, diagram drawn and fitted, zoom/pan/reset, download `diagram.svg`, full screen, Show code. |
| 2026-11-16 | P8 | `pinnedPrompt.ts` (`pinnedPromptId`: last user message above the view) and `ChatPinnedPrompt` (two-line clamp; button named "Go to your message"); the chat page updates it on scroll and scrolls to the message on click (smooth unless reduced motion). 1 string in 5 languages. Test `chatPinnedPrompt.test.mjs`; `floatingAgentChat.test.mjs` mocks the new modules. Live in the same script: nothing pinned at the top, first question pinned and clamped, click scrolls to it, second question pinned at the end. Web **488/488**, typecheck and lint clean; 21/21 live checks. |
| 2026-11-16 | Review | Architecture docs checked against source. Fixed stale labels and claims: Workspace, agent scope, `objects.query`, `actions.propose`, `action.proposed`, group tools, function-backed rules (four, not two), side effects through automations, PDF/Word text, voice (no functions) were still marked Target or wrong; action authorization is by workspace role (no per-action permission list: now marked Target); agent tools are the four registered functions (no clarification tool: Target); shares do not open object data or actions; JSON import left the UI in Phase 12; removed entities listed as current. Core claims verified in code: agents query with the user's identity and the object security policies; data needs workspace Viewer; actions apply in one transaction with the action log; automations retry outbox rows up to 5 times. |
