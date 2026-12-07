using System.Globalization;
using System.Text.Json.Nodes;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Features.Ontology.Services;

// Read-only views of Lumora resources for System datasource bindings. Each applies the owning feature's visibility:
// agents the caller may see; the caller's own threads, messages, files and runs. Field names match
// OntologySystemSources.Fields, which the validator checks bindings against.
internal static class SystemQueryExtensions
{
    public static IQueryable<T> Filter<T>(this IQueryable<T> query, OntologySystemFilters<T> fields, IReadOnlyList<OntologySystemFilter> filters) =>
        fields.Apply(query, filters);
}

internal static class SystemFields
{
    public static JsonNode? Time(DateTime? value) => value is { } time
        ? JsonValue.Create(DateTime.SpecifyKind(time, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))
        : null;

    public static JsonNode? Text(string? value) => value is null ? null : JsonValue.Create(value);

    public static JsonNode Id(Guid value) => JsonValue.Create(value.ToString());

    public static OntologySystemRow Row(Guid id, params (string Name, JsonNode? Value)[] fields) =>
        new(id.ToString(), fields.Prepend(("id", Id(id))).ToDictionary(field => field.Item1, field => field.Item2, StringComparer.Ordinal));
}

public sealed class AgentsSystemSource(CoreDbContext context, ICurrentUser currentUser) : IOntologySystemSource
{
    private static readonly OntologySystemFilters<Lumora.Core.Domain.Entities.AgentEntity> Filters = new OntologySystemFilters<Lumora.Core.Domain.Entities.AgentEntity>()
        .Id("id", agent => agent.Id).Text("name", agent => agent.Name).Text("description", agent => agent.Description)
        .Text("category", agent => agent.Category != null ? agent.Category.Name : null)
        .Enum("status", (Lumora.Core.Domain.Entities.AgentEntity agent) => agent.Status)
        .Enum("visibility", (Lumora.Core.Domain.Entities.AgentEntity agent) => agent.Visibility)
        .Time("createdAt", agent => agent.CreatedAt);

    public string Key => "agents";

    public async Task<IReadOnlyList<OntologySystemRow>> ReadAsync(
        Guid tenantId, Guid userId, IReadOnlyList<OntologySystemFilter> filters, int limit, CancellationToken cancellationToken)
    {
        var seesAll = currentUser.Permissions.Contains(Permissions.Agent.View, StringComparer.Ordinal);
        var rows = await context.Agent.AsNoTracking()
            .Where(agent => agent.TenantId == tenantId && agent.Status != AgentStatus.Archived &&
                (seesAll || agent.Visibility == AgentVisibility.Public || agent.CreatedByUserId == userId ||
                 context.Set<Lumora.Core.Domain.Entities.AgentMemberEntity>().Any(member =>
                     member.TenantId == tenantId && member.AgentId == agent.Id && member.UserId == userId)))
            .Filter(Filters, filters)
            .OrderByDescending(agent => agent.CreatedAt).Take(limit)
            .Select(agent => new { agent.Id, agent.Name, agent.Description, Category = agent.Category != null ? agent.Category.Name : null, agent.Status, agent.Visibility, agent.CreatedAt })
            .ToListAsync(cancellationToken);
        return rows.Select(agent => SystemFields.Row(agent.Id,
            ("name", SystemFields.Text(agent.Name)), ("description", SystemFields.Text(agent.Description)),
            ("category", SystemFields.Text(agent.Category)), ("status", SystemFields.Text(agent.Status.ToString())),
            ("visibility", SystemFields.Text(agent.Visibility.ToString())), ("createdAt", SystemFields.Time(agent.CreatedAt)))).ToArray();
    }
}

public sealed class ThreadsSystemSource(CoreDbContext context) : IOntologySystemSource
{
    private static readonly OntologySystemFilters<Lumora.Core.Domain.Entities.AgentChatSessionEntity> Filters = new OntologySystemFilters<Lumora.Core.Domain.Entities.AgentChatSessionEntity>()
        .Id("id", session => session.Id).Text("title", session => session.Title).Id("agentId", session => session.AgentId)
        .Enum("status", (Lumora.Core.Domain.Entities.AgentChatSessionEntity session) => session.Status)
        .Time("createdAt", session => session.CreatedAt).Time("updatedAt", session => session.UpdatedAt);

    public string Key => "threads";

