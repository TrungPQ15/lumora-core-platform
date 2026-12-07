# Lumora Core platform: agent guidance

Read `../WORKSPACE_RULES.md` and this file before changing code.

- This repository is Lumora Core for .NET, shipped as **private** NuGet packages to every Lumora
  product. Never add product code (study, ERP, …) or a reference to a product project here.
- Keep the clean-architecture layers: Domain (entities, enums, interfaces), Application (use cases,
  contracts, validators, ontology engine, agent runtime), Infrastructure (EF Core, repositories,
  provider adapters), Api (controllers, middleware, startup), Functions (background triggers).
- Products extend Core only through its extension points (`AddLumoraCore<T>()`,
  `CoreDbContext` inheritance, `AddLumoraPermissionPolicies`, `HasPermissionSeed`,
  `AddAgentProductFunction`, `AddLumoraJob`, `IUserDataReference`). Add a new extension point here rather than a
  product special case.
- Changing an entity or configuration changes every product's database: say so in the change
  summary, so each product adds a migration after updating the packages. Never rename tables or
  change seeded IDs.
- Keep string identifiers stable (data protection application name comes from the product,
  logging categories, queue names, permission codes).
- Tests: `tests/Lumora.Core.Tests` (Core alone, through `CoreTestDbContext : CoreDbContext` and
  `InMemoryAppDb`; sample files in `tests/Lumora.Core.Tests/Samples`, example packs in
  `docs/ontology/examples`). Tests that need a product (its tables, permissions, host or
  migrations) stay in that product's repository.
- Validation: `dotnet test Lumora.Core.Platform.sln`, then `scripts/pack-local.sh` and the product
  tests (for example `dotnet test` in `lumora-language`).
- Never run git commands, publish packages, create Azure resources or deploy without an explicit
  request.
- The LumoraOntology architecture, its phase plans and the open-work list are in `docs/ontology/`; Core feature plans (help center, billing, voice, mobile auth, logging, the Core split) are in `docs/`.
