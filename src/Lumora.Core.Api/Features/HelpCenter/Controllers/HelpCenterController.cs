using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.HelpCenter.Contracts;
using Lumora.Core.Application.Features.HelpCenter.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.HelpCenter.Controllers;

/// <summary>Help articles and the caller's own support requests.</summary>
[ApiController]
[Authorize]
[Route(ApiRoutes.Help)]
public sealed class HelpCenterController(IHelpArticleService articles, ISupportTicketService tickets) : ControllerBase
{
    [HttpGet(ApiRoutes.HelpArticles)]
    [Authorize(Policy = Permissions.HelpCenter.View)]
    [EndpointSummary("List published help articles, optionally by category or search text")]
    public async Task<ActionResult<IReadOnlyList<HelpArticleSummaryResponse>>> ListArticles(
        [FromQuery] HelpArticleListQuery query, CancellationToken cancellationToken)
    {
        var result = await articles.ListAsync(query, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<IReadOnlyList<HelpArticleSummaryResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.HelpArticleBySlug)]
    [Authorize(Policy = Permissions.HelpCenter.View)]
    [EndpointSummary("Read a published help article in the requested locale")]
    public async Task<ActionResult<HelpArticleResponse>> GetArticle(
        string slug, [FromQuery] string? locale, CancellationToken cancellationToken)
    {
        var result = await articles.GetAsync(slug, locale, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<HelpArticleResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.HelpTickets)]
    [Authorize(Policy = Permissions.HelpCenter.View)]
    [EndpointSummary("List the caller's support requests in the current workspace")]
    public async Task<ActionResult<SupportTicketListResponse>> ListTickets(
        [FromQuery] SupportTicketListQuery query, CancellationToken cancellationToken)
    {
        var result = await tickets.ListAsync(query, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportTicketListResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.HelpTickets)]
    [Authorize(Policy = Permissions.HelpCenter.View)]
    [EndpointSummary("Send a support request")]
    public async Task<ActionResult<SupportTicketResponse>> CreateTicket(
        CreateSupportTicketRequest request, CancellationToken cancellationToken)
    {
        var result = await tickets.CreateAsync(request, cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : this.ToErrorResult<SupportTicketResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.HelpTicket)]
    [Authorize(Policy = Permissions.HelpCenter.View)]
    [EndpointSummary("Read one of the caller's support requests with its messages")]
    public async Task<ActionResult<SupportTicketResponse>> GetTicket(Guid ticketId, CancellationToken cancellationToken)
    {
        var result = await tickets.GetAsync(ticketId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportTicketResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.HelpTicketMessages)]
    [Authorize(Policy = Permissions.HelpCenter.View)]
    [EndpointSummary("Add a message to the caller's support request, reopening it")]
    public async Task<ActionResult<SupportTicketResponse>> ReplyTicket(
        Guid ticketId, SupportTicketMessageRequest request, CancellationToken cancellationToken)
    {
        var result = await tickets.ReplyAsync(ticketId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportTicketResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.HelpTicketClose)]
    [Authorize(Policy = Permissions.HelpCenter.View)]
    [EndpointSummary("Close the caller's support request")]
    public async Task<ActionResult<SupportTicketResponse>> CloseTicket(Guid ticketId, CancellationToken cancellationToken)
    {
        var result = await tickets.CloseAsync(ticketId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportTicketResponse>(result.Error!);
    }
}
