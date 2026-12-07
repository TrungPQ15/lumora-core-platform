# Lumora Core platform (.NET)

Private NuGet packages shared by every Lumora product: identity and accounts, tenants, access
control, billing, agents and chat, the LumoraOntology engine (packs, objects, actions, rules,
automations, integrations, agent functions), files, notifications, help center, audit and the
Core background functions. A product repository (for example `lumora-language`) installs these
packages; it never contains their source.

| Package | Contents |
| --- | --- |
| `Lumora.Core.Domain` | Core entities, enums, constants, repository interfaces |
| `Lumora.Core.Application` | Core use cases, contracts, validators, the ontology engine and agent runtime |
| `Lumora.Core.Infrastructure` | `CoreDbContext`, repositories, provider adapters, `AddLumoraDbContext<T>()` |
| `Lumora.Core.Api` | Core controllers, middleware, `AddLumoraCore<T>()` / `UseLumoraCore()` |
| `Lumora.Core.Functions` | Core Azure Functions (email, invitations, agent file ingestion), `AddLumoraCoreFunctions<T>()` |

## Build and pack locally

```sh
dotnet build Lumora.Core.Platform.sln
scripts/pack-local.sh            # packs into ../../packages/nuget (no publishing)
```

`/Users/trungpq15/Workspace/local/dev-tools/pack-local-nuget.sh` packs this repository together with its
dependencies (`lumora-ai-platform`, `lumora-identity-platform`). Products read that folder through
their `nuget.config`. Releases to private GitHub Packages are automated from `main`; see
[`docs/package-publishing-plan.md`](docs/package-publishing-plan.md). Never publish to a public feed.

## How a product uses Core

```csharp
// Program.cs of the product API
builder.Services
    .AddLumoraCore<AppDBContext>(builder.Configuration, builder.Environment, options =>
    {
        options.ApiTitle = "Lumora Language API";
        options.DataProtectionApplicationName = "Lumora.Language"; // never change it once released
    })
    .AddLumoraLanguage(); // the product's own services
app.UseLumoraCore();
```

- The product's database context inherits `CoreDbContext` and adds its tables. Migrations live in
  the product: after updating these packages, the product adds a migration if the Core model changed.
- Extension points: `AddLumoraPermissionPolicies` and `HasPermissionSeed` (product permission IDs
  from 1000 up), `AddAgentProductFunction`, `IUserDataReference`, `LumoraCoreOptions`.
- Core never references a product. Versions: one `Version` for all packages in
  `Directory.Build.props`; products pin it with `LumoraCoreVersion`.

Design documents: `docs/ontology/` (LumoraOntology architecture, phase plans, open work) and `docs/` (Core split, logging, help center, billing, voice, mobile auth).
