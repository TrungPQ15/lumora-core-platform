namespace Lumora.Core.Application.Features.Agents.Queries;

public sealed record GetAgentByIdQuery(Guid Id, Guid TenantId);