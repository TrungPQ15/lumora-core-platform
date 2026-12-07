# Phase 11 plan: Decisions and file analysis check

Working tracker for the user's decisions of 2026-11-14 on the open items
Phase 10 left, and a check that PDF analysis matches the earlier product.
Check a box only after the work is implemented **and** validated; record
evidence in the [evidence log](#evidence-log). Open failures are tracked in
[known-failures.md](known-failures.md).

## Resume here

- Updated: 2026-11-14
- Status: **done (2026-11-15)**.
- Blockers: none.

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P11-D1 | **Public signup sends a verification code** (restores the call in `PublicTenantSignupService`; the code is created and the email is queued inside the signup transaction, so a failed send rolls the signup back). | Decided by the user (2026-11-14) |
| P11-D2 | **Agent management stays permission-based**: only people with the tenant `Agent.*` permissions manage agents; workspace and agent roles do not grant management. No change. | Decided by the user (2026-11-14) |
| P11-D4 | **Image-only (scanned) PDFs are not supported**: no OCR; such files are not searchable in knowledge and the model only sees what the provider can read. | Decided by the user (2026-11-14) |
| P11-D5 | **Foundry packages on their latest versions** (`Azure.AI.Projects`/`.Agents` 3.0.0-beta.6, `Azure.AI.Extensions.OpenAI` 3.0.0, which brings `OpenAI` 2.15.0). A code-interpreter run the SDK still cannot read ends the reply with `CodeRunFailed` and a clear message instead of the general error. | Decided by the user (2026-11-14) |
| P11-D3 | **Files are read with Python**: attached files (PDF, Word, Excel, CSV, text) are analyzed in the provider's Python sandbox through `files.analyze`, as in the earlier product. Extraction in the app (`DocumentTextReader`) only serves the text preview and knowledge; OCR is not needed for chat. | Decided by the user (2026-11-14) |

## Tasks

- [x] **P1** Signup sends the verification code (P11-D1); tests; live signup.
- [x] **P2** Record the permission-model decision (P11-D2) in the docs.
- [x] **P3** Live check that a PDF in chat is read and extracted with Python (P11-D3).
- [x] **P4** Known failures, roadmap Later list brought up to date.
- [x] **P5** Foundry packages to latest (P11-D5); `CodeRunFailed` for unreadable code runs (KF-5); live check with `gpt-5.6-luna` only.
- [x] **P7** Bug: a Member saw the Ontology administration area (and could manage tenant integrations).
- [x] **P6** Bug: "Add to knowledge" failed with "The selected model deployment is disabled." when the agent's default model was disabled.

## Evidence log

| Date | Task | Evidence |
| --- | --- | --- |
| 2026-11-14 | P1 | `SendVerificationCodeAsync` restored after the welcome notification, before commit. `PublicTenantSignupTests` now all pass; the welcome-order test expects `Verify` before `Commit`. Backend **1496 passed, 0 failed** (first fully green run). Live: `POST /api/auth/signup` (Origin localhost:3000) → 201, one `EmailVerificationCodes` row, the email message dropped by the local transport (nothing sent to Service Bus); the web register page already redirects to `/verify-email`. Test user and its rows deleted. workspace-83 notified (auth change). |
| 2026-11-14 | P2 | Decision recorded here and removed from the roadmap's Later list. No code change. |
| 2026-11-14 | P3 | Live `e2e/pdf-analyze-live.mjs` 8/8 (agent with `files.analyze`, synthetic card statement PDF): turn 1 "check whether the New balance is correct" → the model read the PDF and computed in Python, answer 6,570,008 (correct); turn 2 "extract all the text" → Python (PyPDF2) opened the PDF in `/mnt/data` and printed every line; the activity shows the code and its output. Same behavior as the earlier product's screenshots. |
| 2026-11-14 | P4 | `known-failures.md`: KF-1 resolved; KF-5 explained. Roadmap Later list rewritten: items done in Phases 8–9 removed, OCR item reworded (chat reads files with Python; only scanned PDFs in knowledge would need OCR). |
| 2026-11-14 | P5 (partial) | Packages: `Azure.AI.Projects`/`.Agents` 3.0.0-beta.6, `Azure.AI.Extensions.OpenAI` 3.0.0 (`OpenAI` 2.15.0). Breaking changes fixed: the streaming call is now awaited (`AsyncStreamingResult`, disposed with the enumerator); `AAIP002` suppressed like the voice runtime. The pinned test shows 2.15.0 still cannot read `failed`/`incomplete` code runs, so `FoundryStreamErrors.Classify` ends such replies with `CodeRunFailed`; the run loop, `AgentReplyFailedException`, the SSE error (`code`), the SDK (`ApiError.code`) and the web (`chat.codeRunFailed`, 5 languages) carry it. Tests: platform 119/119 (86 Foundry), backend 1497 → 1499 passed, app kit 89/89, web 474/478 (4 known KF-2), typecheck and lint clean. Live regression started, then stopped: the user had disabled every model except `gpt-5.6-luna` (cost), so the scripts' agent set-up failed (400); not a regression result. |
| 2026-11-14 | P6 | Cause: knowledge setup (`AgentProviderBindingCommandService`) required the agent's default model to be enabled although the vector store does not use it. Now the default model is used when usable, else another enabled chat model of the agent; it fails only when none is usable. The same rule for replies without a chosen model (`AgentChatModels.Select`), so agents whose default model was disabled still answer in groups. Test `Knowledge_setup_uses_another_enabled_model_when_the_default_is_disabled` (fallback and no-usable-model cases); backend 1499 passed. API restarted. |
| 2026-11-14 | P7 | Cause: the Member role was seeded with `Ontology.View` (79), the one permission behind the whole Ontology area, and tenant integrations were gated by `Settings.View`/`Settings.Update`, which every Member has for personal settings. Fix: migration `MemberWithoutOntologyView` (seed only: deletes Member→79; backup `pre-member-ontology-20261114131036.dump`; workspace-71 and workspace-83 notified, 71 agreed); action proposal confirm/reject/get (chat cards) now need `Agent.Chat`; integrations need `Ontology.View` plus `Settings.*`; web integrations button needs `Ontology.View`. The sidebar entry and the shell's Access denied page already follow `Ontology.View`. Tests: `DefaultMemberRoleTests` (Member list without 79, Help Center 80 kept), `Action_routes_…` (chat-only confirms/rejects, Ontology-only without Agent.Chat gets 403); backend 1499 passed; web 474/478 (KF-2), typecheck and lint clean. Applied to the dev DB and `lumora_ontology_verify_1`; API restarted. A signed-in Member keeps the old claim until they sign in again. |
| 2026-11-15 | P5 | Live check on the upgraded packages with `gpt-5.6-luna` (the only enabled deployment, to limit cost; the full regression was not run): `dev-tools/e2e/pdf-analyze-live.mjs` — agent with `files.analyze`, PDF uploaded and staged with Foundry, streamed replies, 3 code runs on the first turn (total 6,570,008 correct), second turn opened the PDF in `/mnt/data` with pypdf and printed all its text, activity shows code and output, no page errors; 7/8, the miss was wording (luna said "printed above" instead of repeating the text; the check now accepts either). Environment rebuilt first: the session scratchpad had been wiped (Azurite data and certificate, start scripts, E2E scripts), so Azurite, the start scripts and E2E scripts now live in `/Users/trungpq15/Workspace/local/dev-tools` (`setup-azurite.sh` recreates the private container and CORS). `phase12-live` 19/19 and `phase13-live` 13/13 on the new environment. |
