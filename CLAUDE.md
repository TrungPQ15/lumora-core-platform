# Claude Code guide: lumora-core-platform

@AGENTS.md

## Claude Code specifics

- Read `docs/coding-rules.md` before editing. When this repository is opened
  inside the parent Lumora workspace, also follow `../WORKSPACE_RULES.md`.
- `.github/instructions/agent-tooling.instructions.md` applies to Claude Code
  as well; it explains the installed tooling and its limits.

### Skills

Skills are installed under `.agents/skills/` for the skills installer and
Copilot. Claude Code does not discover that folder automatically. When a
task matches, read the skill's `SKILL.md` explicitly before working:

- [`writing-guidelines`](.agents/skills/writing-guidelines/SKILL.md): documentation and prose review
