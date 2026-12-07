using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Microsoft.Extensions.DependencyInjection;

namespace Lumora.Core.Application.Features.DataLifecycle;

public enum DeletableScope
{
    /// <summary>Belongs to a tenant; its retention is set per tenant.</summary>
    Tenant = 1,
    /// <summary>Platform-wide (users, tenants, AI models); one retention for the platform.</summary>
    Platform = 2
}

/// <summary>
/// A kind of object that can be deleted (deletion and retention, 2026-11-26, DR-D1/DR-D7). <see cref="Key"/> is a stable
/// identifier (settings and purge records refer to it); the web shows its own translation of the name.
/// </summary>
/// <param name="Permission">Needed to see it in the trash, restore it and delete it permanently.</param>
/// <param name="InTrash">Listed in the trash. Personal objects (a person's conversations and agent groups) are not: their
/// owner deletes them and only the retention applies.</param>
/// <param name="ConfirmByName">Permanent deletion asks to type the object's name.</param>
public sealed record DeletableKind(
    string Key,
    string Name,
    DeletableScope Scope,
    string Permission,
    int DefaultRetentionDays = 30,
    bool InTrash = true,
    bool ConfirmByName = true,
    int Order = 100);

/// <summary>
/// An object in the trash, as a handler projects it (member initialisation, so the service can search, count, sort and
/// page in the database).
/// </summary>
public sealed class TrashRow
{
    public Guid Id { get; init; }
    public Guid? TenantId { get; init; }
    public string Name { get; init; } = string.Empty;
    public DateTime DeletedAt { get; init; }
    public Guid? DeletedByUserId { get; init; }
}

/// <summary>What deleting an object for good also removes: a stable key the web translates, and how many.</summary>
public sealed record DeletionImpact(string Key, long Count);

/// <summary>
/// What a permanent deletion will remove, or why it cannot happen (<see cref="Blocker"/>, for example a subscription
/// still running).
/// </summary>
public sealed record DeletionPreview(string Name, IReadOnlyList<DeletionImpact> Impacts, string? Blocker = null, DateTime? DeletedAt = null);

/// <summary>
/// One kind's side of deletion. Moving to the trash and restoring keep the object; <see cref="PurgeAsync"/> releases what
/// lives outside the database (blobs, provider resources), clears links that should survive, then deletes the object, its
/// dependants following by database cascade. A handler is resolved in its own scope for every call.
/// </summary>
public interface IDeletableHandler
{
    /// <summary>The object (in the trash or not) as the caller's tenant sees it; null when it does not exist there.</summary>
    Task<DeletionPreview?> PreviewAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken);
    /// <summary>
    /// The objects in the trash (a tenant's, or every tenant's when <paramref name="tenantId"/> is null), not yet
    /// materialised: the service searches, counts, sorts and pages it in the database.
    /// </summary>
    IQueryable<TrashRow> Trash(Guid? tenantId);
    Task<Result> TrashAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken);
    Task<Result> RestoreAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken);
    /// <summary>Deletes the object and everything related for good. Safe to repeat: a missing object is done.</summary>
    Task PurgeAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken);
}

public sealed record DeletableRegistration(DeletableKind Kind, Type HandlerType);

public static class DeletableServiceCollectionExtensions
{
    /// <summary>Declares a kind that can be deleted: trash, restore, retention and permanent deletion (DR-D7).</summary>
    public static IServiceCollection AddLumoraDeletable<THandler>(this IServiceCollection services, DeletableKind kind)
        where THandler : class, IDeletableHandler
    {
        ArgumentNullException.ThrowIfNull(kind);
        services.AddScoped<THandler>();
        services.AddSingleton(new DeletableRegistration(kind, typeof(THandler)));
        return services;
    }
}

/// <summary>Every kind declared with <see cref="DeletableServiceCollectionExtensions.AddLumoraDeletable{THandler}"/>.</summary>
public sealed class DeletableCatalog
{
    private readonly Dictionary<string, DeletableRegistration> _byKey;

    public DeletableCatalog(IEnumerable<DeletableRegistration> registrations)
    {
        Kinds = registrations.OrderBy(item => item.Kind.Order).ThenBy(item => item.Kind.Key, StringComparer.Ordinal).ToList();
        _byKey = new(StringComparer.Ordinal);
        foreach (var item in Kinds)
        {
            if (item.Kind.Key.Length is 0 or > 64 || !_byKey.TryAdd(item.Kind.Key, item))
                throw new InvalidOperationException($"Deletable kind '{item.Kind.Key}' is empty, too long or declared twice.");
            if (item.Kind.DefaultRetentionDays is < 0 or > 3650)
                throw new InvalidOperationException($"Deletable kind '{item.Kind.Key}' has a default retention outside 0 to 3650 days.");
        }
    }

    public IReadOnlyList<DeletableRegistration> Kinds { get; }

    public DeletableRegistration? Find(string? key) => key is not null && _byKey.TryGetValue(key, out var item) ? item : null;
}

/// <summary>The kinds Core declares (products add theirs).</summary>
public static class CoreDeletableKinds
{
    public const string Tenants = "tenants";
    public const string Users = "users";
    public const string AiModels = "ai-models";
    public const string Agents = "agents";
    public const string AgentGroups = "agent-groups";
    public const string Conversations = "conversations";
    public const string OntologyPacks = "ontology-packs";
    public const string EvaluationSuites = "evaluation-suites";
    // Email campaigns (2026-11-28).
    public const string EmailCampaigns = "email-campaigns";
    public const string EmailTemplates = "email-templates";
}

