# Lumora Core architecture

Lumora Core is the shared platform of every Lumora product: identity and accounts, tenants, access
control, billing, agents and chat, the LumoraOntology engine, files, notifications, help center and
audit. It is a feature-first Clean Architecture library set shipped as private NuGet packages; a
product (for example `lumora-language`) hosts it, adds its own features and owns the database
migrations.

## Layers

```text
Lumora.Core.Api             Core controllers, middleware, auth, permission policies, AddLumoraCore/UseLumoraCore
Lumora.Core.Application     use cases, service-level CQRS, contracts, validation, Result types, ontology engine, agent runtime
Lumora.Core.Domain          entities, enums, domain rules, repository contracts
Lumora.Core.Infrastructure  EF Core/PostgreSQL (CoreDbContext), repositories, provider adapters
Lumora.Core.Functions       Core background functions (email, invitations, agent file ingestion)
```

Reusable provider contracts, Microsoft Foundry SDK adapters, pure ingestion utilities and testing
fakes live in `lumora-ai-platform`; provider-neutral identity contracts in
`lumora-identity-platform`. Core references them; they never reference Core. Keep Domain
independent, do not add reverse layer dependencies, and never let Core reference a product.

## Product extension points

A product extends Core only through: `AddLumoraCore<TDbContext>()` with `LumoraCoreOptions`; a
database context that inherits `CoreDbContext` (registered with `AddLumoraDbContext<T>()` in every
host); `AddLumoraPermissionPolicies` and `HasPermissionSeed` for its permissions;
`AddAgentProductFunction` for agent functions it maps; `AddLumoraJob<T>()` for background jobs that
platform admins schedule on the Job schedule page; `IUserDataReference` to protect accounts
that hold product data; `AddLumoraCoreFunctions<T>()` in its Functions host. See
[`docs/core-split-plan.md`](docs/core-split-plan.md) and [`docs/job-schedule-plan.md`](docs/job-schedule-plan.md).

## Feature Layout

```text
Features/{Feature}/
  Controllers/              # API only
  Commands/                 # meaningful application write use cases
  Queries/                  # read-only application use cases
  Contracts/
  Interfaces/
  Validators/
  Services/
  Configurations/           # Infrastructure only
  Repositories/             # Infrastructure implementations
```

Use the smallest feature-first structure that fits the work. The repository uses service-level CQRS, not MediatR. Pass CancellationToken through controller, Application, repository, and EF calls. Use FluentValidation for app request/command shape, Application services for business rules, and the existing `Result`/`AppError` mapping for expected app failures. Platform provider boundaries separately use guard validation and `AiResult`; keep those rules aligned without adding FluentValidation to platform Abstractions.


## Tenant Boundary

`TenantEntity` is the root security/data boundary; each Tenant represents one website/portal. `TenantDomainEntity` resolves normalized hosts and `TenantUserEntity` represents membership. `UserEntity` is global and has no TenantId. Company, Branch, and TenantGroup are deferred. A tenant claim alone is not proof of active membership. Tenant-owned reads and writes must validate tenant membership and resource scope in Application.


## AuditLogs

AuditLogs are append-only tenant business/security records, separate from Application Insights technical telemetry. TenantId is required. The source model uses composite key `(Id, CreatedAt)` and tenant/time indexes to support future monthly PostgreSQL range partitioning by CreatedAt. Metadata maps to jsonb; raw audit rows are never cached. `GET /api/audit-logs` merges system/payment sources with database paging, filtered summaries, `Audit.View`, and Application membership checks. New payments capture their initiating tenant; legacy payment rows with unknown tenant stay unassigned and are excluded from tenant audit reads. Unstructured metadata, payment messages and idempotency keys are withheld from the read DTO. Retention jobs and partition SQL remain deferred. Platform/system events use the documented PlatformTenant/SystemTenant strategy, not a null TenantId; no technical tenant is seeded yet.


## Subscription pricing and AI cost estimates

New subscription purchases cost USD 50/month, 300/six months, or 600/year.
`GET /api/subscriptions/plans` is the frontend price source. Existing payments
retain their original amount on idempotent retry; existing subscriptions and
learning entitlement rules are unchanged. Payment writes check membership and
record tenant scope; subscription entitlement remains account-wide.