    public async Task<IReadOnlyList<OntologySystemRow>> ReadAsync(
        Guid tenantId, Guid userId, IReadOnlyList<OntologySystemFilter> filters, int limit, CancellationToken cancellationToken)
    {
        var rows = await context.AgentChatSession.AsNoTracking()
            .Where(session => session.TenantId == tenantId && session.UserId == userId && session.DeletedAt == null)
            .Filter(Filters, filters)
            .OrderByDescending(session => session.UpdatedAt).Take(limit)
            .Select(session => new { session.Id, session.Title, session.AgentId, session.Status, session.CreatedAt, session.UpdatedAt })
            .ToListAsync(cancellationToken);
        return rows.Select(session => SystemFields.Row(session.Id,
            ("title", SystemFields.Text(session.Title)), ("agentId", SystemFields.Id(session.AgentId)),
            ("status", SystemFields.Text(session.Status.ToString())), ("createdAt", SystemFields.Time(session.CreatedAt)),
            ("updatedAt", SystemFields.Time(session.UpdatedAt)))).ToArray();
    }
}

public sealed class MessagesSystemSource(CoreDbContext context) : IOntologySystemSource
{
    public const int MaxContentLength = 500;
    // Content is shortened in rows, so its filters stay in memory.
    private static readonly OntologySystemFilters<Lumora.Core.Domain.Entities.AgentChatMessageEntity> Filters = new OntologySystemFilters<Lumora.Core.Domain.Entities.AgentChatMessageEntity>()
        .Id("id", message => message.Id).Id("threadId", message => message.SessionId)
        .Enum("role", (Lumora.Core.Domain.Entities.AgentChatMessageEntity message) => message.Role)
        .Time("createdAt", message => message.CreatedAt);

    public string Key => "messages";

    public async Task<IReadOnlyList<OntologySystemRow>> ReadAsync(
        Guid tenantId, Guid userId, IReadOnlyList<OntologySystemFilter> filters, int limit, CancellationToken cancellationToken)
    {
        var rows = await context.AgentChatMessage.AsNoTracking()
            .Where(message => message.TenantId == tenantId && message.DeletedAt == null &&
                message.Session.UserId == userId && message.Session.DeletedAt == null)
            .Filter(Filters, filters)
            .OrderByDescending(message => message.CreatedAt).Take(limit)
            .Select(message => new { message.Id, message.SessionId, message.Role, message.Content, message.CreatedAt })
            .ToListAsync(cancellationToken);
        return rows.Select(message => SystemFields.Row(message.Id,
            ("threadId", SystemFields.Id(message.SessionId)), ("role", SystemFields.Text(message.Role.ToString())),
            ("content", SystemFields.Text(message.Content.Length <= MaxContentLength ? message.Content : message.Content[..(MaxContentLength - 1)] + "…")),
            ("createdAt", SystemFields.Time(message.CreatedAt)))).ToArray();
    }
}

public sealed class FilesSystemSource(CoreDbContext context) : IOntologySystemSource
{
    private static readonly OntologySystemFilters<Lumora.Core.Domain.Entities.AgentChatAttachmentEntity> Filters = new OntologySystemFilters<Lumora.Core.Domain.Entities.AgentChatAttachmentEntity>()
        .Id("id", file => file.Id).NullableId("threadId", file => file.SessionId).Text("fileName", file => file.FileName)
        .Text("contentType", file => file.ContentType).Time("createdAt", file => file.CreatedAt);

    public string Key => "files";

    public async Task<IReadOnlyList<OntologySystemRow>> ReadAsync(
        Guid tenantId, Guid userId, IReadOnlyList<OntologySystemFilter> filters, int limit, CancellationToken cancellationToken)
    {
        var rows = await context.AgentChatAttachment.AsNoTracking()
            .Where(file => file.TenantId == tenantId && file.UserId == userId && file.DeletedAt == null &&
                file.Status == AgentChatAttachmentStatus.Attached)
            .Filter(Filters, filters)
            .OrderByDescending(file => file.CreatedAt).Take(limit)
            .Select(file => new { file.Id, file.SessionId, file.FileName, file.ContentType, file.SizeBytes, file.CreatedAt })
            .ToListAsync(cancellationToken);
        return rows.Select(file => SystemFields.Row(file.Id,
            ("threadId", file.SessionId is { } session ? SystemFields.Id(session) : null), ("fileName", SystemFields.Text(file.FileName)),
            ("contentType", SystemFields.Text(file.ContentType)), ("sizeBytes", JsonValue.Create(file.SizeBytes)),
            ("createdAt", SystemFields.Time(file.CreatedAt)))).ToArray();
    }
}

