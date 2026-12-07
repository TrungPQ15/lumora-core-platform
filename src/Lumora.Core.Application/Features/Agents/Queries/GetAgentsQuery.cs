namespace Lumora.Core.Application.Features.Agents.Queries;

public sealed record GetAgentsQuery(Guid TenantId, string? SearchTerm = null);