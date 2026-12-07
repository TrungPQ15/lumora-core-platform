using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Domain.Enums;
using System.Text.Json;

namespace Lumora.Core.Application.Features.Agents.Commands;

public sealed record CreateAgentCommand(
    Guid TenantId,
    Guid CreatedByUserId,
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