public sealed class KnowledgeFilesSystemSource(CoreDbContext context, ICurrentUser currentUser) : IOntologySystemSource
{
    private static readonly OntologySystemFilters<Lumora.Core.Domain.Entities.AgentKnowledgeFileEntity> Filters = new OntologySystemFilters<Lumora.Core.Domain.Entities.AgentKnowledgeFileEntity>()
        .Id("id", file => file.Id).Id("agentId", file => file.AgentId).Text("fileName", file => file.FileName)
        .Enum("status", (Lumora.Core.Domain.Entities.AgentKnowledgeFileEntity file) => file.Status)
        .Time("createdAt", file => file.UploadedAt);

    public string Key => "knowledgeFiles";

    public async Task<IReadOnlyList<OntologySystemRow>> ReadAsync(
        Guid tenantId, Guid userId, IReadOnlyList<OntologySystemFilter> filters, int limit, CancellationToken cancellationToken)
    {
        // Knowledge is listed for agents the caller manages (creator, Manage or Owner role) or with tenant-wide view.
        var seesAll = currentUser.Permissions.Contains(Permissions.Agent.View, StringComparer.Ordinal);
        var rows = await context.AgentKnowledgeFile.AsNoTracking()
            .Where(file => file.TenantId == tenantId && (seesAll ||
                context.Agent.Any(agent => agent.TenantId == tenantId && agent.Id == file.AgentId && agent.CreatedByUserId == userId) ||
                context.Set<Lumora.Core.Domain.Entities.AgentMemberEntity>().Any(member => member.TenantId == tenantId &&
                    member.AgentId == file.AgentId && member.UserId == userId && (member.Permissions & AgentPermission.Manage) != 0)))
            .Filter(Filters, filters)
            .OrderByDescending(file => file.UploadedAt).Take(limit)
            .Select(file => new { file.Id, file.AgentId, file.FileName, file.Status, CreatedAt = file.UploadedAt })
            .ToListAsync(cancellationToken);
        return rows.Select(file => SystemFields.Row(file.Id,
            ("agentId", SystemFields.Id(file.AgentId)), ("fileName", SystemFields.Text(file.FileName)),
            ("status", SystemFields.Text(file.Status.ToString())), ("createdAt", SystemFields.Time(file.CreatedAt)))).ToArray();
    }
}

public sealed class RunsSystemSource(CoreDbContext context) : IOntologySystemSource
{
    private static readonly OntologySystemFilters<Lumora.Core.Domain.Entities.AgentRunEntity> Filters = new OntologySystemFilters<Lumora.Core.Domain.Entities.AgentRunEntity>()
        .Id("id", run => run.Id).Id("agentId", run => run.AgentId).Id("threadId", run => run.SessionId!.Value)
        .Enum("status", (Lumora.Core.Domain.Entities.AgentRunEntity run) => run.Status)
        .Time("startedAt", run => run.StartedAt).NullableTime("completedAt", run => run.CompletedAt);

    public string Key => "runs";

    public async Task<IReadOnlyList<OntologySystemRow>> ReadAsync(
        Guid tenantId, Guid userId, IReadOnlyList<OntologySystemFilter> filters, int limit, CancellationToken cancellationToken)
    {
        var rows = await context.AgentRun.AsNoTracking()
            // Chat thread runs only: group conversation runs are not threads of the user.
            .Where(run => run.TenantId == tenantId && run.UserId == userId && run.DeletedAt == null && run.SessionId != null)
            .Filter(Filters, filters)
            .OrderByDescending(run => run.StartedAt).Take(limit)
            .Select(run => new
            {
                run.Id,
                run.AgentId,
                run.SessionId,
                run.Status,
                run.ModelCallCount,
                run.InputTokenCount,
                run.OutputTokenCount,
                run.StartedAt,
                run.CompletedAt
            })
            .ToListAsync(cancellationToken);
        return rows.Select(run => SystemFields.Row(run.Id,
            ("agentId", SystemFields.Id(run.AgentId)), ("threadId", SystemFields.Id(run.SessionId!.Value)),
            ("status", SystemFields.Text(run.Status.ToString())), ("modelCallCount", JsonValue.Create(run.ModelCallCount)),
            ("inputTokenCount", run.InputTokenCount is { } input ? JsonValue.Create(input) : null),
            ("outputTokenCount", run.OutputTokenCount is { } output ? JsonValue.Create(output) : null),
            ("startedAt", SystemFields.Time(run.StartedAt)), ("completedAt", SystemFields.Time(run.CompletedAt)))).ToArray();
    }
}
