using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.HelpCenter.Contracts;

/// <summary>A published article in the reader's locale (English when that locale is missing).</summary>
public sealed record HelpArticleSummaryResponse(
    Guid Id, HelpCategory Category, string Slug, string Title, string Summary, DateTimeOffset UpdatedAt);

public sealed record HelpArticleResponse(
    Guid Id, HelpCategory Category, string Slug, string Title, string Summary, string Body, string Locale,
    DateTimeOffset UpdatedAt, IReadOnlyList<HelpArticleSummaryResponse> Related);

public sealed record HelpArticleListQuery
{
    public HelpCategory? Category { get; init; }
    public string? Search { get; init; }
    public string? Locale { get; init; }
}

public sealed record HelpArticleAdminSummaryResponse(
    Guid Id, HelpCategory Category, string Slug, string Title, int SortOrder, bool IsPublished, int Version,
    DateTimeOffset UpdatedAt, IReadOnlyList<string> MissingLocales);

public sealed record HelpArticleAdminResponse(
    Guid Id, HelpCategory Category, string Slug, IReadOnlyDictionary<string, string> Title,
    IReadOnlyDictionary<string, string> Summary, IReadOnlyDictionary<string, string> Body, int SortOrder,
    bool IsPublished, int Version, DateTimeOffset UpdatedAt, IReadOnlyList<string> MissingLocales);

/// <summary>Creates (<see cref="Version"/> 0) or updates an article. English or Vietnamese is required to save.</summary>
public sealed record SaveHelpArticleRequest(
    HelpCategory Category, string Slug, IReadOnlyDictionary<string, string>? Title,
    IReadOnlyDictionary<string, string>? Summary, IReadOnlyDictionary<string, string>? Body, int SortOrder,
    bool IsPublished, int Version);

public sealed record CreateSupportTicketRequest(string Subject, HelpCategory Category, string Body);

public sealed record SupportTicketMessageRequest(string Body);

public sealed record SupportTicketListQuery
{
    public SupportTicketStatus? Status { get; init; }
    /// <summary>Support queue only: "mine" (me or my department), "unassigned", or every request.</summary>
    public string? Owner { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

public sealed record SupportTicketSummaryResponse(
    Guid Id, string Subject, HelpCategory Category, SupportTicketStatus Status, DateTimeOffset CreatedAt,
    DateTimeOffset LastMessageAt, bool LastMessageFromSupport, string? RequesterName, string? RequesterEmail,
    SupportOwnerResponse? Owner = null, Guid? RequesterUserId = null, string? RequesterAvatarUrl = null);

/// <summary>Who owns a request: a person ("person") or a department ("department").</summary>
public sealed record SupportOwnerResponse(string Kind, Guid Id, string Name, string? Email = null, string? AvatarUrl = null);

/// <summary>Give the request to one person or one department; both null leaves it unassigned.</summary>
public sealed record AssignSupportTicketRequest(Guid? UserId, Guid? DepartmentId);

public sealed record SupportPersonResponse(Guid UserId, string Name, string Email, string? AvatarUrl = null);

public sealed record SupportDepartmentResponse(Guid Id, string Name);

/// <summary>Who a request can be given to: people who handle support, and the departments.</summary>
public sealed record SupportAssigneesResponse(IReadOnlyList<SupportPersonResponse> People, IReadOnlyList<SupportDepartmentResponse> Departments);

/// <summary>The default owner of new requests on one topic.</summary>
public sealed record SupportRoutingRuleDto(HelpCategory Category, Guid? UserId, Guid? DepartmentId);

public sealed record SupportRoutingResponse(IReadOnlyList<SupportRoutingRuleDto> Rules);

public sealed record UpdateSupportRoutingRequest(IReadOnlyList<SupportRoutingRuleDto> Rules);

/// <summary>Requests waiting for support that the caller should look at: theirs (or their department's) and unowned.</summary>
public sealed record SupportAttentionResponse(int Mine, int Unassigned);

public sealed record SupportTicketListResponse(
    IReadOnlyList<SupportTicketSummaryResponse> Items, int Page, int PageSize, int TotalItems,
    IReadOnlyDictionary<SupportTicketStatus, int>? StatusCounts, SupportAttentionResponse? Attention = null);

/// <summary>
/// One message. Learners see support replies as coming from the support team (<see cref="AuthorName"/> is null);
/// the support view names every author.
/// </summary>
public sealed record SupportTicketMessageResponse(
    Guid Id, string Body, bool IsFromSupport, bool IsMine, string? AuthorName, DateTimeOffset CreatedAt, string? AuthorAvatarUrl = null);

public sealed record SupportTicketResponse(
    Guid Id, string Subject, HelpCategory Category, SupportTicketStatus Status, DateTimeOffset CreatedAt,
    DateTimeOffset LastMessageAt, DateTimeOffset? ClosedAt, string? RequesterName, string? RequesterEmail,
    IReadOnlyList<SupportTicketMessageResponse> Messages, SupportOwnerResponse? Owner = null, Guid? RequesterUserId = null,
    string? RequesterAvatarUrl = null);
