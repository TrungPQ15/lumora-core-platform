using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

[ApiController]
[Authorize(policy: Permissions.Agent.Chat)]
[Route(ApiRoutes.Agents)]
public sealed class AgentChatManagementController(
    IAgentChatSessionService sessions,
    IAgentChatQueryService queries,
    IAgentChatAttachmentService attachments,
    ICurrentUser user,
    ICurrentTenantService tenant,
    ITenantMembershipService membership,
    IAgentAccessService agentAccess) : ControllerBase
{
    [HttpGet(ApiRoutes.AgentChatSession)]
    [EndpointSummary("Get an owned conversation's title, model and archive state")]
    public async Task<ActionResult<AgentChatSessionResponse>> Get(Guid agentId, Guid sessionId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error)
            return this.ToErrorResult<AgentChatSessionResponse>(error);
        var result = await queries.GetSessionAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, sessionId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentChatSessionResponse>(result.Error!);
    }

    [HttpPatch(ApiRoutes.AgentChatSession)]
    [EndpointSummary("Rename or archive an owned conversation")]
    public async Task<ActionResult<AgentChatSessionResponse>> Update(
        Guid agentId, Guid sessionId, UpdateChatSessionRequest request, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error)
            return this.ToErrorResult<AgentChatSessionResponse>(error);
        var result = await sessions.UpdateAsync(tenant.TenantId!.Value, user.UserId!.Value,
            agentId, sessionId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentChatSessionResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.AgentChatSession)]
    [EndpointSummary("Soft-delete an owned conversation and schedule private attachment cleanup")]
    public async Task<IActionResult> Delete(Guid agentId, Guid sessionId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error) return this.ToErrorResult(error);
        var result = await sessions.DeleteAsync(tenant.TenantId!.Value, user.UserId!.Value,
            agentId, sessionId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpDelete(ApiRoutes.AgentChatSessions)]
    [EndpointSummary("Soft-delete all of the user's conversations with an agent and remove their attachments")]
    public async Task<ActionResult<int>> DeleteAll(Guid agentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error) return this.ToErrorResult<int>(error);
        var result = await sessions.DeleteAllAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<int>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentChatAttachments)]
    [EndpointSummary("Issue a five-minute create-only private chat upload capability")]
    public async Task<ActionResult<ChatAttachmentUploadResponse>> CreateAttachment(
        Guid agentId, CreateChatAttachmentRequest request, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error)
            return this.ToErrorResult<ChatAttachmentUploadResponse>(error);
        var result = await attachments.CreateAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, request, cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(DownloadAttachment), new { agentId, attachmentId = result.Value!.Id }, result.Value)
            : this.ToErrorResult<ChatAttachmentUploadResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentChatAttachmentVerify)]
    [EndpointSummary("Verify uploaded size, MIME type, content signature and immutable blob version")]
    public async Task<ActionResult<ChatAttachmentResponse>> VerifyAttachment(
        Guid agentId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error)
            return this.ToErrorResult<ChatAttachmentResponse>(error);
        var result = await attachments.VerifyAsync(tenant.TenantId!.Value, user.UserId!.Value,
            agentId, attachmentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ChatAttachmentResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentChatAttachment)]
    [EndpointSummary("Download an owned verified attachment without exposing its private blob path")]
    public async Task<IActionResult> DownloadAttachment(Guid agentId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error) return this.ToErrorResult(error);
        var result = await attachments.DownloadAsync(tenant.TenantId!.Value, user.UserId!.Value,
            agentId, attachmentId, cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult(result.Error!);
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return Ok(result.Value);
    }

    [HttpGet(ApiRoutes.AgentChatAttachmentLink)]
    [EndpointSummary("A read-only link to an owned verified attachment that expires after five minutes")]
    public async Task<ActionResult<ChatAttachmentLink>> AttachmentLink(Guid agentId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error) return this.ToErrorResult<ChatAttachmentLink>(error);
        var result = await attachments.LinkAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, attachmentId, cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult<ChatAttachmentLink>(result.Error!);
        Response.Headers.CacheControl = "private, no-store";
        return Ok(result.Value);
    }

    [HttpGet(ApiRoutes.AgentChatAttachmentTableLink)]
    [EndpointSummary("A read-only link to one sheet of an owned workbook attachment as CSV, expiring after five minutes")]
    public async Task<ActionResult<ChatAttachmentLink>> AttachmentTableLink(
        Guid agentId, Guid attachmentId, Guid tableId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error) return this.ToErrorResult<ChatAttachmentLink>(error);
        var result = await attachments.TableLinkAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, attachmentId, tableId,
            cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult<ChatAttachmentLink>(result.Error!);
        Response.Headers.CacheControl = "private, no-store";
        return Ok(result.Value);
    }

    [HttpGet(ApiRoutes.AgentChatAttachmentTables)]
    [EndpointSummary("List the CSV tables derived from an owned workbook attachment (one per sheet)")]
    public async Task<ActionResult<IReadOnlyList<ChatAttachmentTableResponse>>> ListAttachmentTables(
        Guid agentId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error)
            return this.ToErrorResult<IReadOnlyList<ChatAttachmentTableResponse>>(error);
        var result = await attachments.ListTablesAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, attachmentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<ChatAttachmentTableResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentChatAttachmentText)]
    [EndpointSummary("A text preview of an owned PDF or Word attachment")]
    public async Task<ActionResult<ChatAttachmentTextResponse>> PreviewAttachmentText(
        Guid agentId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error) return this.ToErrorResult<ChatAttachmentTextResponse>(error);
        var result = await attachments.PreviewTextAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, attachmentId, cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult<ChatAttachmentTextResponse>(result.Error!);
        Response.Headers.CacheControl = "private, no-store";
        return Ok(result.Value);
    }

    [HttpGet(ApiRoutes.AgentChatAttachmentTable)]
    [EndpointSummary("Download one sheet of an owned workbook attachment as CSV")]
    public async Task<IActionResult> DownloadAttachmentTable(
        Guid agentId, Guid attachmentId, Guid tableId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error) return this.ToErrorResult(error);
        var result = await attachments.DownloadTableAsync(tenant.TenantId!.Value, user.UserId!.Value,
            agentId, attachmentId, tableId, cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult(result.Error!);
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return Ok(result.Value);
    }

    [HttpDelete(ApiRoutes.AgentChatAttachment)]
    [EndpointSummary("Remove an owned unsent attachment and schedule cleanup retries")]
    public async Task<IActionResult> DeleteAttachment(Guid agentId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error) return this.ToErrorResult(error);
        var result = await attachments.DeleteAsync(tenant.TenantId!.Value, user.UserId!.Value,
            agentId, attachmentId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentChatAttachmentCleanup)]
    [EndpointSummary("Retry owned attachment cleanup and remove expired abandoned uploads (100 per batch)")]
    public async Task<ActionResult<int>> CleanupAttachments(Guid agentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, cancellationToken) is { } error) return this.ToErrorResult<int>(error);
        var result = await attachments.CleanupAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<int>(result.Error!);
    }

    private async Task<AppError?> ScopeErrorAsync(Guid agentId, CancellationToken cancellationToken)
    {
        if (tenant.TenantId is null || tenant.TenantId == Guid.Empty) return AgentErrors.TenantContextRequired;
        if (user.UserId is null || user.UserId == Guid.Empty) return AgentErrors.UserContextRequired;
        if (!await membership.IsActiveMemberAsync(tenant.TenantId.Value, user.UserId.Value, cancellationToken))
            return AgentErrors.TenantMembershipRequired;
        return await agentAccess.AuthorizeAsync(
            tenant.TenantId.Value, user.UserId.Value, agentId, AgentAccessRequirement.Chat, cancellationToken);
    }
}
