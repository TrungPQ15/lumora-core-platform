using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.HelpCenter.Contracts;

namespace Lumora.Core.Application.Features.HelpCenter.Interfaces;

/// <summary>Published articles for readers.</summary>
public interface IHelpArticleService
{
    Task<Result<IReadOnlyList<HelpArticleSummaryResponse>>> ListAsync(HelpArticleListQuery query,
        CancellationToken cancellationToken);
    Task<Result<HelpArticleResponse>> GetAsync(string slug, string? locale, CancellationToken cancellationToken);
}

public interface IHelpArticleAdminService
{
    Task<Result<IReadOnlyList<HelpArticleAdminSummaryResponse>>> ListAsync(CancellationToken cancellationToken);
    Task<Result<HelpArticleAdminResponse>> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<Result<HelpArticleAdminResponse>> CreateAsync(SaveHelpArticleRequest request,
        CancellationToken cancellationToken);
    Task<Result<HelpArticleAdminResponse>> UpdateAsync(Guid id, SaveHelpArticleRequest request,
        CancellationToken cancellationToken);
    Task<Result> DeleteAsync(Guid id, int version, CancellationToken cancellationToken);
}

/// <summary>A learner's own support requests in the current workspace.</summary>
public interface ISupportTicketService
{
    Task<Result<SupportTicketListResponse>> ListAsync(SupportTicketListQuery query, CancellationToken cancellationToken);
    Task<Result<SupportTicketResponse>> GetAsync(Guid ticketId, CancellationToken cancellationToken);
    Task<Result<SupportTicketResponse>> CreateAsync(CreateSupportTicketRequest request,
        CancellationToken cancellationToken);
    Task<Result<SupportTicketResponse>> ReplyAsync(Guid ticketId, SupportTicketMessageRequest request,
        CancellationToken cancellationToken);
    Task<Result<SupportTicketResponse>> CloseAsync(Guid ticketId, CancellationToken cancellationToken);
}

/// <summary>The support team's view of every request in the current workspace.</summary>
public interface ISupportTicketAdminService
{
    Task<Result<SupportTicketListResponse>> ListAsync(SupportTicketListQuery query, CancellationToken cancellationToken);
    Task<Result<SupportTicketResponse>> GetAsync(Guid ticketId, CancellationToken cancellationToken);
    Task<Result<SupportTicketResponse>> ReplyAsync(Guid ticketId, SupportTicketMessageRequest request,
        CancellationToken cancellationToken);
    Task<Result<SupportTicketResponse>> CloseAsync(Guid ticketId, CancellationToken cancellationToken);
    Task<Result<SupportAttentionResponse>> AttentionAsync(CancellationToken cancellationToken);
    Task<Result<SupportAssigneesResponse>> AssigneesAsync(CancellationToken cancellationToken);
    Task<Result<SupportTicketResponse>> AssignAsync(Guid ticketId, AssignSupportTicketRequest request, CancellationToken cancellationToken);
    Task<Result<SupportRoutingResponse>> GetRoutingAsync(CancellationToken cancellationToken);
    Task<Result<SupportRoutingResponse>> UpdateRoutingAsync(UpdateSupportRoutingRequest request, CancellationToken cancellationToken);
}
