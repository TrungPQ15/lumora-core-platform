# Copilot instructions

Follow [../AGENTS.md](../AGENTS.md) as the authoritative Core platform rules.

- Keep this repository as the shared Lumora Core platform; do not add product-specific code or references.
- Keep the clean-architecture boundaries between Domain, Application, Infrastructure, API, and Functions.
- Products own their migrations. Call out when a Core model change requires product migrations.
- Preserve stable identifiers, seeded IDs, logging categories, queue names, and permission codes.
- Keep secrets out of source, examples, and logs; use structured operational logging.
- Use `tests/Lumora.Core.Tests` and follow its existing test patterns.
- Do not run git commands, publish packages, create Azure resources, or deploy unless explicitly requested.
