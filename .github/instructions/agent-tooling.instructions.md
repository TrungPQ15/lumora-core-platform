---
description: "Agent documentation-review tooling for the .NET Lumora Core platform; frontend design and browser skills do not apply."
applyTo: "**/*.md"
---

# Agent tooling

Read [project rules](../../AGENTS.md) and [coding rules](../../docs/coding-rules.md)
first. For a requested documentation/prose review, load
[writing-guidelines](../../.agents/skills/writing-guidelines/SKILL.md).
Preserve project terminology, existing formatting, localization, and C# examples;
Vercel documentation preferences do not override the .NET project's conventions.

This is agent-only tooling, not a NuGet/runtime dependency. The supplied Taste,
Vercel React/design, awesome-design-md, and Playwright repositories do not supply
.NET backend implementation guidance. Browser verification belongs in a consuming
frontend, not in this platform's production dependencies or backend unit tests.
Never add product code here. A change to an entity or configuration needs a
migration in every product, so say so in the change summary; do not change
databases.

Fetch only public upstream guidelines; do not transmit private code, prose,
prompts, credentials, or URLs to external services. Report network failures and
defer the review rather than silently claiming compliance.

Sources and hashes are recorded in [skills-lock.json](../../skills-lock.json).
Inspect from this project root with
`DISABLE_TELEMETRY=1 DO_NOT_TRACK=1 npx --yes skills@1.7.4 list`.
Update only this skill when requested:
`DISABLE_TELEMETRY=1 DO_NOT_TRACK=1 npx --yes skills@1.7.4 update writing-guidelines`.
The installer requires Node 22.20+; no Vercel deployment/account tools are installed.
