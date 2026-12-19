using System.Text;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Api.Middlewares;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Channels;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Application.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Lumora.Core.Api.Features.Channels.Controllers;

/// <summary>An agent's messaging channels (2026-12-07): connect a Telegram bot or a Facebook Page, pause it, remove it.</summary>
[ApiController]
[Authorize]
public sealed class AgentChannelsController(IAgentChannelService channels, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet(ApiRoutes.ChannelSetup)]
    [Authorize(Policy = Permissions.Agent.ManageChannels)]
    public async Task<ActionResult<ChannelSetupResponse>> Setup(CancellationToken cancellationToken) =>
        (await channels.GetSetupAsync(cancellationToken)).Value!;

    [HttpGet(ApiRoutes.AgentChannels)]
    [Authorize(Policy = Permissions.Agent.ManageChannels)]
    public async Task<ActionResult<IReadOnlyList<AgentChannelResponse>>> List(Guid agentId, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not Guid tenantId)
            return this.ToErrorResult<IReadOnlyList<AgentChannelResponse>>(TenantErrors.MembershipRequired);
        var result = await channels.ListAsync(tenantId, agentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<AgentChannelResponse>>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentChannels)]
    [Authorize(Policy = Permissions.Agent.ManageChannels)]
    public async Task<ActionResult<AgentChannelResponse>> Connect(Guid agentId, [FromBody] ConnectAgentChannelRequest request,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId) return this.UnauthorizedError();
        if (currentUser.TenantId is not Guid tenantId) return this.ToErrorResult<AgentChannelResponse>(TenantErrors.MembershipRequired);
        var result = await channels.ConnectAsync(tenantId, userId, agentId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentChannelResponse>(result.Error!);
    }

    [HttpPatch(ApiRoutes.AgentChannels + "/{channelId:guid}")]
    [Authorize(Policy = Permissions.Agent.ManageChannels)]
    public async Task<ActionResult<AgentChannelResponse>> Update(Guid agentId, Guid channelId,
        [FromBody] UpdateAgentChannelRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not Guid tenantId) return this.ToErrorResult<AgentChannelResponse>(TenantErrors.MembershipRequired);
        var result = await channels.UpdateAsync(tenantId, agentId, channelId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentChannelResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.AgentChannels + "/{channelId:guid}")]
    [Authorize(Policy = Permissions.Agent.ManageChannels)]
    public async Task<IActionResult> Delete(Guid agentId, Guid channelId, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not Guid tenantId) return this.ToErrorResult(TenantErrors.MembershipRequired);
        var result = await channels.DeleteAsync(tenantId, agentId, channelId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }
}

/// <summary>
/// Connect links (2026-12-10): a link the customer opens to connect their own Facebook Page to the agent. The address
/// is returned once, when the link is made; a new link revokes the previous one.
/// </summary>
[ApiController]
[Authorize(Policy = Permissions.Agent.ManageChannels)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.AgentChannelConnectLinks)]
public sealed class AgentChannelConnectLinksController(IChannelConnectLinkService links, ICurrentUser currentUser) : ControllerBase
{
    [HttpPost]
    [EndpointSummary("Make a link the customer opens to connect their Facebook Page (revokes the previous one)")]
    public async Task<ActionResult<ChannelConnectLinkCreated>> Create(Guid agentId, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId) return this.UnauthorizedError();
        if (currentUser.TenantId is not Guid tenantId) return this.ToErrorResult<ChannelConnectLinkCreated>(TenantErrors.MembershipRequired);
        var result = await links.CreateLinkAsync(tenantId, userId, agentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ChannelConnectLinkCreated>(result.Error!);
    }

    [HttpGet]
    [EndpointSummary("The link still waiting for the customer, if any (without its address)")]
    public async Task<ActionResult<IReadOnlyList<ChannelConnectLinkResponse>>> List(Guid agentId, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not Guid tenantId)
            return this.ToErrorResult<IReadOnlyList<ChannelConnectLinkResponse>>(TenantErrors.MembershipRequired);
        var result = await links.ListLinksAsync(tenantId, agentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<ChannelConnectLinkResponse>>(result.Error!);
    }

    [HttpDelete("{linkId:guid}")]
    [EndpointSummary("Revoke a link")]
    public async Task<IActionResult> Revoke(Guid agentId, Guid linkId, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId) return this.UnauthorizedError();
        if (currentUser.TenantId is not Guid tenantId) return this.ToErrorResult(TenantErrors.MembershipRequired);
        var result = await links.RevokeLinkAsync(tenantId, userId, agentId, linkId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }
}

