using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

/// <summary>Private agent groups: each group belongs to one user and has independent conversations.</summary>
[ApiController]
[Authorize(policy: Permissions.Agent.Chat)]
[Route(ApiRoutes.AgentGroups)]
public sealed class AgentGroupsController(
    IAgentGroupService groups,
    IAgentGroupConversationService conversations,
    IAgentGroupAttachmentService attachments,
    ICurrentUser user,
    ICurrentTenantService tenant,
    ITenantMembershipService membership) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("List the current user's agent groups, most recent activity first")]
    public async Task<ActionResult<IReadOnlyList<AgentGroupResponse>>> List(CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<IReadOnlyList<AgentGroupResponse>>(error);
        var result = await groups.ListAsync(TenantId, UserId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<AgentGroupResponse>>(result.Error!);
    }

    [HttpPost]
    [EndpointSummary("Create a group with a coordinator and 2-8 chat-capable member agents")]
    public async Task<ActionResult<AgentGroupResponse>> Create(SaveAgentGroupRequest request, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<AgentGroupResponse>(error);
        var result = await groups.CreateAsync(TenantId, UserId, request, cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(Get), new { groupId = result.Value!.Id }, result.Value)
            : this.ToErrorResult<AgentGroupResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentGroupById)]
    [EndpointSummary("Get an owned group with its members and responsibilities")]
    public async Task<ActionResult<AgentGroupResponse>> Get(Guid groupId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<AgentGroupResponse>(error);
        var result = await groups.GetAsync(TenantId, UserId, groupId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentGroupResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.AgentGroupById)]
    [EndpointSummary("Replace an owned group's name, coordinator, members and responsibilities")]
    public async Task<ActionResult<AgentGroupResponse>> Update(
        Guid groupId, SaveAgentGroupRequest request, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<AgentGroupResponse>(error);
        var result = await groups.UpdateAsync(TenantId, UserId, groupId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentGroupResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.AgentGroupById)]
    [EndpointSummary("Soft-delete an owned group, stop its runs and its conversations")]
    public async Task<IActionResult> Delete(Guid groupId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult(error);
        var result = await groups.DeleteAsync(TenantId, UserId, groupId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentGroupConversations)]
    [EndpointSummary("List the group's conversations, newest activity first")]
    public async Task<ActionResult<AgentChatPageResponse<AgentGroupConversationResponse>>> ListConversations(
        Guid groupId, CancellationToken cancellationToken, [FromQuery] string? cursor = null, [FromQuery] int pageSize = 30)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult<AgentChatPageResponse<AgentGroupConversationResponse>>(error);
        var result = await conversations.ListConversationsAsync(TenantId, UserId, groupId, cursor, pageSize, cancellationToken);
        return result.IsSuccess ? Ok(result.Value)
            : this.ToErrorResult<AgentChatPageResponse<AgentGroupConversationResponse>>(result.Error!);
    }

    [HttpPatch(ApiRoutes.AgentGroupConversation)]
    [EndpointSummary("Rename or archive a group conversation")]
    public async Task<ActionResult<AgentGroupConversationResponse>> UpdateConversation(
        Guid groupId, Guid conversationId, UpdateAgentGroupConversationRequest request, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<AgentGroupConversationResponse>(error);
        var result = await conversations.UpdateConversationAsync(
            TenantId, UserId, groupId, conversationId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentGroupConversationResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.AgentGroupConversations)]
    [EndpointSummary("Soft-delete all of the group's conversations, stopping active runs; the group itself is kept")]
    public async Task<ActionResult<int>> DeleteAllConversations(Guid groupId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<int>(error);
        var result = await conversations.DeleteAllConversationsAsync(TenantId, UserId, groupId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<int>(result.Error!);
    }

    [HttpDelete(ApiRoutes.AgentGroupConversation)]
    [EndpointSummary("Soft-delete a group conversation and stop its active run")]
    public async Task<IActionResult> DeleteConversation(Guid groupId, Guid conversationId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult(error);
        var result = await conversations.DeleteConversationAsync(TenantId, UserId, groupId, conversationId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentGroupConversationMessages)]
    [EndpointSummary("Read a page of group messages, newest first")]
    public async Task<ActionResult<AgentChatPageResponse<AgentGroupMessageResponse>>> ListMessages(
        Guid groupId, Guid conversationId, CancellationToken cancellationToken, [FromQuery] string? cursor = null,
        [FromQuery] int pageSize = 50)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult<AgentChatPageResponse<AgentGroupMessageResponse>>(error);
        var result = await conversations.ListMessagesAsync(
            TenantId, UserId, groupId, conversationId, cursor, pageSize, cancellationToken);
        return result.IsSuccess ? Ok(result.Value)
            : this.ToErrorResult<AgentChatPageResponse<AgentGroupMessageResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentGroupConversationState)]
    [EndpointSummary("Poll new messages after a sequence number and the latest run's live progress")]
    public async Task<ActionResult<AgentGroupStateResponse>> GetState(
        Guid groupId, Guid conversationId, CancellationToken cancellationToken, [FromQuery] long afterSequence = 0)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<AgentGroupStateResponse>(error);
        var result = await conversations.GetStateAsync(TenantId, UserId, groupId, conversationId, afterSequence, cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult<AgentGroupStateResponse>(result.Error!);
        Response.Headers.CacheControl = "no-store";
        return Ok(result.Value);
    }

    [HttpPost(ApiRoutes.AgentGroupMessages)]
    [EndpointSummary("Post a user message; starts a coordinator run or nudges the active one")]
    public async Task<ActionResult<SendAgentGroupMessageResponse>> Send(
        Guid groupId, SendAgentGroupMessageRequest request, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<SendAgentGroupMessageResponse>(error);
        var result = await conversations.SendAsync(TenantId, UserId, groupId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SendAgentGroupMessageResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentGroupAttachments)]
    [EndpointSummary("Issue a five-minute create-only private upload capability for a group chat file")]
    public async Task<ActionResult<ChatAttachmentUploadResponse>> CreateAttachment(
        Guid groupId, CreateAgentGroupAttachmentRequest request, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<ChatAttachmentUploadResponse>(error);
        var result = await attachments.CreateAsync(TenantId, UserId, groupId, request, cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(DownloadAttachment), new { groupId, attachmentId = result.Value!.Id }, result.Value)
            : this.ToErrorResult<ChatAttachmentUploadResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentGroupAttachmentVerify)]
    [EndpointSummary("Verify an uploaded group chat file's size, MIME type, content signature and blob version")]
    public async Task<ActionResult<ChatAttachmentResponse>> VerifyAttachment(
        Guid groupId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<ChatAttachmentResponse>(error);
        var result = await attachments.VerifyAsync(TenantId, UserId, groupId, attachmentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ChatAttachmentResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentGroupAttachment)]
    [EndpointSummary("Download an owned verified group chat file without exposing its private blob path")]
    public async Task<ActionResult<ChatAttachmentContent>> DownloadAttachment(
        Guid groupId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<ChatAttachmentContent>(error);
        var result = await attachments.DownloadAsync(TenantId, UserId, groupId, attachmentId, cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult<ChatAttachmentContent>(result.Error!);
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return Ok(result.Value);
    }

    [HttpGet(ApiRoutes.AgentGroupAttachmentLink)]
    [EndpointSummary("A read-only link to an owned verified group chat file that expires after five minutes")]
    public async Task<ActionResult<ChatAttachmentLink>> AttachmentLink(
        Guid groupId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<ChatAttachmentLink>(error);
        var result = await attachments.LinkAsync(TenantId, UserId, groupId, attachmentId, cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult<ChatAttachmentLink>(result.Error!);
        Response.Headers.CacheControl = "private, no-store";
        return Ok(result.Value);
    }

    [HttpDelete(ApiRoutes.AgentGroupAttachment)]
    [EndpointSummary("Remove an owned unsent group chat file and schedule cleanup retries")]
    public async Task<IActionResult> DeleteAttachment(Guid groupId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult(error);
        var result = await attachments.DeleteAsync(TenantId, UserId, groupId, attachmentId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentGroupAgentRun)]
    [EndpointSummary("The steps (inputs and outputs) of a member's traced reply")]
    public async Task<ActionResult<AgentChatRunResponse>> AgentRun(
        Guid groupId, Guid conversationId, Guid runId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<AgentChatRunResponse>(error);
        var result = await conversations.GetRunAsync(TenantId, UserId, groupId, conversationId, runId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentChatRunResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentGroupRunStop)]
    [EndpointSummary("Stop a queued or running group run; a streaming reply keeps its partial text")]
    public async Task<ActionResult<AgentGroupRunResponse>> StopRun(
        Guid groupId, Guid conversationId, Guid runId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<AgentGroupRunResponse>(error);
        var result = await conversations.StopAsync(TenantId, UserId, groupId, conversationId, runId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentGroupRunResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentGroupRunRetry)]
    [EndpointSummary("Resume the latest failed or stopped run from the step that did not finish")]
    public async Task<ActionResult<AgentGroupRunResponse>> RetryRun(
        Guid groupId, Guid conversationId, Guid runId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error) return this.ToErrorResult<AgentGroupRunResponse>(error);
        var result = await conversations.RetryAsync(TenantId, UserId, groupId, conversationId, runId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentGroupRunResponse>(result.Error!);
    }

    private Guid TenantId => tenant.TenantId!.Value;

    private Guid UserId => user.UserId!.Value;

    private async Task<AppError?> ScopeErrorAsync(CancellationToken cancellationToken)
    {
        if (tenant.TenantId is null || tenant.TenantId == Guid.Empty) return AgentErrors.TenantContextRequired;
        if (user.UserId is null || user.UserId == Guid.Empty) return AgentErrors.UserContextRequired;
        return await membership.IsActiveMemberAsync(tenant.TenantId.Value, user.UserId.Value, cancellationToken)
            ? null
            : AgentErrors.TenantMembershipRequired;
    }
}
