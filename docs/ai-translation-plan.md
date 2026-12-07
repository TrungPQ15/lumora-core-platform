# Translating content with AI

Source: the owner on 2026-11-28. Email templates exist in five languages, and writing each one by hand is not
practical. The owner wants to write one language and let AI translate the rest. The agent and model are chosen in
Settings › Agents › Assign agents to functions. Other multi-language content should use the same feature.

Status: **built (2026-11-28)**; tested end to end locally, with one live call to `gpt-5.6-luna`.

## What exists

- **Function mapping.** Product functions (`AddAgentProductFunction`) are mapped per tenant to an agent, and optionally
  to one of its models (`IAgentFunctionResolver`). Language maps `speakingExaminer` and `writingReviewer` this way.
- **One-shot model calls.** These go through `IAgentChatRuntime` and are deleted afterwards, as in `IntegratedWritingAi`.
  `IAiFeatureUsageRecorder` records their cost.
- **Content kept per language:**
  - email templates: subject, preheader and HTML body per language, with drafts;
  - Help Center articles: title, summary and Markdown body per locale;
  - Language lessons: localized texts with Vietnamese as the source, and a per-language coverage count.

## Decisions

- **AT-D1: one Core function, "Content translator"** (`contentTranslator`, text). A tenant maps it to an agent and model
  like the other functions. The agent's own instructions are not used; Core supplies the translation instructions.
- **AT-D2: one Core service, `IContentTranslationService`.**
  - Input: items with a key, the text and a format (text, HTML or Markdown), a source language, and up to four target
    languages.
  - Every target language is translated in parallel, in batches of at most about 12,000 characters.
  - The model answers in JSON. Each item is checked:
    - its key is present;
    - its `{{placeholders}}` are unchanged;
    - for HTML, its tags are in the same order;
    - it is not empty.
  - Items that fail are asked again once. Items that still fail are reported, never saved.
  - The cost of every call is recorded under the usage feature `contentTranslation`.
- **AT-D3: permission `CAN_USE_AI_TRANSLATION` (98).** It is a tenant permission; Owner and Admin have it by default.
  Each feature also needs its own edit permission.
- **AT-D4: where it is used.**
  - **Email templates.** "Translate with AI" translates the current language into the chosen languages. It saves them
    as **drafts** to review and publish; nothing is published by AI.
    - Languages that already have their own content are skipped unless "Replace existing text" is ticked.
  - **Help Center articles.** "Translate with AI" fills the other locales of the article form from the locale being
    edited (empty ones only, unless replacing). The article is saved as usual.
  - **Lessons (Language).** "Translate missing" fills every empty translation of the lesson draft from Vietnamese. The
    coverage badges update, and the lesson is saved as usual.
- **AT-D5: no agent assigned.** The buttons stay visible, and explain where to assign the agent.

## What was built

- **Core:**
  - `Features/Translation`: `ContentTranslationService` and the function `contentTranslator`.
    - The service checks each item, retries it once, batches calls, and runs every language in parallel.
    - It checks the plan's usage limits first (`IUsageLimitService`) and records usage as `contentTranslation`.
  - Permission 98 `CAN_USE_AI_TRANSLATION`.
  - `POST /api/ai/translations`.
  - `POST /email-templates/{key}/translate`, which saves drafts and skips languages that have their own text unless
    `replace` is set.
- **Language:** migration `AiTranslationPermission` (backup first:
  `dev-tools/db-backups/before-ai-translation-permission-20261128.dump`).
- **Web (Core):**
  - `features/aiTranslation` provides `AiTranslateDialog` and `useTranslateContentMutation`.
  - The email template editor's button first saves unsaved text in the current language as its draft.
  - The Help Center article editor's button fills the other locales of the form.
  - The mapping panel labels Core's own functions.
- **Web (Language):** the lesson editor has "Translate missing" (`model/studyAiTranslation.ts`).

## Results (2026-11-28)

Test runs: Core 937, Language 873, core web 255, language web 315.

`dev-tools/e2e/ai-translation-live.mjs` made **one** model call with `gpt-5.6-luna` (355 input and 192 output tokens,
about $0.0005):

- Without an agent, the dialog says to assign one and links to Settings › Agents.
- The test then **assigned "Content translator" to heroic-agent** (its default model, LumoraChat = `gpt-5.6-luna`), and
  left it assigned.
- A short English template became a Vietnamese draft that kept its placeholders and tags. Nothing was published, and the
  other languages were untouched.
- The usage was recorded as `contentTranslation`.

`ai-translation-ui.mjs` passed 3/3 without a model call: Settings lists the function, and the Help Center and lesson
editors show their buttons.