/// <summary>
/// The customer's side of a connect link, without signing in to Lumora (2026-12-10). Every call is a POST with the
/// link's token in the body, so it stays out of addresses and logs; opening the page changes nothing. No Facebook token
/// is ever returned: the sign-in and the list of Pages travel sealed by the server.
/// </summary>
[ApiController]
[AllowAnonymous]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[EnableRateLimiting(RateLimitPolicies.ChannelConnect)]
[Route(ApiRoutes.MessengerConnect)]
public sealed class MessengerConnectController(IChannelConnectLinkService links) : ControllerBase
{
    [HttpPost("describe")]
    [EndpointSummary("The workspace and agent a link connects to")]
    public async Task<ActionResult<ChannelConnectDescription>> Describe(ChannelConnectTokenRequest request,
        CancellationToken cancellationToken) => Respond(await links.DescribeLinkAsync(request, cancellationToken));

    [HttpPost("start")]
    [EndpointSummary("The Facebook sign-in address")]
    public async Task<ActionResult<ChannelConnectStart>> Start(ChannelConnectTokenRequest request, CancellationToken cancellationToken) =>
        Respond(await links.StartLinkAsync(request, cancellationToken));

    [HttpPost("complete")]
    [EndpointSummary("Finish the Facebook sign-in and list the Pages")]
    public async Task<ActionResult<ChannelConnectPages>> Complete(ChannelConnectCompleteRequest request,
        CancellationToken cancellationToken) => Respond(await links.CompleteLinkAsync(request, cancellationToken));

    [HttpPost("select")]
    [EndpointSummary("Connect the chosen Page to the agent")]
    public async Task<ActionResult<ChannelConnectResult>> Select(ChannelConnectSelectRequest request,
        CancellationToken cancellationToken) => Respond(await links.SelectLinkPageAsync(request, cancellationToken));

    private ActionResult<T> Respond<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
}

/// <summary>
/// The apps call these without a Lumora session; each call is authenticated by the app's secret (Telegram's secret
/// token for that bot, Messenger's signature with the app secret) and answered at once. The reply runs afterwards.
/// </summary>
[ApiController]
[AllowAnonymous]
[AllowDuringMaintenance]
public sealed class ChannelWebhooksController(IChannelWebhookService webhooks) : ControllerBase
{
    private const int MaxPayloadBytes = 256 * 1024;

    [HttpPost(ApiRoutes.TelegramWebhook)]
    [RequestSizeLimit(MaxPayloadBytes)]
    public async Task<IActionResult> Telegram(Guid channelId, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(cancellationToken);
        var secret = Request.Headers["X-Telegram-Bot-Api-Secret-Token"].FirstOrDefault();
        return await webhooks.HandleTelegramAsync(channelId, secret, body, cancellationToken) ? Ok() : Unauthorized();
    }

    [HttpGet(ApiRoutes.MessengerWebhook)]
    public IActionResult VerifyMessenger(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? verifyToken,
        [FromQuery(Name = "hub.challenge")] string? challenge) =>
        webhooks.VerifyMessenger(mode, verifyToken, challenge) is { } answer ? Content(answer, "text/plain") : Forbid();

    [HttpPost(ApiRoutes.MessengerWebhook)]
    [RequestSizeLimit(MaxPayloadBytes)]
    public async Task<IActionResult> Messenger(CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, cancellationToken);
        var signature = Request.Headers["X-Hub-Signature-256"].FirstOrDefault();
        return await webhooks.HandleMessengerAsync(signature, buffer.ToArray(), cancellationToken) ? Ok() : Unauthorized();
    }
}

