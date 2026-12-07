using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Sessions;

public sealed record AgentSessionEventResponse(
    long Sequence, string Type, string Actor, Guid? ActorUserId, Guid? RunId, JsonElement? Payload, DateTime CreatedAt);

// A message the timeline refers to; content is bounded.
public sealed record AgentSessionTimelineMessage(Guid Id, AgentChatMessageRole Role, AgentChatMessageKind Kind, string Content, DateTime CreatedAt);

// A session's timeline (Agent Manager's session view): the session, its events in order and the messages they name.
public sealed record AgentSessionTimelineResponse(
    AgentChatSessionResponse Session,
    IReadOnlyList<AgentSessionEventResponse> Events,
    IReadOnlyList<AgentSessionTimelineMessage> Messages);

public interface IAgentSessionViewService
{
    // Sessions of the agent started by automations, for the agent's managers (P16-D2: personal chats stay private).
    Task<Result<IReadOnlyList<AgentChatSessionResponse>>> ListForManagerAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);

    // The session's timeline. Its owner may always read it; a manager (canManage, checked by the caller) only when the
    // session did not start in a person's chat.
    Task<Result<AgentSessionTimelineResponse>> GetTimelineAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId,
        bool canManage, CancellationToken cancellationToken);
}

public sealed class AgentSessionViewService(
    IAgentChatSessionRepository sessions,
    IAgentSessionEventRepository events) : IAgentSessionViewService
{
    public const int MaxSessions = 100;
    public const int MaxEvents = 500;
    public const int MaxMessageChars = 4000;

    public async Task<Result<IReadOnlyList<AgentChatSessionResponse>>> ListForManagerAsync(Guid tenantId, Guid agentId,
        CancellationToken cancellationToken)
    {
        var items = await sessions.ListForAgentAsync(tenantId, agentId, AgentSessionOrigin.Automation, MaxSessions, cancellationToken);
        return Result<IReadOnlyList<AgentChatSessionResponse>>.Success(
            items.Select(session => AgentChatQueryService.SessionResponse(session, session.Title)).ToArray());
    }

    public async Task<Result<AgentSessionTimelineResponse>> GetTimelineAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId,
        bool canManage, CancellationToken cancellationToken)
    {
        var session = await sessions.GetForAgentAsync(tenantId, agentId, sessionId, cancellationToken);
        // A chat belongs to its person; nobody else learns that it exists.
        if (session is null || (session.UserId != userId && (!canManage || session.Origin == AgentSessionOrigin.Chat)))
            return Result<AgentSessionTimelineResponse>.Failure(AgentChatErrors.SessionNotFound);
        var log = await events.ListAsync(tenantId, sessionId, MaxEvents, cancellationToken);
        return Result<AgentSessionTimelineResponse>.Success(new(
            AgentChatQueryService.SessionResponse(session, session.Title),
            log.Select(item => new AgentSessionEventResponse(item.Sequence, item.Type, item.Actor, item.ActorUserId, item.RunId,
                item.Payload?.RootElement.Clone(), item.CreatedAt)).ToArray(),
            session.Messages.OrderBy(message => message.Sequence).Select(message => new AgentSessionTimelineMessage(message.Id,
                message.Role, message.Kind,
                message.Content.Length <= MaxMessageChars ? message.Content : string.Concat(message.Content.AsSpan(0, MaxMessageChars - 1), "…"),
                message.CreatedAt)).ToArray()));
    }
}

public interface IAgentSessionVersionService
{
    // The session's owner moves it to the agent's latest published version (not while it waits for an answer).
    Task<Result<AgentChatSessionResponse>> UseLatestVersionAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId,
        CancellationToken cancellationToken);
}

public sealed class AgentSessionVersionService(
    IAgentChatSessionRepository sessions,
    IAgentVersionRepository versions,
    IAgentSessionEventRepository events,
    IUnitOfWork unitOfWork) : IAgentSessionVersionService
{
    public async Task<Result<AgentChatSessionResponse>> UseLatestVersionAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId,
        CancellationToken cancellationToken)
    {
        var session = await sessions.GetByIdForTenantUserAndAgentAsync(sessionId, tenantId, userId, agentId, cancellationToken, false);
        if (session is null) return Result<AgentChatSessionResponse>.Failure(AgentChatErrors.SessionNotFound);
        if (session.State != AgentSessionState.Idle) return Result<AgentChatSessionResponse>.Failure(AgentChatErrors.SessionReadOnly);
        var latest = await versions.GetLatestAsync(tenantId, agentId, cancellationToken);
        if (latest is null || latest.Id == session.AgentVersionId)
            return Result<AgentChatSessionResponse>.Success(AgentChatQueryService.SessionResponse(session, session.Title, latest?.Number));
        session.AgentVersionId = latest.Id;
        session.UpdatedAt = DateTime.UtcNow;
        await new AgentSessionEventLog(events).AppendAsync(tenantId, session.Id, false, AgentSessionEventTypes.VersionChanged,
            AgentSessionActors.Person, userId, null, new { versionNumber = latest.Number }, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<AgentChatSessionResponse>.Success(AgentChatQueryService.SessionResponse(session, session.Title, latest.Number));
    }
}
