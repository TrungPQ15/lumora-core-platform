# Lumora Core backend coding rules

Lumora Core owns the shared business rules of every product (identity, tenants and membership,
access control, billing, agents, ontology, files, notifications, help center, audit), their
persistence model, controllers and workflows. Products extend it only through its extension points. Read
[`../AGENTS.md`](../AGENTS.md) and [`../ARCHITECTURE.md`](../ARCHITECTURE.md)
for the full architecture and repository evidence.

## Boundaries

- Keep Domain independent of outer layers. Keep use cases, contracts,
  validators, and application interfaces in Application; EF Core, repositories,
  and external implementation details in Infrastructure; HTTP composition in
  API; and background workers in Functions.
- Shared identity packages provide generic contracts/managers/adapters;
  shared AI packages provide provider integration and generic utilities.
  App-specific tenant, membership, authorization, persistence, and workflows
  stay in Lumora.
- Keep controllers thin. Validate requests in established validators and keep
  persistence/provider calls out of controllers and Domain.
- Do not add business persistence, Lumora entities, controllers, tenancy,
  permissions, or app workflow state to generic platform packages.
- Never add product code (study, ERP…) or a reference to a product here. A product need becomes an
  extension point (see `ARCHITECTURE.md`).

## Data, security, and operations

- Migrations live in the products. A model change here needs a migration in every product after it
  updates the packages: say so in the change summary. Never rename tables or change seeded IDs.
- Do not put secrets in source or example `appsettings` files. Keep real local
  configuration out of source control.
- `AuditLogs` represent business/security audit events, not technical
  telemetry. Keep operational logging structured and free of secrets, tokens,
  connection strings, private URLs, full file contents, and full chat content.
- Use the existing `CorrelationId` / `X-Correlation-ID` flow consistently;
  preserve authoritative IDs across layers.
- Keep failures explicit; do not turn validation, provider, or persistence
  failures into success-shaped fallbacks.

JWT validation rechecks current tenant and platform grants on every request.
For tokens issued before platform claims were separated, an issued `permission`
code can satisfy a platform policy only when the database still confirms that
same platform grant. Tenant-only grants never authorize platform policies;
revoked platform grants stop working immediately, without requiring refresh.

## Organization and validation

- Follow existing feature-first folders, namespaces, naming, and project
  references. Do not rename public identifiers or move layers opportunistically.
- Keep classes and files focused; put validation and helpers in their
  established locations.
- Run focused build/tests when code changes. Documentation-only work does not
  require a build unless documentation validation is configured.
