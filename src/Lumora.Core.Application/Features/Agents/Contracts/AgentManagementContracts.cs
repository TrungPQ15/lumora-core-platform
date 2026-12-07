using Lumora.Core.Domain.Enums;
using System.Text.Json;

namespace Lumora.Core.Application.Features.Agents.Contracts;

// One ontology an agent works with. A null VersionId follows the latest published version. ActionTypes limits which of
// the ontology's action types the agent may propose; null allows all of them.
public sealed record AgentOntologyRequest(Guid PackId, Guid? VersionId = null, IReadOnlyList<string>? ActionTypes = null);

// The agent's ontologies, all alike (Phase 25). On update an omitted scope keeps them and an empty list removes them.
public sealed record AgentOntologyScopeRequest(IReadOnlyList<AgentOntologyRequest>? Packs);

// What the chosen ontologies would give the agent: why they cannot be combined, and which ones do not fit whole into
// the instructions.
public sealed record AgentOntologyCheckResponse(IReadOnlyList<string> Issues, IReadOnlyList<Guid> TruncatedPackIds);

public sealed record AgentDeploymentModelRequest(
    Guid AiModelDeploymentId,
    bool IsDefault,
    double? Temperature = null,
    int? MaxTokens = null);

public sealed record CreateAgentRequest(
    string Name,
    string? Description,
    Guid? CategoryId,
    string? Instructions,
    IReadOnlyList<AgentDeploymentModelRequest> DeploymentModels,
    AgentOntologyScopeRequest? Ontology = null,
    JsonDocument? Metadata = null,
    AgentVisibility Visibility = AgentVisibility.Private,
    IReadOnlyList<string>? Functions = null,
    Sessions.AgentSessionSetup? SessionSetup = null);

// SessionSetup: null keeps the agent's setup; an empty object clears it.
public sealed record UpdateAgentRequest(
    string Name,
    string? Description,
    Guid? CategoryId,
    string? Instructions,
    IReadOnlyList<AgentDeploymentModelRequest>? DeploymentModels = null,
    AgentOntologyScopeRequest? Ontology = null,
    JsonDocument? Metadata = null,
    AgentVisibility? Visibility = null,
    IReadOnlyList<string>? Functions = null,
    Sessions.AgentSessionSetup? SessionSetup = null);

public sealed record AgentDeploymentModelResponse(
    Guid Id,
    Guid AiModelDeploymentId,
    string DisplayName,
    string ModelName,
    string DeploymentName,
    AiModelType Type,
    bool IsDefault,
    bool IsEnabled,
    double? Temperature,
    int? MaxTokens,
    JsonDocument? Metadata);

public sealed record AgentOntologyResponse(
    Guid PackId,
    string PackApiName,
    string PackDisplayName,
    Guid? VersionId,
    int? VersionNumber,
    IReadOnlyList<string>? ActionTypes = null);

public sealed record AgentOntologyScopeResponse(IReadOnlyList<AgentOntologyResponse> Packs);

public sealed record AgentResponse(
    Guid Id,
    Guid TenantId,
    string Name,
    string? Description,
    Guid? CategoryId,
    string? Instructions,
    AgentStatus Status,
    bool IsPublished,
    DateTime? PublishedAt,
    Guid? CreatedByUserId,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? ArchivedAt,
    JsonDocument? Metadata,
    IReadOnlyList<AgentDeploymentModelResponse> DeploymentModels,
    IReadOnlyList<AgentProviderBindingResponse> ProviderBindings,
    AgentVisibility Visibility = AgentVisibility.Private,
    AgentAccessResponse? Access = null,
    IReadOnlyList<string>? Functions = null,
    AgentOntologyScopeResponse? Ontology = null,
    string? CategoryName = null,
    Sessions.AgentSessionSetup? SessionSetup = null);

public sealed record AgentListItemResponse(
    Guid Id,
    Guid TenantId,
    string Name,
    string? Description,
    Guid? CategoryId,
    AgentStatus Status,
    bool IsPublished,
    DateTime? PublishedAt,
    Guid? CreatedByUserId,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? ArchivedAt,
    IReadOnlyList<AgentListDeploymentModelResponse> DeploymentModels,
    AgentVisibility Visibility = AgentVisibility.Private,
    AgentAccessResponse? Access = null,
    string? CategoryName = null,
    // The inputs a new chat session asks for and the agent's initial message (Phase 16); null when it has none.
    IReadOnlyList<Sessions.AgentInputDefinition>? SessionInputs = null,
    string? InitialMessage = null,
    // The latest published version (Phase 16); null when the agent was never published.
    int? LatestVersionNumber = null,
    // Phase 17: what an empty chat offers (the message box placeholder and example prompts); null when none.
    string? InputPlaceholder = null,
    IReadOnlyList<string>? StarterPrompts = null,
    // Phase 18: the agent remembers people (memory.update), so the chat offers "what it remembers about you".
    bool UsesMemory = false,
    // Phase 20: the plugins the agent chose, so the chat can offer Connect for the ones each person signs in to.
    IReadOnlyList<Guid>? PluginIds = null,
    // Whether the agent also takes each person's own plugins.
    bool PersonalPlugins = false,
    // Whether the chat leaves out the function calls under the agent's replies.
    bool HideFunctionCalls = false);

// What the current user may do with one agent; Role is null when access only comes from visibility or permissions.
// 2026-11-27: Permissions are the caller's own agent permissions (AGENT_USE, …); Grantable the ones they may give.
// Role stays for earlier clients (the closest of Use / Manage / Owner).
public sealed record AgentAccessResponse(
    AgentMemberRole? Role,
    bool IsCreator,
    bool CanChat,
    bool CanManage,
    bool CanDelete,
    bool CanManageMembers,
    IReadOnlyList<string>? Permissions = null,
    IReadOnlyList<string>? Grantable = null);

public sealed record AgentListDeploymentModelResponse(Guid AiModelDeploymentId, string DisplayName, bool IsDefault);

public sealed record GetAgentsQueryParameters(string? SearchTerm = null);