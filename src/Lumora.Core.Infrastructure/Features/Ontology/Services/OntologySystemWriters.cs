using System.Text.Json.Nodes;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Application.Features.Ontology.Engine;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Features.Ontology.Services;

/// <summary>Renames the caller's own chat thread through the chat session service (its validation applies).</summary>
public sealed class ThreadsSystemWriter(CoreDbContext context, IAgentChatSessionService sessions) : IOntologySystemWriter
{
    private const string TitleField = "title";

    public string Key => "threads";

    public async Task<Result<IReadOnlyDictionary<string, JsonNode?>>> ModifyAsync(
        Guid tenantId, Guid userId, string primaryKey, IReadOnlyDictionary<string, JsonNode?> values,
        IReadOnlyDictionary<string, JsonNode?>? expected, CancellationToken cancellationToken)
    {
        if (values.Keys.Any(field => field != TitleField))
            return Result<IReadOnlyDictionary<string, JsonNode?>>.Failure(OntologyActionErrors.Invalid("ONTOLOGY_THREAD_TITLE_ONLY", "Only a thread's title can be changed."));
        if (!Guid.TryParse(primaryKey, out var sessionId))
            return Result<IReadOnlyDictionary<string, JsonNode?>>.Failure(OntologyEngineErrors.ObjectNotFound);
        var session = await context.AgentChatSession.AsNoTracking()
            .Where(item => item.Id == sessionId && item.TenantId == tenantId && item.UserId == userId && item.DeletedAt == null)
            .Select(item => new { item.AgentId, item.Title, item.Status })
            .FirstOrDefaultAsync(cancellationToken);
        if (session is null) return Result<IReadOnlyDictionary<string, JsonNode?>>.Failure(OntologyEngineErrors.ObjectNotFound);
        if (expected is not null && expected.TryGetValue(TitleField, out var expectedTitle) &&
            OntologyActionPlanner.TextOf(expectedTitle) != session.Title)
            return Result<IReadOnlyDictionary<string, JsonNode?>>.Failure(OntologyActionErrors.ChangedSince);
        var title = OntologyActionPlanner.TextOf(values[TitleField]) ?? string.Empty;
        var updated = await sessions.UpdateAsync(tenantId, userId, session.AgentId, sessionId, new UpdateChatSessionRequest(title, session.Status),
            cancellationToken);
        if (!updated.IsSuccess) return Result<IReadOnlyDictionary<string, JsonNode?>>.Failure(updated.Error!);
        return Result<IReadOnlyDictionary<string, JsonNode?>>.Success(new Dictionary<string, JsonNode?> { [TitleField] = session.Title });
    }
}
