using System.Text;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Api.Middlewares;
using Lumora.Core.Application.Features.Channels;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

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

    private async Task<ActionResult<ChannelConversationDetail>> RunAsync(
        Func<Guid, Guid, Task<Lumora.Core.Application.Common.Result<ChannelConversationDetail>>> action)
    {
        if (currentUser.UserId is not Guid userId) return this.UnauthorizedError();
        if (currentUser.TenantId is not Guid tenantId) return this.ToErrorResult<ChannelConversationDetail>(TenantErrors.MembershipRequired);
        var result = await action(tenantId, userId);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ChannelConversationDetail>(result.Error!);
    }
}
