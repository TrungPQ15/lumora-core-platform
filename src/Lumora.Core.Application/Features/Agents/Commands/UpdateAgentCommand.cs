using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Domain.Enums;
using System.Text.Json;

namespace Lumora.Core.Application.Features.Agents.Commands;

public sealed record UpdateAgentCommand(
    Guid Id,
    Guid TenantId,
    string Name,
    string? Description,
    Guid? CategoryId,
    string? Instructions,
    IReadOnlyList<AgentDeploymentModelRequest>? DeploymentModels = null,
    AgentOntologyScopeRequest? Ontology = null,
    JsonDocument? Metadata = null,
    AgentVisibility? Visibility = null,
    IReadOnlyList<string>? Functions = null,
    // The user making the change; checked against the access of a newly selected ontology pack.
    Guid ActorUserId = default,
    // Null keeps the agent's session setup; an empty setup clears it.
    Sessions.AgentSessionSetup? SessionSetup = null);