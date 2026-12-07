using Lumora.Core.Domain.Entities;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Queries;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Application.Features.Agents.Errors;
using System.Globalization;
using System.Text;
using Lumora.Core.Application.Features.Agents.Runtime;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentChatQueryService(
    IAgentQueryService agentQueryService,
    IAgentRepository agentRepository,
    IAgentChatSessionRepository sessionRepository,
    IAgentRunRepository runRepository,
    Lumora.Core.Application.Features.Ontology.Actions.IOntologyActionService ontologyActions,
    IAgentVersionRepository? versions = null) : IAgentChatQueryService
{
    public async Task<Result<AgentChatRunResponse>> GetRunAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid sessionId, Guid runId, CancellationToken cancellationToken)
    {
        var run = await runRepository.GetForOwnerAsync(runId, sessionId, tenantId, userId, agentId, cancellationToken);
        return run is null
            ? Result<AgentChatRunResponse>.Failure(AgentChatErrors.RunNotFound)
            : Result<AgentChatRunResponse>.Success(AgentRunMapper.Detail(run));
    }

    public async Task<Result<AgentChatSessionResponse>> GetSessionAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid sessionId, CancellationToken cancellationToken)
    {
        var session = await sessionRepository.GetByIdForTenantUserAndAgentAsync(
            sessionId, tenantId, userId, agentId, cancellationToken, false);
        return session is null ? Result<AgentChatSessionResponse>.Failure(AgentChatErrors.SessionNotFound)
            : Result<AgentChatSessionResponse>.Success(SessionResponse(session, session.Title,
                session.AgentVersionId is Guid versionId && versions is not null
                    ? (await versions.GetAsync(tenantId, versionId, cancellationToken))?.Number : null));
    }

    // Phase 16: inputs, state, origin and output travel with every session response.
    public static AgentChatSessionResponse SessionResponse(AgentChatSessionEntity session, string title, int? versionNumber = null) =>
        new(session.Id, title, session.CreatedAt, session.UpdatedAt, session.AiModelDeploymentId, session.Status,
            session.Inputs is null ? null : Sessions.AgentSessionSetupJson.ReadValues(session.Inputs),
            session.State, session.Origin, session.Output?.RootElement.Clone(), versionNumber, PendingQuestion(session),
            PendingApprovals(session));

    // Phase 19: connector calls the session waits for (written by the chat command service with the pending call).
    private static IReadOnlyList<AgentToolApprovalRequest>? PendingApprovals(AgentChatSessionEntity session)
    {
        if (session.State != AgentSessionState.WaitingForInput || session.PendingCall?.RootElement is not { ValueKind: global::System.Text.Json.JsonValueKind.Object } root ||
            !root.TryGetProperty("approvals", out var list) || list.ValueKind != global::System.Text.Json.JsonValueKind.Array)
            return null;
        try
        {
            var approvals = global::System.Text.Json.JsonSerializer.Deserialize<AgentToolApprovalRequest[]>(list, Sessions.AgentSessionSetupJson.Options);
            return approvals is { Length: > 0 } ? approvals : null;
        }
        catch (global::System.Text.Json.JsonException) { return null; }
    }

    // The stored pending call holds the question and its options (written by the chat command service).
    private static AgentPendingQuestionResponse? PendingQuestion(AgentChatSessionEntity session)
    {
        if (session.State != AgentSessionState.WaitingForInput || session.PendingCall?.RootElement is not { ValueKind: global::System.Text.Json.JsonValueKind.Object } root ||
            !root.TryGetProperty("question", out var question) || question.ValueKind != global::System.Text.Json.JsonValueKind.String ||
            question.GetString() is not { Length: > 0 })
            return null;
        IReadOnlyList<Ontology.Functions.ClarificationQuestion> questions = [];
        if (root.TryGetProperty("questions", out var list) && list.ValueKind == global::System.Text.Json.JsonValueKind.Array)
        {
            try { questions = global::System.Text.Json.JsonSerializer.Deserialize<Ontology.Functions.ClarificationQuestion[]>(list, Sessions.AgentSessionSetupJson.Options) ?? []; }
            catch (global::System.Text.Json.JsonException) { questions = []; }
        }
        return new AgentPendingQuestionResponse(question.GetString()!, questions);
    }

    public async Task<Result<IReadOnlyList<AgentChatModelResponse>>> ListModelsAsync(
        Guid tenantId, Guid agentId, CancellationToken cancellationToken)
    {
        var agent = await agentRepository.GetByIdForTenantAsync(agentId, tenantId, cancellationToken);
        if (agent is null)
            return Result<IReadOnlyList<AgentChatModelResponse>>.Failure(AgentErrors.NotFound);

        return Result<IReadOnlyList<AgentChatModelResponse>>.Success(
            AgentChatModels.Available(agent).OrderByDescending(model => model.IsDefault)
                .ThenBy(model => model.AiModelDeployment.DisplayName)
                .Select(model => new AgentChatModelResponse(
                    model.AiModelDeploymentId, model.AiModelDeployment.DisplayName, model.IsDefault)).ToArray());
    }

    public async Task<Result<AgentChatPageResponse<AgentChatSessionResponse>>> ListSessionsAsync(
        Guid tenantId, Guid userId, Guid agentId, string? cursor, int pageSize, CancellationToken cancellationToken)
    {
        if (pageSize is < 1 or > 100 || !TryDecodeCursor(cursor, out var before, out var beforeId))
            return Result<AgentChatPageResponse<AgentChatSessionResponse>>.Failure(AgentChatErrors.InvalidPagination);
        if (await agentRepository.GetByIdForTenantAsync(agentId, tenantId, cancellationToken) is null)
            return Result<AgentChatPageResponse<AgentChatSessionResponse>>.Failure(AgentErrors.NotFound);

        var sessions = await sessionRepository.ListForUserAsync(
            tenantId, userId, agentId, before, beforeId, pageSize + 1, cancellationToken);
        var page = sessions.Take(pageSize).ToArray();
        return Result<AgentChatPageResponse<AgentChatSessionResponse>>.Success(new(
            page.Select(session => SessionResponse(session,
                session.Title.Length > 0 ? session.Title : Preview(session.Messages.FirstOrDefault()?.Content))).ToArray(),
            sessions.Count > pageSize ? EncodeCursor(page[^1].UpdatedAt, page[^1].Id) : null));
    }

    public async Task<Result<AgentChatPageResponse<AgentChatMessageResponse>>> ListMessagesAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid sessionId, string? cursor, int pageSize,
        CancellationToken cancellationToken)
    {
        if (pageSize is < 1 or > 100 || !TryDecodeCursor(cursor, out var before, out var beforeId))
            return Result<AgentChatPageResponse<AgentChatMessageResponse>>.Failure(AgentChatErrors.InvalidPagination);
        var session = await sessionRepository.GetByIdForTenantUserAndAgentAsync(
            sessionId, tenantId, userId, agentId, cancellationToken, false);
        if (session is null)
            return Result<AgentChatPageResponse<AgentChatMessageResponse>>.Failure(AgentChatErrors.SessionNotFound);
        if (session.StorageMode != AgentChatStorageMode.AppAndProvider)
            return Result<AgentChatPageResponse<AgentChatMessageResponse>>.Failure(AgentChatErrors.SessionReadOnly);

        var messages = await sessionRepository.ListMessagesForUserAsync(
            sessionId, tenantId, userId, agentId, before, beforeId, pageSize + 1, cancellationToken);
        var page = messages.Take(pageSize).ToArray();
        var assistantIds = page.Where(message => message.Role == AgentChatMessageRole.Assistant)
            .Select(message => message.Id).ToArray();
        var runs = (await runRepository.ListForAssistantMessagesAsync(tenantId, sessionId, assistantIds, cancellationToken))
            .ToDictionary(run => run.AssistantMessageId!.Value);
        var proposals = (await ontologyActions.ListForRunsAsync(tenantId, userId, runs.Values.Select(run => run.Id).ToArray(), cancellationToken))
            .Where(proposal => proposal.RunId is not null).ToLookup(proposal => proposal.RunId!.Value);
        return Result<AgentChatPageResponse<AgentChatMessageResponse>>.Success(new(
            page.Reverse().Select(message => new AgentChatMessageResponse(
                message.Id, message.Role, message.Content, message.CreatedAt, message.AiModelDeploymentId,
                message.Attachments.Select(AgentChatAttachmentService.Response).ToArray(),
                runs.TryGetValue(message.Id, out var run) ? AgentRunMapper.Summary(run) : null,
                runs.TryGetValue(message.Id, out var cited) ? AgentRunMapper.Citations(cited.Citations) : null,
                runs.TryGetValue(message.Id, out var proposed) && proposals.Contains(proposed.Id)
                    ? proposals[proposed.Id].OrderBy(proposal => proposal.CreatedAt).ToArray()
                    : null,
                message.Kind,
                message.Feedback,
                AgentChatMessagePlugins.Read(message.Metadata))).ToArray(),
            messages.Count > pageSize ? EncodeCursor(page[^1].CreatedAt, page[^1].Id) : null));
    }

    private static string EncodeCursor(DateTime date, Guid id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{date.ToUniversalTime():O}|{id:D}"));

    private static string Preview(string? content) =>
        content is null ? "" : content[..Math.Min(100, content.Length)];

    private static bool TryDecodeCursor(string? cursor, out DateTime? date, out Guid? id)
    {
        date = null;
        id = null;
        if (cursor is null) return true;
        if (cursor.Length > 200) return false;
        byte[] bytes;
        try { bytes = Convert.FromBase64String(cursor); }
        catch (FormatException) { return false; }
        var parts = Encoding.UTF8.GetString(bytes).Split('|');
        if (parts.Length != 2 ||
            !DateTime.TryParseExact(parts[0], "O", CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var parsedDate) ||
            parsedDate.Kind != DateTimeKind.Utc || !Guid.TryParse(parts[1], out var parsedId))
            return false;
        date = parsedDate;
        id = parsedId;
        return true;
    }

    public async Task<Result<IReadOnlyList<AgentListItemResponse>>> ListAvailableAsync(
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var result = await agentQueryService.ListAsync(
            new GetAgentsQuery(tenantId, null),
            cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return Result<IReadOnlyList<AgentListItemResponse>>.Failure(result.Error!);
        }

        var availableAgents = result.Value
            .Where(agent => agent.Status is AgentStatus.Ready or AgentStatus.Published)
            .ToArray();
        return Result<IReadOnlyList<AgentListItemResponse>>.Success(availableAgents);
    }
}