/// <summary>Keys of <see cref="DeletionImpact"/> Core uses; the web translates them.</summary>
public static class DeletionImpactKeys
{
    public const string Members = "members";
    public const string Agents = "agents";
    public const string AgentGroups = "agentGroups";
    public const string Conversations = "conversations";
    public const string Messages = "messages";
    public const string Files = "files";
    public const string KnowledgeFiles = "knowledgeFiles";
    public const string OntologyPacks = "ontologyPacks";
    public const string Versions = "versions";
    public const string Objects = "objects";
    public const string Runs = "runs";
    public const string EvaluationCases = "evaluationCases";
    public const string UsageRecords = "usageRecords";
    public const string Payments = "payments";
    public const string SupportTickets = "supportTickets";
    public const string EmailRecipients = "emailRecipients";
    public const string Tenants = "tenants";
    public const string AgentsUnlinked = "agentsUnlinked";
}

public static class DeletionBlockers
{
    /// <summary>A paid subscription whose period has not ended (DR-D6).</summary>
    public const string ActiveSubscription = "activeSubscription";
    /// <summary>One of Lumora's own ontology packs: restored from the defaults, never deleted.</summary>
    public const string SystemPack = "systemPack";
    /// <summary>The account deleting it (nobody deletes themselves or their own tenant here).</summary>
    public const string Self = "self";
}

public static class DataLifecycleErrors
{
    public static readonly AppError UnknownKind = new("DATA_LIFECYCLE_UNKNOWN_KIND", "This kind of object cannot be deleted here.", ErrorType.NotFound);
    public static readonly AppError NotFound = new("DATA_LIFECYCLE_NOT_FOUND", "The object was not found.", ErrorType.NotFound);
    public static readonly AppError Forbidden = new("DATA_LIFECYCLE_FORBIDDEN", "You cannot delete this kind of object.", ErrorType.Forbidden);
    public static readonly AppError NotInTrash = new("DATA_LIFECYCLE_NOT_IN_TRASH", "Move it to the trash first.", ErrorType.Validation);
    public static readonly AppError NameMismatch = new("DATA_LIFECYCLE_NAME_MISMATCH", "Type the exact name to confirm.", ErrorType.Validation);
    public static readonly AppError InvalidPage = new("DATA_LIFECYCLE_INVALID_PAGE", "Choose a page from 1 and a page size from 1 to 100.", ErrorType.Validation);
    public static readonly AppError InvalidDays = new("DATA_LIFECYCLE_INVALID_DAYS", "Choose 0 (keep until deleted) or 1 to 3650 days.", ErrorType.Validation);

    public static AppError Blocked(string blocker) => new(ErrorCode.CONFLICT, blocker, ErrorType.Conflict);
}

// ---- API contracts ----

public sealed record RetentionKindResponse(string Kind, string Name, string Scope, int Days, int DefaultDays, bool InTrash,
    bool ConfirmByName, int TrashCount, bool CanManage, DateTime? UpdatedAt);

public sealed record RetentionResponse(IReadOnlyList<RetentionKindResponse> Kinds);

public sealed record UpdateRetentionRequest(int Days);

public sealed record TrashItemResponse(string Kind, Guid Id, string Name, DateTime DeletedAt, Guid? DeletedByUserId,
    string? DeletedByName, DateTime? DeletesAt, bool ConfirmByName);

/// <summary>One page of the trash, newest first, across the kinds the caller may see.</summary>
public sealed record TrashPageResponse(IReadOnlyList<TrashItemResponse> Items, int Page, int PageSize, int Total);

/// <param name="Search">Part of the name, any case.</param>
public sealed record TrashQuery(string? Kind = null, string? Search = null, int Page = 1, int PageSize = 20)
{
    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 200;
}

public sealed record DeletionPreviewResponse(string Kind, Guid Id, string Name, IReadOnlyList<DeletionImpact> Impacts, string? Blocker,
    bool InTrash, bool ConfirmByName);

public sealed record PurgeRequest(string? ConfirmName);

public sealed record PurgeResponse(Guid RequestId, string Kind, Guid TargetId, string Name, string Status, DateTime RequestedAt,
    DateTime? CompletedAt, string? Error);

public interface IDataLifecycleService
{
    Task<Result<RetentionResponse>> GetRetentionAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<Result<RetentionKindResponse>> UpdateRetentionAsync(Guid tenantId, Guid userId, string kind, UpdateRetentionRequest request,
        CancellationToken cancellationToken);
    Task<Result<TrashPageResponse>> ListTrashAsync(Guid tenantId, TrashQuery query, CancellationToken cancellationToken);
    Task<Result<DeletionPreviewResponse>> PreviewAsync(Guid tenantId, string kind, Guid id, CancellationToken cancellationToken);
    Task<Result> TrashAsync(Guid tenantId, Guid userId, string kind, Guid id, CancellationToken cancellationToken);
    Task<Result> RestoreAsync(Guid tenantId, Guid userId, string kind, Guid id, CancellationToken cancellationToken);
    Task<Result<PurgeResponse>> PurgeAsync(Guid tenantId, Guid userId, string kind, Guid id, PurgeRequest request,
        CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<PurgeResponse>>> ListPurgesAsync(Guid tenantId, CancellationToken cancellationToken);
    /// <summary>Queues the permanent deletion of everything whose retention ended (the daily job); returns how many.</summary>
    Task<int> QueueExpiredAsync(DateTime now, CancellationToken cancellationToken);
    /// <summary>Does one queued permanent deletion (background work); false when none waits.</summary>
    Task<bool> RunNextPurgeAsync(string owner, CancellationToken cancellationToken);
}
