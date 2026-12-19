using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Api.Features.Agents.Services;
using Lumora.Core.Api.Features.Shared.Attributes;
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
public sealed class AgentVoiceChatController(
    IAgentVoiceChatService voiceChat,
    IAgentVoiceTicketStore voiceTickets,
    ICurrentUser user,
    ICurrentTenantService tenant,
    ITenantMembershipService membership,
    IAgentAccessService agentAccess,
    IConfiguration configuration,
    ILogger<AgentVoiceChatController> logger) : ControllerBase
{
    private const int MaximumAudioMessageBytes = 64 * 1024;
    private const int MaximumControlMessageBytes = 4096;
    private static readonly TimeSpan TicketHandshakeTimeout = TimeSpan.FromSeconds(10);
    private const int MaximumConcurrentVoiceConnections = 32;
    private static readonly SemaphoreSlim VoiceConnectionSlots = new(
        MaximumConcurrentVoiceConnections, MaximumConcurrentVoiceConnections);
    private static readonly JsonSerializerOptions ControlJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private static readonly JsonSerializerOptions ServerJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [HttpGet(ApiRoutes.AgentChatVoiceAvailability)]
    [EndpointSummary("Whether the person can talk with the agent by voice")]
    [EndpointDescription("True when a voice model is enabled in the model catalog and the agent needs no session inputs.")]
    public async Task<ActionResult<AgentVoiceAvailabilityResponse>> GetAvailability(
        Guid agentId, CancellationToken cancellationToken)
    {
        if (tenant.TenantId is not Guid tenantId || tenantId == Guid.Empty)
            return this.ToErrorResult<AgentVoiceAvailabilityResponse>(AgentErrors.TenantContextRequired);
        if (user.UserId is not Guid userId || userId == Guid.Empty)
            return this.ToErrorResult<AgentVoiceAvailabilityResponse>(AgentErrors.UserContextRequired);
        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentVoiceAvailabilityResponse>(accessError);
        return Ok(new AgentVoiceAvailabilityResponse(await voiceChat.IsAvailableAsync(tenantId, agentId, cancellationToken)));
    }

    [HttpPost(ApiRoutes.AgentChatVoiceTicket)]
    [EndpointSummary("Create a short-lived single-use ticket for a realtime voice WebSocket")]
    public async Task<ActionResult<VoiceTicketResponse>> CreateTicket(Guid agentId, CancellationToken cancellationToken)
    {
        if (tenant.TenantId is not Guid tenantId || tenantId == Guid.Empty)
            return this.ToErrorResult<VoiceTicketResponse>(AgentErrors.TenantContextRequired);
        if (user.UserId is not Guid userId || userId == Guid.Empty)
            return this.ToErrorResult<VoiceTicketResponse>(AgentErrors.UserContextRequired);
        if (!await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return this.ToErrorResult<VoiceTicketResponse>(AgentErrors.TenantMembershipRequired);
        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<VoiceTicketResponse>(accessError);
        if (!voiceTickets.TryIssue(new(userId, tenantId, agentId), out var ticket))
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        Response.Headers.CacheControl = "no-store";
        return Ok(new VoiceTicketResponse(ticket, 60));
    }

    [HttpGet(ApiRoutes.AgentChatVoice)]
    [TenantScopeOptional]
    [EndpointSummary("Open an authenticated realtime voice session using a single-use ticket")]
    public async Task<IActionResult> Connect(Guid agentId, CancellationToken cancellationToken)
    {
        if (!HttpContext.WebSockets.IsWebSocketRequest)
            return BadRequest();
        if (!IsAllowedOrigin(Request.Headers.Origin))
            return Forbid();
        if (user.UserId is not Guid userId || userId == Guid.Empty)
            return this.ToErrorResult(AgentErrors.UserContextRequired);

        using var socket = await HttpContext.WebSockets.AcceptWebSocketAsync();
        using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeTimeout.CancelAfter(TicketHandshakeTimeout);
        VoiceClientHandshake? handshake;
        try
        {
            handshake = await ReceiveHandshakeAsync(socket, handshakeTimeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return await CloseRejectedSocketAsync(socket, WebSocketCloseStatus.PolicyViolation, "Voice ticket timed out");
        }
        catch (WebSocketException)
        {
            return await CloseRejectedSocketAsync(socket, WebSocketCloseStatus.PolicyViolation, "Invalid voice handshake");
        }

        if (handshake is null || !voiceTickets.TryConsume(handshake.Ticket, out var ticketScope) ||
            ticketScope is null || ticketScope.UserId != userId || ticketScope.AgentId != agentId ||
            ticketScope.SpeakingAttemptId is not null)
            return await CloseRejectedSocketAsync(socket, WebSocketCloseStatus.PolicyViolation, "Invalid voice ticket");
        if (!await membership.IsActiveMemberAsync(ticketScope.TenantId, userId, cancellationToken))
            return await CloseRejectedSocketAsync(socket, WebSocketCloseStatus.PolicyViolation, "Tenant access is unavailable");
        if (!await VoiceConnectionSlots.WaitAsync(0, cancellationToken))
            return await CloseRejectedSocketAsync(socket, WebSocketCloseStatus.PolicyViolation, "Voice capacity is full");

        try
        {
            var result = await voiceChat.StartAsync(ticketScope.TenantId, userId, agentId, handshake.Language,
                cancellationToken);
            if (!result.IsSuccess || result.Value is null)
            {
                var failureCode = result.Error == Lumora.Core.Application.Features.Billing.Errors.SubscriptionTierErrors.UsageLimitReached
                    ? VoiceClientFailureCode.UsageLimitReached
                    : result.Error == AgentChatErrors.VoiceUnavailable
                    ? VoiceClientFailureCode.VoiceUnavailable
                    : result.Error == AgentChatErrors.AgentNotReady
                        ? VoiceClientFailureCode.AgentNotReady
                        : VoiceClientFailureCode.ProviderUnavailable;
                await CloseRejectedSocketAsync(socket, WebSocketCloseStatus.PolicyViolation,
                    failureCode.ToString());
                return new EmptyResult();
            }

            await using var voiceSession = result.Value;
            using var relayCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var eventTask = SendEventsAsync(socket, voiceSession, relayCancellation.Token);
            var inputTask = ReceiveInputAsync(socket, voiceSession, relayCancellation.Token);
            await Task.WhenAny(eventTask, inputTask);
            await relayCancellation.CancelAsync();
            try
            {
                await Task.WhenAll(eventTask, inputTask);
            }
            catch (OperationCanceledException) when (relayCancellation.IsCancellationRequested)
            {
            }
            catch (WebSocketException)
            {
            }
            catch (Exception exception)
            {
                logger.LogError(
                    "Operation {Operation} failed. AgentId={AgentId}, TraceId={TraceId}, ErrorType={ErrorType}",
                    "RelayRealtimeVoice",
                    agentId,
                    Activity.Current?.TraceId.ToString(),
                    exception.GetType().Name);
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    try
                    {
                        await socket.CloseOutputAsync(
                            WebSocketCloseStatus.InternalServerError,
                            VoiceClientFailureCode.ProviderUnavailable.ToString(),
                            CancellationToken.None);
                    }
                    catch (WebSocketException)
                    {
                    }
                }
                return new EmptyResult();
            }

            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Voice session ended", CancellationToken.None);
            return new EmptyResult();
        }
        finally
        {
            VoiceConnectionSlots.Release();
        }
    }

    // The ticket, and the person's app language for speech recognition and the voice.
    private static async Task<VoiceClientHandshake?> ReceiveHandshakeAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[1024];
        using var message = new MemoryStream();
        WebSocketReceiveResult received;
        do
        {
            received = await socket.ReceiveAsync(buffer, cancellationToken);
            if (received.MessageType != WebSocketMessageType.Text || message.Length + received.Count > 2048)
                throw new WebSocketException("The first voice message must be a bounded ticket handshake.");
            message.Write(buffer, 0, received.Count);
        } while (!received.EndOfMessage);

        var handshake = JsonSerializer.Deserialize<VoiceClientHandshake>(message.ToArray(), ControlJsonOptions);
        return handshake?.Type == VoiceClientHandshakeType.Authenticate &&
               !string.IsNullOrWhiteSpace(handshake.Ticket) && handshake.Ticket.Length <= 100 &&
               handshake.Language is null or { Length: <= 16 }
            ? handshake
            : null;
    }

    private static async Task<IActionResult> CloseRejectedSocketAsync(
        WebSocket socket,
        WebSocketCloseStatus closeStatus,
        string description)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            await socket.CloseOutputAsync(closeStatus, description, CancellationToken.None);
        return new EmptyResult();
    }

    private bool IsAllowedOrigin(string? originHeader)
    {
        if (!Uri.TryCreate(originHeader, UriKind.Absolute, out var requestOrigin) ||
            requestOrigin.AbsolutePath != "/" || requestOrigin.Query.Length > 0 || requestOrigin.Fragment.Length > 0)
            return false;

        return configuration.GetSection(ApiConfigurationKeys.CorsAllowedOrigins).GetChildren()
            .Select(section => section.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => Uri.TryCreate(value, UriKind.Absolute, out var allowed) ? allowed : null)
            .Any(allowed => allowed is not null &&
                string.Equals(allowed.GetLeftPart(UriPartial.Authority),
                    requestOrigin.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase));
    }

    private static async Task SendEventsAsync(
        WebSocket socket,
        IAgentVoiceChatSession voiceSession,
        CancellationToken cancellationToken)
    {
        await foreach (var item in voiceSession.ReadEventsAsync(cancellationToken))
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new VoiceServerMessage(
                item.Type,
                item.SessionId,
                item.Text,
                item.Audio.IsEmpty ? null : Convert.ToBase64String(item.Audio.Span),
                item.ItemId,
                item.ContentIndex,
                item.ResponseStatus,
                item.ErrorCode), ServerJsonOptions);
            await socket.SendAsync(payload, WebSocketMessageType.Text, true, cancellationToken);
            if (item.Type == AgentVoiceChatEventType.Error)
                return;
        }
    }

    private static async Task ReceiveInputAsync(
        WebSocket socket,
        IAgentVoiceChatSession voiceSession,
        CancellationToken cancellationToken)
    {
        var receiveBuffer = new byte[16 * 1024];
        while (socket.State == WebSocketState.Open)
        {
            using var message = new MemoryStream();
            WebSocketMessageType? messageType = null;
            WebSocketReceiveResult received;
            do
            {
                received = await socket.ReceiveAsync(receiveBuffer, cancellationToken);
                if (received.MessageType == WebSocketMessageType.Close)
                    return;
                messageType ??= received.MessageType;
                if (received.MessageType != messageType)
                    throw new WebSocketException("Mixed WebSocket message types are not supported.");
                var maximum = messageType == WebSocketMessageType.Binary
                    ? MaximumAudioMessageBytes
                    : MaximumControlMessageBytes;
                if (message.Length + received.Count > maximum)
                    throw new WebSocketException("WebSocket message exceeds the configured limit.");
                message.Write(receiveBuffer, 0, received.Count);
            } while (!received.EndOfMessage);

            if (messageType == WebSocketMessageType.Binary)
            {
                if (message.Length == 0 || message.Length % sizeof(short) != 0)
                    throw new WebSocketException("Audio frames must contain PCM16 samples.");
                await voiceSession.SendAudioAsync(message.ToArray(), cancellationToken);
                continue;
            }

            var control = JsonSerializer.Deserialize<VoiceClientControl>(message.ToArray(), ControlJsonOptions);
            if (control is null)
                throw new WebSocketException("Invalid voice control message.");
            switch (control.Type)
            {
                case VoiceClientControlType.Interrupt:
                    await voiceSession.CancelResponseAsync(cancellationToken);
                    break;
                case VoiceClientControlType.Truncate when !string.IsNullOrWhiteSpace(control.ItemId) &&
                    control.ItemId.Length <= 200 && control.ContentIndex >= 0 && control.AudioEndMilliseconds >= 0 &&
                    control.AudioEndMilliseconds <= 60_000:
                    await voiceSession.TruncateOutputAudioAsync(control.ItemId, control.ContentIndex,
                        control.AudioEndMilliseconds, cancellationToken);
                    break;
                case VoiceClientControlType.End:
                    return;
                default:
                    throw new WebSocketException("Invalid voice control message.");
            }
        }
    }

    private enum VoiceClientHandshakeType { Authenticate }
    private enum VoiceClientControlType { Interrupt, Truncate, End }
    private enum VoiceClientFailureCode { VoiceUnavailable, AgentNotReady, ProviderUnavailable, UsageLimitReached }

    private sealed record VoiceClientHandshake(VoiceClientHandshakeType Type, string Ticket, string? Language = null);

    private sealed record VoiceClientControl(
        VoiceClientControlType Type,
        string? ItemId = null,
        int ContentIndex = 0,
        int AudioEndMilliseconds = 0);

    private sealed record VoiceServerMessage(
        AgentVoiceChatEventType Type,
        Guid? SessionId,
        string? Text,
        string? AudioBase64,
        string? ItemId,
        int? ContentIndex,
        Lumora.AI.Platform.Abstractions.Chat.AiRealtimeVoiceResponseStatus? ResponseStatus,
        string? ErrorCode);

    public sealed record VoiceTicketResponse(string Ticket, int ExpiresInSeconds);
}