# Phase 21: Skill packages (folders with SKILL.md, imported from GitHub or a zip)

Source: the user on 2026-11-23, after Phase 20: a chat assistant lets people add skills such as `skill-creator`,
whose folder holds `SKILL.md` plus `agents/`, `references/`, `scripts/` and `assets/`
(`github.com/anthropics/skills`). Status: **built (2026-11-23)**; live check pending (below).

## How such skills work

A skill is a folder: `SKILL.md` starts with YAML front matter (`name`, `description`, optionally `license`), then the
instructions; other files are read only when the instructions point to them (progressive disclosure). The model sees
every skill's name and description, loads `SKILL.md` when a request fits, then opens bundled files as needed, and runs
bundled scripts in its code sandbox. Phase 17 skills already work this way for one text block (`skills.load`).

## Decisions

- P21-D1: a skill package is stored as a plugin with skills only (Phase 20): `SKILL.md`'s body is the skill's content
  (up to 120,000 characters for packages; descriptions up to 1,024), its other text files go to `AgentSkillFiles`
  (path and content). Binary files are skipped and reported. Limits: 200 files and 3 MB of text per skill, 256 KB per
  file, 20 skills per import.
- P21-D2: `skills.load` lists the skill's bundled files; the system function `skills.read_file` returns one of them.
  Scripts are read and, when the agent has the code interpreter, run there by the model; Lumora never runs them.
- P21-D3: import from a public GitHub folder (`github.com/{owner}/{repo}/tree/{ref}/{path}`; the tree API and raw files,
  GitHub hosts only) or a `.zip`/`.skill` upload; a preview lists the skills found (name, description, licence, files),
  administrators pick which to import. Each becomes a plugin labelled after the skill, published by the GitHub owner
  (or "Uploaded"), category "Skills"; importing again replaces it. Imported instructions are trusted as the author's,
  so only people who manage agent tools import, and the dialog says to import only trusted skills. Licences stay with
  the files (front matter `license`, `LICENSE*` files) and are shown.

## Tasks

- [x] Core: `AgentSkillFiles` (plugin, skill, path, text; cascade with the plugin). `SkillPackageParser`: every folder with a
  `SKILL.md` is a package (nested skill folders are their own); front matter with plain, quoted, folded and literal values;
  text files only (UTF-8 without NUL), binaries and oversized files listed as skipped; archives refuse unsafe paths and
  `__MACOSX`, and anything that unpacks past 40 MB. `GitHubSkillPackageFetcher` (api.github.com tree, raw.githubusercontent.com
  files, at most 600 downloads, clear messages for private repositories and rate limits). `SkillImportService`: preview and
  import (one skills-only plugin per skill, labelled after it, publisher = GitHub owner or "Uploaded", category "Skills";
  importing again replaces the instructions and files; a label taken by a server plugin gets `_skill`). Plugin skill rules
  allow 1,024-character descriptions, 120,000-character instructions and a licence (agents' own skills keep their limits).
  Runs give plugin skills their `PluginId` and file paths; `skills.load` lists the files; `skills.read_file` (system) returns
  one (60,000 characters at most); the Skills section says to read bundled files and to run scripts only in the code
  interpreter. API: `skills/preview`, `skills/preview-upload`, `skills/import`, `skills/import-upload` (CAN_MANAGE_AGENT_TOOLS).
  Workspaces may hold 100 plugins.
- [x] Web: Settings › Agents › Plugins › Import skills: a GitHub folder address or a `.zip`/`.skill` upload, a preview (name,
  licence, files, skipped, replaces), a warning to import only trusted skills, then import. Plugin rows show skills and
  licence; editing an imported plugin keeps its licence.
- [x] Migration `20261122175010_Phase21SkillPackages` (one table), peer told first, applied locally after a backup
  (`local/db-backups/pre-phase21-skill-packages-20261123005010.dump`).
- [x] Tests: Core 865 (7 skipped; `Phase21Tests`: parsing, nested skills, binaries, front matter forms, archive safety,
  import and replace, label clash, files listed and read, rules); product 869 (4 skipped), no pending model changes; web 247;
  AI appkit 101; platform 145. The fetcher read `anthropics/skills` live: `skill-creator` (17 bundled files) and
  `frontend-design` (its licence line).

## Pending verification

| Item | Needs |
| --- | --- |
| ~~An agent loads an imported skill, reads a bundled file and follows it~~ | Done 2026-11-23: two luna turns ran `skills.load` and `skills.read_file` (`agents/grader.md`) |
| A bundled script run in the code interpreter | The same agent with `files.analyze` |
