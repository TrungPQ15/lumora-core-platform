using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.HelpCenter.Contracts;
using Lumora.Core.Application.Features.HelpCenter.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.HelpCenter.Controllers;

/// <summary>Article authoring and the support queue of the current workspace.</summary>
[ApiController]
[Authorize]
[Route(ApiRoutes.HelpAdmin)]
public sealed class HelpCenterAdminController(IHelpArticleAdminService articles, ISupportTicketAdminService tickets)
    : ControllerBase
{
    [HttpGet(ApiRoutes.HelpArticles)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("List every help article with its translation coverage")]
    public async Task<ActionResult<IReadOnlyList<HelpArticleAdminSummaryResponse>>> ListArticles(
        CancellationToken cancellationToken)
    {
        var result = await articles.ListAsync(cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<IReadOnlyList<HelpArticleAdminSummaryResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.HelpArticleById)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("Read a help article in every locale")]
    public async Task<ActionResult<HelpArticleAdminResponse>> GetArticle(Guid articleId,
        CancellationToken cancellationToken)
    {
        var result = await articles.GetAsync(articleId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<HelpArticleAdminResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.HelpArticles)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("Create a help article")]
    public async Task<ActionResult<HelpArticleAdminResponse>> CreateArticle(SaveHelpArticleRequest request,
        CancellationToken cancellationToken)
    {
        var result = await articles.CreateAsync(request, cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : this.ToErrorResult<HelpArticleAdminResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.HelpArticleById)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("Update a help article with optimistic concurrency")]
    public async Task<ActionResult<HelpArticleAdminResponse>> UpdateArticle(Guid articleId,
        SaveHelpArticleRequest request, CancellationToken cancellationToken)
    {
        var result = await articles.UpdateAsync(articleId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<HelpArticleAdminResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.HelpArticleById)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("Delete a help article")]
    public async Task<IActionResult> DeleteArticle(Guid articleId, [FromQuery] int version,
        CancellationToken cancellationToken)
    {
        var result = await articles.DeleteAsync(articleId, version, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet(ApiRoutes.HelpTickets)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("List the workspace's support requests with status counts")]
    public async Task<ActionResult<SupportTicketListResponse>> ListTickets(
        [FromQuery] SupportTicketListQuery query, CancellationToken cancellationToken)
    {
        var result = await tickets.ListAsync(query, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportTicketListResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.HelpTicket)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("Read a support request with its messages")]
    public async Task<ActionResult<SupportTicketResponse>> GetTicket(Guid ticketId, CancellationToken cancellationToken)
    {
        var result = await tickets.GetAsync(ticketId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportTicketResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.HelpTicketMessages)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("Answer a support request and notify the learner")]
    public async Task<ActionResult<SupportTicketResponse>> ReplyTicket(Guid ticketId,
        SupportTicketMessageRequest request, CancellationToken cancellationToken)
    {
        var result = await tickets.ReplyAsync(ticketId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportTicketResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.HelpTicketClose)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("Close a support request")]
    public async Task<ActionResult<SupportTicketResponse>> CloseTicket(Guid ticketId,
        CancellationToken cancellationToken)
    {
        var result = await tickets.CloseAsync(ticketId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportTicketResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.HelpTicketAttention)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("How many requests wait for support: the caller's (or their department's) and unassigned ones")]
    public async Task<ActionResult<SupportAttentionResponse>> TicketAttention(CancellationToken cancellationToken)
    {
        var result = await tickets.AttentionAsync(cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportAttentionResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.HelpAssignees)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("People who handle support and the departments a request can be given to")]
    public async Task<ActionResult<SupportAssigneesResponse>> Assignees(CancellationToken cancellationToken)
    {
        var result = await tickets.AssigneesAsync(cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportAssigneesResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.HelpTicketAssign)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("Give a support request to one person or one department (both empty: unassigned); tells the new owner")]
    public async Task<ActionResult<SupportTicketResponse>> AssignTicket(Guid ticketId, AssignSupportTicketRequest request,
        CancellationToken cancellationToken)
    {
        var result = await tickets.AssignAsync(ticketId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportTicketResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.HelpRouting)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("The default owner of new requests per topic")]
    public async Task<ActionResult<SupportRoutingResponse>> Routing(CancellationToken cancellationToken)
    {
        var result = await tickets.GetRoutingAsync(cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportRoutingResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.HelpRouting)]
    [Authorize(Policy = Permissions.HelpCenter.Manage)]
    [EndpointSummary("Replace the default owners of new requests per topic")]
    public async Task<ActionResult<SupportRoutingResponse>> UpdateRouting(UpdateSupportRoutingRequest request,
        CancellationToken cancellationToken)
    {
        var result = await tickets.UpdateRoutingAsync(request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SupportRoutingResponse>(result.Error!);
    }
}