Completed JSON/SSE turns snapshot configured deployment token rates and a
pricing version. Costs are estimates, not provider invoices or customer charges.
Missing pricing or provider usage is explicit, never fabricated as a free turn.
**Partially implemented:** Per-turn token-usage persistence is implemented in
source; schema rollout is pending. Cost estimates and aggregates are a separate
feature/schema path, are not a financial ledger, and need their migration and
runtime status stated separately.
`GET /api/ai/usage` exposes bounded UTC-date, tenant-scoped admin aggregates
under `Audit.View` plus active membership.
Chat subscription gating, credits, overage billing, spending caps, session
restrictions and account-sharing detection are not enabled by this change.
The required additive schema changes have no generated/applied migration,
as requested; runtime rollout must wait for a separately authorized migration.


## Manage Agents

Agent, deployment model, tool, ontology binding, and retained knowledge-file records include TenantId. `CreatedByUserId` is the creator identity. The active API uses tenant-scoped aggregate commands/queries for create, list, detail, update, publish, and archive. `AgentToolEntity` is the current tool model; the older AgentFunction CRUD stack is removed from active source. Agent status includes Draft, Ready, Published, Archived, and Failed. Publishing requires exactly one enabled default deployment model; updates do not publish automatically.

The Lumora AI model catalog remains app DB data; it registers existing deployments and does not create them. Agent chat selection requires `Type = Chat`, enabled and admin-visible. Provider credentials/endpoints belong to app configuration/Key Vault, never the catalog or Metadata.

Microsoft Foundry provider ports/adapters and reusable ingestion utilities are in `lumora-ai-platform`; the package has no business persistence or orchestration layer. Lumora owns model selection, agent provisioning lifecycle, provider bindings, tenant/user scope, chat persistence, and ingestion job/managed File Search workflow. Foundry Prompt/Text provisioning and JSON/SSE chat use platform adapters behind app facades. Chat stores per-turn model IDs, actual provider token usage, owned verified attachments and session lifecycle. Rename/archive/restore/soft-delete and private create-only uploads remain app responsibilities. Hosted-code provisioning, custom vector indexing, and billing are deferred; usage estimates and aggregates follow the separate feature/schema path above. Realtime chat/audio endpoints do not belong in Functions. See [current state](docs/ontology/current-state.md) and [data and files](docs/ontology/data-and-files.md); the generated chat migration is review-only and has not been applied.

**Implemented:** Tenant-scoped JSON and SSE chat paths and session/message
persistence are implemented in source. Migration rollout and live
PostgreSQL/Foundry validation remain outstanding.

**Implemented:** The API's SSE text-streaming path is implemented and covered
by tests; live Foundry and time-to-first-token validation remain outstanding.

**Partially implemented:** Foundry-managed File Search is the documented
retrieval path. Custom vector indexing/writers and ontology-backed retrieval
are deferred; live retrieval validation remains outstanding.

**Partially implemented:** File Search over Agent Knowledge is the current
documented RAG path.

**Deferred:** Chat-attachment promotion into Agent Knowledge and its separate
ingestion flow remain deferred.

**Unknown, verify against source.** Verify the worker's actual stages against
source. Then document each completed stage separately; keep live Blob/Foundry
validation and unimplemented stages explicit.

**Partially implemented — LumoraAgent Runtime:** direct chat runs a tool loop
with the `knowledge.search` ontology function, citations, reasoning summaries
and a persisted activity trace (Phase 1). Agent ontology
binding is a configuration foundation. Ontology schema loading, request
mapping, data queries, action routing, and writeback are target capabilities,
not claims of current implementation. See the [LumoraOntology
architecture](docs/ontology/README.md) and its [roadmap](docs/ontology/roadmap.md).

**Target / proposed — Lumora Activity Trace:** Per-call tool/function/ontology
trace events are a target. Existing operational tracing and provisioning audit
events are limited; upload/worker audit hooks remain deferred. Keep business
audit records distinct from technical telemetry.


## Persistence

Use feature-specific table-name constants from `Lumora.Core.Infrastructure.Constants`. Map Metadata and structured JSON fields to PostgreSQL `jsonb`. Add indexes for real query shapes and prefer restrictive deletes for tenant-owned roots. The current checked-in migration chain and model snapshot are the design-time source of truth; do not regenerate a baseline or modify prior migrations for an additive change. The authorized chat migration follows `20261016171010_UpdateSchemaModelschatmsg` and backfills existing chat data. Generating/reviewing a migration does not authorize applying it; PostgreSQL execution and rollout require separate human review.


## API Conventions

Use public route constants in controller attributes and matching permission policies for protected actions. Keep request/response DTOs separate from Domain entities. Map expected failures with `ResultExtensions`; keep business decisions out of controllers. Do not return secrets, provider keys, private URLs, or sensitive audit metadata.


## Validation

```bash
dotnet test Lumora.Core.Platform.sln
scripts/pack-local.sh
```

Then build and test the products on the new packages. Leave changes unstaged for human review.