/// <summary>The customer inbox (2026-12-07): conversations from messaging channels, taken over and answered by people.</summary>
[ApiController]
[Authorize]
[Route(ApiRoutes.Inbox)]
public sealed class InboxController(IChannelInboxService inbox, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.Inbox.Use)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<ChannelConversationPage>> List([FromQuery] ChannelInboxQuery query, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not Guid tenantId) return this.ToErrorResult<ChannelConversationPage>(TenantErrors.MembershipRequired);
        var result = await inbox.ListAsync(tenantId, query, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ChannelConversationPage>(result.Error!);
    }

    [HttpGet("{conversationId:guid}")]
    [Authorize(Policy = Permissions.Inbox.Use)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<ActionResult<ChannelConversationDetail>> Get(Guid conversationId, CancellationToken cancellationToken) =>
        RunAsync((tenantId, _) => inbox.GetAsync(tenantId, conversationId, cancellationToken));

    [HttpPost("{conversationId:guid}/reply")]
    [Authorize(Policy = Permissions.Inbox.Use)]
    public Task<ActionResult<ChannelConversationDetail>> Reply(Guid conversationId, [FromBody] ChannelReplyRequest request,
        CancellationToken cancellationToken) =>
        RunAsync((tenantId, userId) => inbox.ReplyAsync(tenantId, userId, conversationId, request, cancellationToken));

    [HttpPost("{conversationId:guid}/take-over")]
    [Authorize(Policy = Permissions.Inbox.Use)]
    public Task<ActionResult<ChannelConversationDetail>> TakeOver(Guid conversationId, CancellationToken cancellationToken) =>
        RunAsync((tenantId, userId) => inbox.TakeOverAsync(tenantId, userId, conversationId, cancellationToken));

    [HttpPost("{conversationId:guid}/return-to-agent")]
    [Authorize(Policy = Permissions.Inbox.Use)]
    public Task<ActionResult<ChannelConversationDetail>> ReturnToAgent(Guid conversationId, CancellationToken cancellationToken) =>
        RunAsync((tenantId, userId) => inbox.ReturnToAgentAsync(tenantId, userId, conversationId, cancellationToken));

    [HttpPost("{conversationId:guid}/close")]
    [Authorize(Policy = Permissions.Inbox.Use)]
    public Task<ActionResult<ChannelConversationDetail>> Close(Guid conversationId, CancellationToken cancellationToken) =>
        RunAsync((tenantId, userId) => inbox.CloseAsync(tenantId, userId, conversationId, cancellationToken));

    // ---- A person's files for a reply (2026-12-19), uploaded like chat attachments ----

    [HttpPost("{conversationId:guid}/attachments")]
    [Authorize(Policy = Permissions.Inbox.Use)]
    [EndpointSummary("Issue a five-minute create-only upload for a file to send to the customer")]
    public Task<ActionResult<ChatAttachmentUploadResponse>> CreateAttachment(Guid conversationId,
        [FromBody] CreateChannelAttachmentRequest request, CancellationToken cancellationToken) =>
        RunAsync((tenantId, userId) => inbox.CreateAttachmentAsync(tenantId, userId, conversationId, request, cancellationToken));

    [HttpPost("{conversationId:guid}/attachments/{attachmentId:guid}/verify")]
    [Authorize(Policy = Permissions.Inbox.Use)]
    [EndpointSummary("Verify an uploaded file's size, type and content before it is sent")]
    public Task<ActionResult<ChannelAttachmentResponse>> VerifyAttachment(Guid conversationId, Guid attachmentId,
        CancellationToken cancellationToken) =>
        RunAsync((tenantId, userId) => inbox.VerifyAttachmentAsync(tenantId, userId, conversationId, attachmentId, cancellationToken));

    [HttpDelete("{conversationId:guid}/attachments/{attachmentId:guid}")]
    [Authorize(Policy = Permissions.Inbox.Use)]
    [EndpointSummary("Remove an uploaded file that was not sent")]
    public async Task<IActionResult> DeleteAttachment(Guid conversationId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId) return this.UnauthorizedError();
        if (currentUser.TenantId is not Guid tenantId) return this.ToErrorResult(TenantErrors.MembershipRequired);
        var result = await inbox.DeleteAttachmentAsync(tenantId, userId, conversationId, attachmentId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet("{conversationId:guid}/attachments/{attachmentId:guid}/link")]
    [Authorize(Policy = Permissions.Inbox.Use)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [EndpointSummary("A read-only link to a file of the conversation that expires after five minutes")]
    public Task<ActionResult<ChatAttachmentLink>> AttachmentLink(Guid conversationId, Guid attachmentId,
        CancellationToken cancellationToken) =>
        RunAsync((tenantId, _) => inbox.LinkAttachmentAsync(tenantId, conversationId, attachmentId, cancellationToken));

    private Task<ActionResult<ChannelConversationDetail>> RunAsync(
        Func<Guid, Guid, Task<Lumora.Core.Application.Common.Result<ChannelConversationDetail>>> action) =>
        RunAsync<ChannelConversationDetail>(action);

    private async Task<ActionResult<T>> RunAsync<T>(Func<Guid, Guid, Task<Lumora.Core.Application.Common.Result<T>>> action)
    {
        if (currentUser.UserId is not Guid userId) return this.UnauthorizedError();
        if (currentUser.TenantId is not Guid tenantId) return this.ToErrorResult<T>(TenantErrors.MembershipRequired);
        var result = await action(tenantId, userId);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
    }
}
