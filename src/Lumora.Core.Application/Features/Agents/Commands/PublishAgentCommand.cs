namespace Lumora.Core.Application.Features.Agents.Commands;

// ActorUserId: who publishes; recorded on the agent version the publish creates (Phase 16).
public sealed record PublishAgentCommand(Guid Id, Guid TenantId, Guid ActorUserId = default);