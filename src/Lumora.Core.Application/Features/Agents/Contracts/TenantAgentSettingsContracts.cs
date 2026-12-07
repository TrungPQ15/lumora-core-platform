using Lumora.Core.Application.Features.Ontology.Contracts;

namespace Lumora.Core.Application.Features.Agents.Contracts;

public sealed record TenantAgentCategoryResponse(Guid Id, string Name, int SortOrder, int AgentCount);

/// <summary>
/// A tenant's agent categories (in order) and the function tools its agents may call. AllowedFunctions null means
/// every tool in <see cref="Functions"/> (the full catalog) is allowed.
/// </summary>
public sealed record TenantAgentSettingsResponse(
    Guid TenantId,
    IReadOnlyList<TenantAgentCategoryResponse> Categories,
    IReadOnlyList<string>? AllowedFunctions,
    IReadOnlyList<OntologyFunctionResponse> Functions,
    int PersonalPluginLimit);

/// <summary>One category in the new order: an existing one by id (renamed if the name changed) or a new one.</summary>
public sealed record TenantAgentCategoryInput(Guid? Id, string? Name);

/// <summary>The complete, ordered list; categories left out are deleted and their agents become uncategorized.</summary>
public sealed record UpdateTenantAgentCategoriesRequest(IReadOnlyList<TenantAgentCategoryInput>? Categories);

/// <summary>Null allows every function tool; a list (even empty) allows only those.</summary>
public sealed record UpdateTenantAgentFunctionsRequest(IReadOnlyList<string>? AllowedFunctions);

/// <summary>How many personal plugins each person may have on; 0 turns personal plugins off.</summary>
public sealed record UpdateTenantAgentPersonalPluginsRequest(int? Limit);
