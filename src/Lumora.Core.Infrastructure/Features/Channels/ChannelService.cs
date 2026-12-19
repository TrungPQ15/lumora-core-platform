using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Channels;
using Lumora.Core.Application.Features.Notifications.Services;
using Lumora.Core.Application.Features.Ontology.Integrations;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Infrastructure.Features.Channels;

/// <summary>
/// Messaging channels (2026-12-07): connecting a Telegram bot or a Facebook Page to an agent, the apps' webhooks, the
/// agent's replies (background work announced by the saved conversation, no polling) and the customer inbox where a
/// person takes a conversation over. Tokens are protected at rest and never returned; webhooks are authenticated
/// (Telegram's secret token, Messenger's app signature) and answered at once, the reply runs afterwards.
/// </summary>
public sealed partial class ChannelService(
    CoreDbContext db,
    IChannelPlatformClient platform,
    IOntologySecretProtector secrets,
    IOptions<ChannelOptions> options,
    IChannelAgentResponder responder,
    ISupportDirectory directory,
    IAuditLogWriter audit,
    TimeProvider time,
    ILogger<ChannelService> logger,
    IChannelFileStore? files = null)
    : IAgentChannelService, IChannelWebhookService, IChannelInboxService, IChannelReplyWorker, IChannelConnectLinkService
{
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan MessengerWindow = TimeSpan.FromHours(24);
    public const int MaxStaffTextLength = 2_000;
    public const string NotificationKind = "customerHandoff";
    /// <summary>Stored as the notification's title for clients that do not word it themselves.</summary>
    public const string NotificationFallbackTitle = "A customer needs a person";

    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private ChannelOptions Settings => options.Value;

    // ---------------- Setup and connections ----------------

    public Task<Result<ChannelSetupResponse>> GetSetupAsync(CancellationToken cancellationToken)
    {
        var baseUrl = PublicBaseUrl();
        var webUrl = PublicWebBaseUrl();
        return Task.FromResult(Result<ChannelSetupResponse>.Success(new(
            baseUrl is not null,
            baseUrl is not null && Settings.MessengerConfigured,
            baseUrl is null ? null : $"{baseUrl}/{ChannelWebhookRoutes.Messenger}",
            baseUrl,
            ConnectLinksAvailable(),
            webUrl is null ? null : RedirectUri(webUrl))));
    }

    public async Task<Result<IReadOnlyList<AgentChannelResponse>>> ListAsync(Guid tenantId, Guid agentId,
        CancellationToken cancellationToken)
    {
        if (!await AgentExistsAsync(tenantId, agentId, cancellationToken))
            return Result<IReadOnlyList<AgentChannelResponse>>.Failure(ChannelErrors.AgentNotFound);
        var channels = await db.Set<AgentChannelEntity>().AsNoTracking()
            .Where(channel => channel.TenantId == tenantId && channel.AgentId == agentId)
            .OrderBy(channel => channel.CreatedAt)
            .ToListAsync(cancellationToken);
        var owners = await NamesAsync(channels.Select(channel => channel.OwnerUserId), cancellationToken);
        return Result<IReadOnlyList<AgentChannelResponse>>.Success(
            channels.Select(channel => Response(channel, owners.GetValueOrDefault(channel.OwnerUserId))).ToArray());
    }

    public async Task<Result<AgentChannelResponse>> ConnectAsync(Guid tenantId, Guid userId, Guid agentId,
        ConnectAgentChannelRequest request, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<ChannelKind>(request.Kind, ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
            return Result<AgentChannelResponse>.Failure(ChannelErrors.InvalidKind);
        var token = request.Token?.Trim() ?? string.Empty;
        if (token.Length == 0 || token.Length > 1000) return Result<AgentChannelResponse>.Failure(ChannelErrors.TokenRequired);
        var pageId = request.PageId?.Trim();
        if (kind == ChannelKind.Messenger && string.IsNullOrEmpty(pageId))
            return Result<AgentChannelResponse>.Failure(ChannelErrors.PageRequired);
        var baseUrl = PublicBaseUrl();
        if (baseUrl is null || (kind == ChannelKind.Messenger && !Settings.MessengerConfigured))
            return Result<AgentChannelResponse>.Failure(ChannelErrors.NotConfigured);
        if (!await AgentExistsAsync(tenantId, agentId, cancellationToken))
            return Result<AgentChannelResponse>.Failure(ChannelErrors.AgentNotFound);
        if (await DepartmentErrorAsync(tenantId, request.HandoffDepartmentId, cancellationToken) is { } departmentError)
            return Result<AgentChannelResponse>.Failure(departmentError);

        var account = await platform.IdentifyAsync(kind, token, pageId, cancellationToken);
        if (account is null) return Result<AgentChannelResponse>.Failure(ChannelErrors.TokenRejected);

        AgentChannelEntity channel;
        if (kind == ChannelKind.Messenger)
        {
            // One Page per agent, shared with connect links: the same Page again replaces its token.
            var attached = await AttachMessengerPageAsync(new(tenantId, agentId, userId, account.ExternalId, account.Name, token,
                request.HandoffDepartmentId, null), cancellationToken);
            if (!attached.IsSuccess) return Result<AgentChannelResponse>.Failure(attached.Error!);
            channel = attached.Value!.Channel;
        }
        else
        {
            if (await db.Set<AgentChannelEntity>().AnyAsync(item => item.Kind == kind && item.ExternalId == account.ExternalId,
                    cancellationToken))
                return Result<AgentChannelResponse>.Failure(ChannelErrors.AlreadyConnected);
            channel = NewChannel(tenantId, agentId, userId, kind, account, token, request.HandoffDepartmentId);
            var webhook = $"{baseUrl}/{ChannelWebhookRoutes.Telegram}/{channel.Id}";
            if (await platform.RegisterAsync(kind, token, channel.ExternalId, webhook, channel.WebhookSecret, cancellationToken) is { } error)
            {
                logger.LogWarning("Channel webhook registration failed. Kind={Kind}, Error={Error}", kind, error);
                return Result<AgentChannelResponse>.Failure(ChannelErrors.WebhookFailed);
            }
            db.Add(channel);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Connected at the same moment elsewhere: the unique index keeps one.
                db.Entry(channel).State = EntityState.Detached;
                return Result<AgentChannelResponse>.Failure(ChannelErrors.AlreadyConnected);
            }
        }
        var owner = await NamesAsync([channel.OwnerUserId], cancellationToken);
        return Result<AgentChannelResponse>.Success(Response(channel, owner.GetValueOrDefault(channel.OwnerUserId)));
    }

    private AgentChannelEntity NewChannel(Guid tenantId, Guid agentId, Guid ownerUserId, ChannelKind kind, ChannelAccount account,
        string token, Guid? handoffDepartmentId)
    {
        var now = Now;
        return new AgentChannelEntity
        {
            TenantId = tenantId,
            AgentId = agentId,
            Kind = kind,
            Name = Clip(account.Name, AgentChannelEntity.MaxNameLength)!,
            ExternalId = account.ExternalId,
            ProtectedToken = secrets.Protect(token),
            WebhookSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
            OwnerUserId = ownerUserId,
            HandoffDepartmentId = handoffDepartmentId,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public async Task<Result<AgentChannelResponse>> UpdateAsync(Guid tenantId, Guid agentId, Guid channelId,
        UpdateAgentChannelRequest request, CancellationToken cancellationToken)
    {
        var channel = await db.Set<AgentChannelEntity>().AsTracking()
            .FirstOrDefaultAsync(item => item.Id == channelId && item.TenantId == tenantId && item.AgentId == agentId, cancellationToken);
        if (channel is null) return Result<AgentChannelResponse>.Failure(ChannelErrors.NotFound);
        if (!request.ClearHandoffDepartment &&
            await DepartmentErrorAsync(tenantId, request.HandoffDepartmentId, cancellationToken) is { } departmentError)
            return Result<AgentChannelResponse>.Failure(departmentError);
        if (request.IsEnabled is bool enabled) channel.IsEnabled = enabled;
        if (request.ClearHandoffDepartment) channel.HandoffDepartmentId = null;
        else if (request.HandoffDepartmentId is Guid departmentId) channel.HandoffDepartmentId = departmentId;
        channel.UpdatedAt = Now;
        await db.SaveChangesAsync(cancellationToken);
        var owner = await NamesAsync([channel.OwnerUserId], cancellationToken);
        return Result<AgentChannelResponse>.Success(Response(channel, owner.GetValueOrDefault(channel.OwnerUserId)));
    }

    public async Task<Result> DeleteAsync(Guid tenantId, Guid agentId, Guid channelId, CancellationToken cancellationToken)
    {
        var channel = await db.Set<AgentChannelEntity>().AsTracking()
            .FirstOrDefaultAsync(item => item.Id == channelId && item.TenantId == tenantId && item.AgentId == agentId, cancellationToken);
        if (channel is null) return Result.Failure(ChannelErrors.NotFound);
        if (secrets.Unprotect(channel.ProtectedToken) is { } token)
            await platform.UnregisterAsync(channel.Kind, token, channel.ExternalId, cancellationToken);
        var kept = await ChannelFilesAsync(tenantId, channel.Id, cancellationToken);
        // Its conversations, messages and attachments go with it (cascade); then the files nothing else uses.
        db.Remove(channel);
        await db.SaveChangesAsync(cancellationToken);
        await ReleaseAsync(kept, CancellationToken.None);
        return Result.Success();
    }

    // ---------------- Webhooks ----------------

    public async Task<bool> HandleTelegramAsync(Guid channelId, string? secret, string body, CancellationToken cancellationToken)
    {
        var channel = await db.Set<AgentChannelEntity>().AsTracking()
            .FirstOrDefaultAsync(item => item.Id == channelId && item.Kind == ChannelKind.Telegram, cancellationToken);
        if (channel is null || secret is null ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(channel.WebhookSecret)))
            return false;
        if (!channel.IsEnabled) return true;
        TelegramMessage? message;
        try
        {
            message = ParseTelegram(body);
        }
        catch (JsonException)
        {
            return true; // Authenticated but not understood: acknowledged so Telegram does not resend it.
        }
        if (message is not null)
            await StoreInboundAsync(channel, message.ChatId, message.Name, message.MessageId, message.Text, message.Kind,
                message.Files, cancellationToken);
        return true;
    }

    public string? VerifyMessenger(string? mode, string? verifyToken, string? challenge) =>
        mode == "subscribe" && Settings.MessengerConfigured && verifyToken is not null && challenge is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(verifyToken), Encoding.UTF8.GetBytes(Settings.MessengerVerifyToken!))
            ? challenge
            : null;

    public async Task<bool> HandleMessengerAsync(string? signature, byte[] body, CancellationToken cancellationToken)
    {
        if (!Settings.MessengerConfigured || !ValidMessengerSignature(signature, body, Settings.MessengerAppSecret!)) return false;
        IReadOnlyList<MessengerMessage> messages;
        try
        {
            messages = ParseMessenger(body);
        }
        catch (JsonException)
        {
            return true;
        }
        foreach (var group in messages.GroupBy(message => message.PageId))
        {
            var channel = await db.Set<AgentChannelEntity>().AsTracking()
                .FirstOrDefaultAsync(item => item.Kind == ChannelKind.Messenger && item.ExternalId == group.Key, cancellationToken);
            if (channel is null || !channel.IsEnabled) continue;
            foreach (var message in group)
            {
                if (message.FromPage)
                    await StorePageReplyAsync(channel, message.CustomerId, message.MessageId, message.Text, message.Kind,
                        message.Files, cancellationToken);
                else
                    await StoreInboundAsync(channel, message.CustomerId, null, message.MessageId, message.Text, message.Kind,
                        message.Files, cancellationToken);
            }
        }
        return true;
    }

    public static bool ValidMessengerSignature(string? header, byte[] body, string appSecret)
    {
        if (header is null || !header.StartsWith("sha256=", StringComparison.Ordinal)) return false;
        byte[] given;
        try { given = Convert.FromHexString(header["sha256=".Length..]); }
        catch (FormatException) { return false; }
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body);
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }

    internal sealed record TelegramMessage(string ChatId, string? Name, string MessageId, string Text, ChannelMessageKind Kind,
        IReadOnlyList<ChannelInboundFile>? Files = null);
    /// <summary>
    /// A customer's message, or (<paramref name="FromPage"/>) one a person sent from the Page itself, for example in
    /// Meta Business Suite. <paramref name="CustomerId"/> is the customer in both cases.
    /// </summary>
    internal sealed record MessengerMessage(string PageId, string CustomerId, string MessageId, string Text, ChannelMessageKind Kind,
        bool FromPage = false, IReadOnlyList<ChannelInboundFile>? Files = null);

    /// <summary>Put on every message Lumora sends through a Page; Meta returns it in the echo, so Lumora skips its own.</summary>
    public const string SentByLumora = "lumora";

    // Private chats only (a bot added to a group stays silent); text, or a photo or file with its caption (2026-12-19).
    internal static TelegramMessage? ParseTelegram(string body)
    {
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("message", out var message)) return null;
        if (!message.TryGetProperty("chat", out var chat) || chat.GetProperty("type").GetString() != "private") return null;
        var chatId = chat.GetProperty("id").ToString();
        var messageId = message.GetProperty("message_id").ToString();
        // Anything but plain text (photo, sticker, voice, file) is an attachment; its caption, if any, is the text.
        var isText = message.TryGetProperty("text", out var textValue);
        var text = isText ? textValue.GetString()
            : message.TryGetProperty("caption", out var caption) ? caption.GetString() : null;
        string? name = null;
        if (message.TryGetProperty("from", out var from))
        {
            var first = from.TryGetProperty("first_name", out var firstName) ? firstName.GetString() : null;
            var last = from.TryGetProperty("last_name", out var lastName) ? lastName.GetString() : null;
            name = $"{first} {last}".Trim();
            if (name.Length == 0) name = from.TryGetProperty("username", out var username) ? username.GetString() : null;
        }
        return new(chatId, name, messageId, text ?? string.Empty, isText ? ChannelMessageKind.Text : ChannelMessageKind.Attachment,
            isText ? null : TelegramFiles(message));
    }

    // Messages and button taps sent to a Page, and echoes of what people sent from the Page outside Lumora (2026-12-07).
    // Lumora's own messages carry SentByLumora as metadata and are skipped.
    internal static IReadOnlyList<MessengerMessage> ParseMessenger(byte[] body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (!root.TryGetProperty("object", out var kind) || kind.GetString() != "page" ||
            !root.TryGetProperty("entry", out var entries)) return [];
        var result = new List<MessengerMessage>();
        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("id", out var pageIdValue) || !entry.TryGetProperty("messaging", out var events)) continue;
            var pageId = pageIdValue.GetString() ?? pageIdValue.ToString();
            foreach (var item in events.EnumerateArray())
            {
                var sender = item.GetProperty("sender").GetProperty("id").GetString();
                if (sender is null) continue;
                if (item.TryGetProperty("message", out var message) &&
                    message.TryGetProperty("is_echo", out var echo) && echo.ValueKind == JsonValueKind.True)
                {
                    var metadata = message.TryGetProperty("metadata", out var metadataValue) ? metadataValue.GetString() : null;
                    var recipient = item.TryGetProperty("recipient", out var recipientValue) &&
                        recipientValue.TryGetProperty("id", out var recipientId) ? recipientId.GetString() : null;
                    var echoId = message.TryGetProperty("mid", out var echoMid) ? echoMid.GetString() : null;
                    var echoText = message.TryGetProperty("text", out var echoTextValue) ? echoTextValue.GetString() : null;
                    if (metadata != SentByLumora && recipient is not null && recipient != pageId && echoId is not null)
                        result.Add(new(pageId, recipient, echoId, echoText ?? string.Empty, KindOf(message), true,
                            MessengerFiles(message)));
                    continue;
                }
                if (sender == pageId) continue;
                if (item.TryGetProperty("message", out message))
                {
                    var id = message.TryGetProperty("mid", out var mid) ? mid.GetString() : null;
                    var text = message.TryGetProperty("text", out var textValue) ? textValue.GetString() : null;
                    if (id is not null)
                        result.Add(new(pageId, sender, id, text ?? string.Empty, KindOf(message), Files: MessengerFiles(message)));
                }
                else if (item.TryGetProperty("postback", out var postback))
                {
                    var id = postback.TryGetProperty("mid", out var mid) ? mid.GetString()
                        : $"postback:{item.GetProperty("timestamp").ToString()}";
                    var title = postback.TryGetProperty("title", out var titleValue) ? titleValue.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(title)) result.Add(new(pageId, sender, id!, title, ChannelMessageKind.Text));
                }
            }
        }
        return result;
    }

    // A person answered from the Page itself (Meta Business Suite): it joins the history as a staff message and the
    // conversation goes to "with a person", so the agent stops answering over them.
    // A Messenger message with attachments (photo, sticker, file) and no text is an attachment.
    private static ChannelMessageKind KindOf(JsonElement message) =>
        message.TryGetProperty("attachments", out _) && !message.TryGetProperty("text", out _)
            ? ChannelMessageKind.Attachment
            : ChannelMessageKind.Text;

    private async Task StorePageReplyAsync(AgentChannelEntity channel, string customerId, string externalMessageId, string text,
        ChannelMessageKind kind, IReadOnlyList<ChannelInboundFile>? inbound, CancellationToken cancellationToken)
    {
        var now = Now;
        channel.LastEventAt = now;
        var conversation = await db.Set<ChannelConversationEntity>().AsTracking()
            .FirstOrDefaultAsync(item => item.ChannelId == channel.Id && item.ExternalUserId == customerId, cancellationToken);
        if (conversation is null || await db.Set<ChannelMessageEntity>().AnyAsync(message =>
                message.ConversationId == conversation.Id && message.ExternalMessageId == externalMessageId, cancellationToken))
        {
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        if (conversation.Status != ChannelConversationStatus.Human)
        {
            conversation.Status = ChannelConversationStatus.Human;
            conversation.HandoffReason = ChannelHandoffReasons.PageReply;
            conversation.HandoffAt = now;
            db.Add(new ChannelMessageEntity
            {
                TenantId = conversation.TenantId,
                ConversationId = conversation.Id,
                Author = ChannelMessageAuthor.System,
                Kind = ChannelMessageKind.Note,
                Text = ChannelHandoffReasons.PageReply,
                Delivery = ChannelDeliveryStatus.Received,
                CreatedAt = now
            });
        }
        conversation.NeedsReply = false;
        conversation.ReplyRequestedAt = null;
        var received = await ReceiveFilesAsync(channel, inbound ?? [], cancellationToken);
        if (received.Count > 0) kind = ChannelMessageKind.Attachment;
        var clipped = Clip(text, ChannelMessageEntity.MaxTextLength)!;
        var message = new ChannelMessageEntity
        {
            TenantId = conversation.TenantId,
            ConversationId = conversation.Id,
            Author = ChannelMessageAuthor.Staff,
            Kind = kind,
            Text = clipped,
            ExternalMessageId = Clip(externalMessageId, 100),
            Delivery = ChannelDeliveryStatus.Sent,
            CreatedAt = now.AddTicks(1)
        };
        db.Add(message);
        AddAttachments(message, received.Select(item => item.Attachment));
        conversation.LastMessagePreview = Clip(clipped, ChannelConversationEntity.MaxPreviewLength)!;
        conversation.LastMessageKind = kind;
        conversation.LastMessageAt = now;
        conversation.UpdatedAt = now;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await DiscardReceivedAsync(received);
            throw;
        }
    }

    private async Task StoreInboundAsync(AgentChannelEntity channel, string externalUserId, string? displayName, string externalMessageId,
        string text, ChannelMessageKind kind, IReadOnlyList<ChannelInboundFile>? inbound, CancellationToken cancellationToken)
    {
        var now = Now;
        channel.LastEventAt = now;
        var conversation = await db.Set<ChannelConversationEntity>().AsTracking()
            .FirstOrDefaultAsync(item => item.ChannelId == channel.Id && item.ExternalUserId == externalUserId, cancellationToken);
        if (conversation is not null && await db.Set<ChannelMessageEntity>().AnyAsync(message =>
                message.ConversationId == conversation.Id && message.ExternalMessageId == externalMessageId, cancellationToken))
        {
            await db.SaveChangesAsync(cancellationToken);
            return; // delivered twice
        }
        var opened = conversation is null;
        conversation ??= new ChannelConversationEntity
        {
            TenantId = channel.TenantId,
            ChannelId = channel.Id,
            AgentId = channel.AgentId,
            ExternalUserId = externalUserId,
            CreatedAt = now
        };
        if (opened) db.Add(conversation);
        if (displayName is { Length: > 0 }) conversation.DisplayName = Clip(displayName, ChannelConversationEntity.MaxDisplayNameLength);
        var received = await ReceiveFilesAsync(channel, inbound ?? [], cancellationToken);
        if (received.Count > 0) kind = ChannelMessageKind.Attachment;
        var clipped = Clip(text, ChannelMessageEntity.MaxTextLength)!;
        conversation.LastMessagePreview = Clip(clipped, ChannelConversationEntity.MaxPreviewLength)!;
        conversation.LastMessageKind = kind;
        conversation.LastMessageAt = now;
        conversation.LastInboundAt = now;
        conversation.UpdatedAt = now;
        var notify = false;
        switch (conversation.Status)
        {
            case ChannelConversationStatus.Closed:
                conversation.Status = ChannelConversationStatus.Agent;
                conversation.AssigneeUserId = null;
                conversation.HandoffReason = null;
                conversation.NeedsReply = false;
                conversation.ReplyRequestedAt = now;
                conversation.ReplyAttempts = 0;
                break;
            case ChannelConversationStatus.Agent:
                conversation.ReplyRequestedAt = now;
                conversation.ReplyAttempts = 0;
                break;
            default:
                notify = !conversation.NeedsReply;
                conversation.NeedsReply = true;
                break;
        }
        var message = new ChannelMessageEntity
        {
            TenantId = channel.TenantId,
            ConversationId = conversation.Id,
            Author = ChannelMessageAuthor.Customer,
            Kind = kind,
            Text = clipped,
            ExternalMessageId = Clip(externalMessageId, 100),
            Delivery = ChannelDeliveryStatus.Received,
            CreatedAt = now
        };
        db.Add(message);
        AddAttachments(message, received.Select(item => item.Attachment));
        if (notify) await NotifyAsync(channel, conversation, cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            // The files stored for a message that was not saved are removed; the app delivers the message again.
            await DiscardReceivedAsync(received);
            // Two webhooks opened the same conversation at once: the other one stored it; this message is retried by the app.
            if (opened && exception is DbUpdateException)
                logger.LogInformation("Channel conversation created concurrently. ChannelId={ChannelId}", channel.Id);
            throw;
        }
    }

    // ---------------- The agent's replies (background work) ----------------

    public async Task<bool> RunNextAsync(string owner, CancellationToken cancellationToken)
    {
        var now = Now;
        var candidate = await db.Set<ChannelConversationEntity>().AsNoTracking()
            .Where(item => item.ReplyRequestedAt != null && item.Status == ChannelConversationStatus.Agent &&
                (item.LeaseExpiresAt == null || item.LeaseExpiresAt < now))
            .OrderBy(item => item.ReplyRequestedAt)
            .Select(item => new { item.Id, item.LeaseExpiresAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (candidate is null) return false;
        if (db.Database.IsRelational())
        {
            var claimed = await db.Set<ChannelConversationEntity>()
                .Where(item => item.Id == candidate.Id && item.LeaseExpiresAt == candidate.LeaseExpiresAt)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(item => item.LeaseOwner, owner)
                    .SetProperty(item => item.LeaseExpiresAt, now + Lease), cancellationToken);
            if (claimed == 0) return true;
        }
        var conversation = await db.Set<ChannelConversationEntity>().AsTracking()
            .Include(item => item.Channel)
            .SingleAsync(item => item.Id == candidate.Id, cancellationToken);
        if (db.Database.IsRelational()) await db.Entry(conversation).ReloadAsync(cancellationToken);
        else (conversation.LeaseOwner, conversation.LeaseExpiresAt) = (owner, now + Lease);
        var requested = conversation.ReplyRequestedAt;
        try
        {
            var answered = false;
            try
            {
                await ReplyAsync(conversation, cancellationToken);
                answered = true;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Channel reply failed. ConversationId={ConversationId}", conversation.Id);
                conversation.ReplyAttempts++;
                if (conversation.ReplyAttempts >= Math.Max(1, Settings.MaxReplyAttempts))
                {
                    await HandOffAsync(conversation, ChannelHandoffReasons.Retries, cancellationToken);
                    answered = true;
                }
            }
            // Cleared while the lease is still held (2026-12-19). The save that releases the lease announces the
            // conversation again; clearing after it let another run take the same request and answer twice. The
            // announcement stays: it is how a message that arrived during this reply gets its own.
            if (answered) await ClearRequestAsync(conversation, requested);
        }
        finally
        {
            conversation.LeaseOwner = null;
            conversation.LeaseExpiresAt = null;
            await db.SaveChangesAsync(CancellationToken.None);
        }
        return true;
    }

    // A customer message that arrived during the reply set a newer request: that one stays for the next run.
    private async Task ClearRequestAsync(ChannelConversationEntity conversation, DateTime? requested)
    {
        if (db.Database.IsRelational())
            await db.Set<ChannelConversationEntity>()
                .Where(item => item.Id == conversation.Id && item.ReplyRequestedAt == requested)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.ReplyRequestedAt, (DateTime?)null), CancellationToken.None);
        else if (conversation.ReplyRequestedAt == requested)
        {
            conversation.ReplyRequestedAt = null;
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    private async Task ReplyAsync(ChannelConversationEntity conversation, CancellationToken cancellationToken)
    {
        var channel = conversation.Channel;
        var history = await db.Set<ChannelMessageEntity>().AsNoTracking()
            .Where(message => message.ConversationId == conversation.Id)
            .OrderByDescending(message => message.CreatedAt).Take(Math.Max(1, Settings.TranscriptMessages))
            .ToListAsync(cancellationToken);
        history.Reverse();
        if (!channel.IsEnabled) return;
        var agent = await db.Agent.AsNoTracking().AsSplitQuery()
            .Include(item => item.DeploymentModels).ThenInclude(model => model.AiModelDeployment)
            .Include(item => item.OntologyFunctions)
            .FirstOrDefaultAsync(item => item.Id == conversation.AgentId && item.TenantId == conversation.TenantId, cancellationToken);
        if (agent is null || agent.ArchivedAt is not null || agent.DeletionStartedAt is not null)
        {
            await HandOffAsync(conversation, ChannelHandoffReasons.AgentUnavailable, cancellationToken);
            return;
        }
        var (transcript, attachments, staged) = await AgentFilesAsync(agent, conversation, history, cancellationToken);
        var reply = await responder.ReplyAsync(agent, new ChannelReplyContext(conversation.TenantId, channel.OwnerUserId, conversation.Id,
            channel.Kind, transcript, attachments, staged), cancellationToken);
        var written = await GeneratedFilesAsync(conversation, reply, cancellationToken);
        if (reply.Text is { Length: > 0 } || written.Count > 0)
        {
            // The words first, then the files the agent's code wrote.
            var sent = reply.Text is { Length: > 0 } text
                ? await SendAsync(channel, conversation.ExternalUserId, text, cancellationToken)
                : new ChannelSendResult(true);
            if (sent.Sent && written.Count > 0)
                sent = await SendFilesAsync(channel, conversation.ExternalUserId, written.Select(item => item.File), cancellationToken);
            AddMessage(conversation, ChannelMessageAuthor.Agent, null, reply.Text ?? string.Empty, sent,
                written.Select(item => item.Attachment).ToArray());
        }
        if (reply.Handoff) await HandOffAsync(conversation, reply.HandoffReason ?? ChannelHandoffReasons.AgentAsked, cancellationToken);
    }


    private async Task HandOffAsync(ChannelConversationEntity conversation, string reason, CancellationToken cancellationToken)
    {
        var now = Now;
        conversation.Status = ChannelConversationStatus.Human;
        conversation.HandoffReason = Clip(reason, ChannelConversationEntity.MaxReasonLength);
        conversation.HandoffAt = now;
        var notify = !conversation.NeedsReply;
        conversation.NeedsReply = true;
        conversation.UpdatedAt = now;
        db.Add(new ChannelMessageEntity
        {
            TenantId = conversation.TenantId,
            ConversationId = conversation.Id,
            Author = ChannelMessageAuthor.System,
            Kind = ChannelMessageKind.Note,
            Text = Clip(reason, ChannelMessageEntity.MaxTextLength)!,
            Delivery = ChannelDeliveryStatus.Received,
            CreatedAt = now
        });
        if (notify) await NotifyAsync(conversation.Channel, conversation, cancellationToken);
    }

    // The bell for whoever handles the channel's customers: its department's inbox users, or every inbox user.
    private async Task NotifyAsync(AgentChannelEntity channel, ChannelConversationEntity conversation, CancellationToken cancellationToken)
    {
        IReadOnlyList<SupportPerson> handlers;
        try
        {
            handlers = await directory.ListWithPermissionAsync(conversation.TenantId, Permissions.Inbox.Use, cancellationToken);
            if (conversation.AssigneeUserId is Guid assignee && handlers.FirstOrDefault(person => person.UserId == assignee) is { } owner)
                handlers = [owner];
            else if (channel.HandoffDepartmentId is Guid departmentId)
            {
                var members = (await directory.ListDepartmentMembersAsync(conversation.TenantId, departmentId, cancellationToken))
                    .Select(member => member.UserId).ToHashSet();
                var inDepartment = handlers.Where(person => members.Contains(person.UserId)).ToList();
                if (inDepartment.Count > 0) handlers = inDepartment;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Channel handoff recipients could not be read. ConversationId={ConversationId}", conversation.Id);
            return;
        }
        foreach (var person in handlers.Take(50))
            db.Add(new NotificationEntity
            {
                UserId = person.UserId,
                TenantId = conversation.TenantId,
                Type = NotificationType.Support,
                // The web app words the title from the values; the body is the customer's own words.
                Title = NotificationFallbackTitle,
                Body = Clip(conversation.LastMessagePreview, 1000)!,
                Metadata = NotificationMetadata.Create($"/inbox?conversation={conversation.Id}", new Dictionary<string, string>
                {
                    ["kind"] = NotificationKind,
                    ["customer"] = Clip(conversation.DisplayName, 100) ?? string.Empty,
                    ["customerRef"] = CustomerRef(conversation.ExternalUserId),
                    ["app"] = channel.Kind.ToString(),
                    ["channel"] = Clip(channel.Name, 100)!
                }),
                CreatedAt = Now
            });
    }

    private async Task<ChannelSendResult> SendAsync(AgentChannelEntity channel, string recipient, string text,
        CancellationToken cancellationToken)
    {
        var token = secrets.Unprotect(channel.ProtectedToken);
        if (token is null) return new(false, "TokenUnreadable");
        var result = await platform.SendTextAsync(channel.Kind, token, channel.ExternalId, recipient, text, cancellationToken);
        channel.LastError = result.Sent ? null : Clip(result.Error, 500);
        return result;
    }

    private void AddMessage(ChannelConversationEntity conversation, ChannelMessageAuthor author, Guid? staffUserId, string text,
        ChannelSendResult sent, IReadOnlyCollection<ChannelAttachmentEntity>? attachments = null)
    {
        var now = Now;
        var clipped = Clip(text, ChannelMessageEntity.MaxTextLength)!;
        var kind = attachments is { Count: > 0 } ? ChannelMessageKind.Attachment : ChannelMessageKind.Text;
        var message = new ChannelMessageEntity
        {
            TenantId = conversation.TenantId,
            ConversationId = conversation.Id,
            Author = author,
            Kind = kind,
            StaffUserId = staffUserId,
            Text = clipped,
            Delivery = sent.Sent ? ChannelDeliveryStatus.Sent : ChannelDeliveryStatus.Failed,
            Error = sent.Sent ? null : Clip(sent.Error, 500),
            CreatedAt = now
        };
        db.Add(message);
        AddAttachments(message, attachments ?? []);
        conversation.LastMessagePreview = Clip(clipped, ChannelConversationEntity.MaxPreviewLength)!;
        conversation.LastMessageKind = kind;
        conversation.LastMessageAt = now;
        conversation.UpdatedAt = now;
    }

    // ---------------- Inbox ----------------

    public async Task<Result<ChannelConversationPage>> ListAsync(Guid tenantId, ChannelInboxQuery query, CancellationToken cancellationToken)
    {
        var page = query.Page ?? 1;
        var size = query.PageSize ?? 20;
        if (page < 1 || size is < 1 or > 100 || query.Search is { Length: > 100 })
            return Result<ChannelConversationPage>.Failure(ChannelErrors.InvalidQuery);
        var all = db.Set<ChannelConversationEntity>().AsNoTracking().Where(item => item.TenantId == tenantId);
        var counts = await all.GroupBy(item => item.Status).Select(group => new { group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        int Count(ChannelConversationStatus status) => counts.SingleOrDefault(row => row.Key == status)?.Count ?? 0;
        var filtered = (query.Status ?? "needsPerson") switch
        {
            "needsPerson" => all.Where(item => item.Status == ChannelConversationStatus.Human),
            "agent" => all.Where(item => item.Status == ChannelConversationStatus.Agent),
            "closed" => all.Where(item => item.Status == ChannelConversationStatus.Closed),
            "all" => all,
            _ => null
        };
        if (filtered is null) return Result<ChannelConversationPage>.Failure(ChannelErrors.InvalidQuery);
        if (query.Search?.Trim() is { Length: > 0 } search)
        {
            var pattern = $"%{search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            filtered = db.Database.IsRelational()
                ? filtered.Where(item => EF.Functions.ILike(item.DisplayName ?? "", pattern) ||
                    EF.Functions.ILike(item.LastMessagePreview, pattern))
                : filtered.Where(item => (item.DisplayName ?? "").Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    item.LastMessagePreview.Contains(search, StringComparison.OrdinalIgnoreCase));
        }
        var total = await filtered.CountAsync(cancellationToken);
        var rows = await filtered
            .OrderByDescending(item => item.NeedsReply).ThenByDescending(item => item.LastMessageAt)
            .Skip((page - 1) * size).Take(size)
            .ToListAsync(cancellationToken);
        var items = await ResponsesAsync(rows, cancellationToken);
        return Result<ChannelConversationPage>.Success(new(items, page, size, total,
            new(Count(ChannelConversationStatus.Human), Count(ChannelConversationStatus.Agent), Count(ChannelConversationStatus.Closed))));
    }

    public async Task<Result<ChannelConversationDetail>> GetAsync(Guid tenantId, Guid conversationId, CancellationToken cancellationToken)
    {
        var conversation = await db.Set<ChannelConversationEntity>().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == conversationId && item.TenantId == tenantId, cancellationToken);
        return conversation is null
            ? Result<ChannelConversationDetail>.Failure(ChannelErrors.ConversationNotFound)
            : Result<ChannelConversationDetail>.Success(await DetailAsync(conversation, cancellationToken));
    }

    public async Task<Result<ChannelConversationDetail>> ReplyAsync(Guid tenantId, Guid userId, Guid conversationId,
        ChannelReplyRequest request, CancellationToken cancellationToken)
    {
        var text = request.Text?.Trim() ?? string.Empty;
        var ids = request.AttachmentIds ?? [];
        if (ids.Count > ChannelAttachmentRules.MaxPerMessage) return Result<ChannelConversationDetail>.Failure(ChannelAttachmentErrors.TooMany);
        if (ids.Distinct().Count() != ids.Count) return Result<ChannelConversationDetail>.Failure(ChannelAttachmentErrors.Invalid);
        if (text.Length == 0 && ids.Count == 0) return Result<ChannelConversationDetail>.Failure(ChannelErrors.EmptyText);
        if (text.Length > MaxStaffTextLength) return Result<ChannelConversationDetail>.Failure(ChannelErrors.TextTooLong);
        var conversation = await TrackedAsync(tenantId, conversationId, cancellationToken);
        if (conversation is null) return Result<ChannelConversationDetail>.Failure(ChannelErrors.ConversationNotFound);
        if (!conversation.Channel.IsEnabled) return Result<ChannelConversationDetail>.Failure(ChannelErrors.NotFound);
        if (!CanReply(conversation)) return Result<ChannelConversationDetail>.Failure(ChannelErrors.ReplyWindowClosed);
        var outgoing = await ReplyFilesAsync(tenantId, userId, conversationId, ids, cancellationToken);
        if (outgoing is null) return Result<ChannelConversationDetail>.Failure(ChannelAttachmentErrors.NotFound);
        // The words first, then the files, as one message in the inbox.
        var sent = text.Length > 0
            ? await SendAsync(conversation.Channel, conversation.ExternalUserId, text, cancellationToken)
            : new ChannelSendResult(true);
        if (sent.Sent && outgoing.Count > 0)
            sent = await SendFilesAsync(conversation.Channel, conversation.ExternalUserId, outgoing.Select(item => item.File),
                cancellationToken);
        AddMessage(conversation, ChannelMessageAuthor.Staff, userId, text, sent, outgoing.Select(item => item.Attachment).ToArray());
        if (sent.Sent)
        {
            // Replying takes the conversation over: the agent stays silent until it is given back.
            conversation.Status = ChannelConversationStatus.Human;
            conversation.AssigneeUserId ??= userId;
            conversation.NeedsReply = false;
            conversation.ReplyRequestedAt = null;
        }
        await db.SaveChangesAsync(cancellationToken);
        if (!sent.Sent) return Result<ChannelConversationDetail>.Failure(ChannelErrors.SendFailed);
        return Result<ChannelConversationDetail>.Success(await DetailAsync(conversation, cancellationToken));
    }

    public Task<Result<ChannelConversationDetail>> TakeOverAsync(Guid tenantId, Guid userId, Guid conversationId,
        CancellationToken cancellationToken) =>
        ChangeAsync(tenantId, userId, conversationId, conversation =>
        {
            conversation.Status = ChannelConversationStatus.Human;
            conversation.AssigneeUserId = userId;
            conversation.ReplyRequestedAt = null;
            conversation.HandoffAt ??= Now;
        }, ChannelNoteCodes.TookOver, cancellationToken);

    public Task<Result<ChannelConversationDetail>> ReturnToAgentAsync(Guid tenantId, Guid userId, Guid conversationId,
        CancellationToken cancellationToken) =>
        ChangeAsync(tenantId, userId, conversationId, conversation =>
        {
            conversation.Status = ChannelConversationStatus.Agent;
            conversation.AssigneeUserId = null;
            conversation.HandoffReason = null;
            conversation.NeedsReply = false;
        }, ChannelNoteCodes.Returned, cancellationToken);

    public Task<Result<ChannelConversationDetail>> CloseAsync(Guid tenantId, Guid userId, Guid conversationId,
        CancellationToken cancellationToken) =>
        ChangeAsync(tenantId, userId, conversationId, conversation =>
        {
            conversation.Status = ChannelConversationStatus.Closed;
            conversation.NeedsReply = false;
            conversation.ReplyRequestedAt = null;
        }, ChannelNoteCodes.Closed, cancellationToken);

    private async Task<Result<ChannelConversationDetail>> ChangeAsync(Guid tenantId, Guid userId, Guid conversationId,
        Action<ChannelConversationEntity> change, string note, CancellationToken cancellationToken)
    {
        var conversation = await TrackedAsync(tenantId, conversationId, cancellationToken);
        if (conversation is null) return Result<ChannelConversationDetail>.Failure(ChannelErrors.ConversationNotFound);
        change(conversation);
        conversation.UpdatedAt = Now;
        db.Add(new ChannelMessageEntity
        {
            TenantId = tenantId,
            ConversationId = conversation.Id,
            Author = ChannelMessageAuthor.System,
            StaffUserId = userId,
            // A code the web app words with the staff member's name.
            Kind = ChannelMessageKind.Note,
            Text = note,
            Delivery = ChannelDeliveryStatus.Received,
            CreatedAt = Now
        });
        await db.SaveChangesAsync(cancellationToken);
        return Result<ChannelConversationDetail>.Success(await DetailAsync(conversation, cancellationToken));
    }

    private Task<ChannelConversationEntity?> TrackedAsync(Guid tenantId, Guid conversationId, CancellationToken cancellationToken) =>
        db.Set<ChannelConversationEntity>().AsTracking().Include(item => item.Channel)
            .FirstOrDefaultAsync(item => item.Id == conversationId && item.TenantId == tenantId, cancellationToken);

    private bool CanReply(ChannelConversationEntity conversation) =>
        conversation.Channel.Kind != ChannelKind.Messenger || Now - conversation.LastInboundAt <= MessengerWindow;

    private async Task<ChannelConversationDetail> DetailAsync(ChannelConversationEntity conversation, CancellationToken cancellationToken)
    {
        var messages = await db.Set<ChannelMessageEntity>().AsNoTracking()
            .Where(message => message.ConversationId == conversation.Id)
            .OrderByDescending(message => message.CreatedAt).Take(Math.Max(1, Settings.InboxHistoryMessages))
            .ToListAsync(cancellationToken);
        messages.Reverse();
        var staff = await NamesAsync(messages.Where(message => message.StaffUserId != null).Select(message => message.StaffUserId!.Value),
            cancellationToken);
        var summary = (await ResponsesAsync([conversation], cancellationToken))[0];
        var messageIds = messages.Select(message => message.Id).ToArray();
        var attachments = (await db.Set<ChannelAttachmentEntity>().AsNoTracking()
                .Where(item => item.ConversationId == conversation.Id && item.MessageId != null && messageIds.Contains(item.MessageId.Value))
                .OrderBy(item => item.CreatedAt)
                .ToListAsync(cancellationToken))
            .ToLookup(item => item.MessageId!.Value);
        return new(summary, messages.Select(message => new ChannelMessageResponse(message.Id, message.Author.ToString(),
            message.Kind.ToString(), message.StaffUserId, message.StaffUserId is Guid id ? staff.GetValueOrDefault(id) : null, message.Text,
            message.Delivery.ToString(), message.Error, message.CreatedAt,
            attachments[message.Id].Select(ChannelAttachmentRules.Response).ToArray() is { Length: > 0 } kept ? kept : null)).ToArray());
    }

    private async Task<IReadOnlyList<ChannelConversationResponse>> ResponsesAsync(IReadOnlyList<ChannelConversationEntity> rows,
        CancellationToken cancellationToken)
    {
        var channelIds = rows.Select(row => row.ChannelId).Distinct().ToArray();
        var channels = await db.Set<AgentChannelEntity>().AsNoTracking()
            .Where(channel => channelIds.Contains(channel.Id))
            .Select(channel => new { channel.Id, channel.Kind, channel.Name, channel.AgentId })
            .ToDictionaryAsync(channel => channel.Id, cancellationToken);
        var agentIds = channels.Values.Select(channel => channel.AgentId).Distinct().ToArray();
        var agents = await db.Agent.AsNoTracking().IgnoreQueryFilters().Where(agent => agentIds.Contains(agent.Id))
            .Select(agent => new { agent.Id, agent.Name }).ToDictionaryAsync(agent => agent.Id, agent => agent.Name, cancellationToken);
        var assignees = await NamesAsync(rows.Where(row => row.AssigneeUserId != null).Select(row => row.AssigneeUserId!.Value),
            cancellationToken);
        var now = Now;
        return rows.Select(row =>
        {
            var channel = channels.GetValueOrDefault(row.ChannelId);
            var kind = channel?.Kind ?? ChannelKind.Telegram;
            return new ChannelConversationResponse(row.Id, row.ChannelId, kind.ToString(), channel?.Name ?? string.Empty, row.AgentId,
                agents.GetValueOrDefault(row.AgentId) ?? string.Empty,
                row.DisplayName, CustomerRef(row.ExternalUserId), row.Status.ToString(), row.AssigneeUserId,
                row.AssigneeUserId is Guid assignee ? assignees.GetValueOrDefault(assignee) : null, row.HandoffReason,
                row.LastMessagePreview, row.LastMessageKind.ToString(), row.LastMessageAt, row.LastInboundAt, row.NeedsReply,
                kind != ChannelKind.Messenger || now - row.LastInboundAt <= MessengerWindow);
        }).ToArray();
    }

    // ---------------- Helpers ----------------

    /// <summary>The end of a customer's id on the app, so two customers without a name can be told apart.</summary>
    public static string CustomerRef(string externalUserId) =>
        externalUserId.Length > 4 ? externalUserId[^4..] : externalUserId;

    private string? PublicBaseUrl()
    {
        var value = Settings.PublicApiBaseUrl?.Trim().TrimEnd('/');
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? value : null;
    }

    private Task<bool> AgentExistsAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) =>
        db.Agent.AsNoTracking().AnyAsync(agent => agent.Id == agentId && agent.TenantId == tenantId &&
            agent.ArchivedAt == null && agent.DeletionStartedAt == null, cancellationToken);

    private async Task<AppError?> DepartmentErrorAsync(Guid tenantId, Guid? departmentId, CancellationToken cancellationToken) =>
        departmentId is Guid id && !await db.Set<DepartmentEntity>().AnyAsync(item => item.Id == id && item.TenantId == tenantId,
            cancellationToken)
            ? ChannelErrors.DepartmentNotFound
            : null;

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        var users = await db.User.AsNoTracking().IgnoreQueryFilters().Where(user => ids.Contains(user.Id))
            .Select(user => new { user.Id, user.FirstName, user.LastName, user.Email }).ToListAsync(cancellationToken);
        return users.ToDictionary(user => user.Id, user =>
            $"{user.FirstName} {user.LastName}".Trim() is { Length: > 0 } name ? name : user.Email);
    }

    private static AgentChannelResponse Response(AgentChannelEntity channel, string? ownerName) =>
        new(channel.Id, channel.AgentId, channel.Kind.ToString(), channel.Name, channel.ExternalId, channel.IsEnabled,
            channel.OwnerUserId, ownerName, channel.HandoffDepartmentId, channel.LastEventAt, channel.LastError, channel.CreatedAt);

    private static string? Clip(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];
}
