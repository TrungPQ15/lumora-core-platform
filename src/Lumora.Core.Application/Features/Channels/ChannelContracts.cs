using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Channels;

// ---- Messaging channels (2026-12-07): an agent answers customers on Telegram and Facebook Messenger. ----

/// <summary>A connected bot or Page. The token is never returned.</summary>
public sealed record AgentChannelResponse(
    Guid Id,
    Guid AgentId,
    string Kind,
    string Name,
    string ExternalId,
    bool IsEnabled,
    Guid OwnerUserId,
    string? OwnerName,
    Guid? HandoffDepartmentId,
    DateTime? LastEventAt,
    string? LastError,
    DateTime CreatedAt);

/// <summary>Telegram: the bot token from BotFather. Messenger: the Page id and its Page access token.</summary>
public sealed record ConnectAgentChannelRequest(string? Kind, string? Token, string? PageId, Guid? HandoffDepartmentId = null);

public sealed record UpdateAgentChannelRequest(bool? IsEnabled, Guid? HandoffDepartmentId, bool ClearHandoffDepartment = false);

/// <summary>
/// Which channels this server can connect, and the addresses Messenger's app settings need: the webhook, and the
/// redirect URI of "Facebook Login for Business" used by connect links (2026-12-10).
/// </summary>
public sealed record ChannelSetupResponse(bool TelegramAvailable, bool MessengerAvailable, string? MessengerWebhookUrl,
    string? PublicApiBaseUrl, bool MessengerConnectLinkAvailable, string? MessengerRedirectUri);

public sealed record ChannelConversationResponse(
    Guid Id,
    Guid ChannelId,
    string ChannelKind,
    string ChannelName,
    Guid AgentId,
    string AgentName,
    /// <summary>The customer's name from the app; null when it gave none (the web app shows the app and <c>CustomerRef</c>).</summary>
    string? DisplayName,
    /// <summary>The end of the customer's id on the app, to tell nameless customers apart.</summary>
    string CustomerRef,
    string Status,
    Guid? AssigneeUserId,
    string? AssigneeName,
    string? HandoffReason,
    string LastMessagePreview,
    string LastMessageKind,
    DateTime LastMessageAt,
    DateTime LastInboundAt,
    bool NeedsReply,
    /// <summary>False when Messenger's 24-hour window after the customer's last message has passed.</summary>
    bool CanReply);

public sealed record ChannelInboxCounts(int NeedsPerson, int Agent, int Closed);

public sealed record ChannelConversationPage(
    IReadOnlyList<ChannelConversationResponse> Items, int Page, int PageSize, int TotalCount, ChannelInboxCounts Counts);

public sealed record ChannelMessageResponse(
    Guid Id, string Author, string Kind, Guid? StaffUserId, string? StaffName, string Text, string Delivery, string? Error,
    DateTime CreatedAt, IReadOnlyList<ChannelAttachmentResponse>? Attachments = null);

public sealed record ChannelConversationDetail(ChannelConversationResponse Conversation, IReadOnlyList<ChannelMessageResponse> Messages);

/// <summary>Text, files uploaded for this conversation (<see cref="IChannelInboxService.CreateAttachmentAsync"/>), or both.</summary>
public sealed record ChannelReplyRequest(string? Text, IReadOnlyList<Guid>? AttachmentIds = null);

public sealed record ChannelInboxQuery
{
    /// <summary>needsPerson (default), agent, closed or all.</summary>
    public string? Status { get; init; }
    public string? Search { get; init; }
    public int? Page { get; init; }
    public int? PageSize { get; init; }
}

public static class ChannelErrors
{
    public static readonly AppError NotFound = new("CHANNEL_NOT_FOUND", "The channel was not found.", ErrorType.NotFound);
    public static readonly AppError ConversationNotFound = new("CHANNEL_CONVERSATION_NOT_FOUND", "The conversation was not found.",
        ErrorType.NotFound);
    public static readonly AppError AgentNotFound = new("CHANNEL_AGENT_NOT_FOUND", "The agent was not found.", ErrorType.NotFound);
    public static readonly AppError InvalidKind = new("CHANNEL_INVALID_KIND", "Choose Telegram or Messenger.", ErrorType.Validation);
    public static readonly AppError TokenRequired = new("CHANNEL_TOKEN_REQUIRED", "Enter the token.", ErrorType.Validation);
    public static readonly AppError PageRequired = new("CHANNEL_PAGE_REQUIRED", "Enter the Page id.", ErrorType.Validation);
    public static readonly AppError TokenRejected = new("CHANNEL_TOKEN_REJECTED",
        "The app did not accept this token. Check it and try again.", ErrorType.Validation);
    public static readonly AppError AlreadyConnected = new("CHANNEL_ALREADY_CONNECTED",
        "This bot or Page is already connected to an agent.", ErrorType.Conflict);
    public static readonly AppError NotConfigured = new("CHANNEL_NOT_CONFIGURED",
        "This channel is not set up on the server yet (public address or app settings).", ErrorType.Validation);
    public static readonly AppError WebhookFailed = new("CHANNEL_WEBHOOK_FAILED",
        "The app did not accept the webhook. Try again in a moment.", ErrorType.Failure);
    public static readonly AppError DepartmentNotFound = new("CHANNEL_DEPARTMENT_NOT_FOUND", "The department was not found.",
        ErrorType.Validation);
    public static readonly AppError EmptyText = new("CHANNEL_EMPTY_TEXT", "Write a message.", ErrorType.Validation);
    public static readonly AppError TextTooLong = new("CHANNEL_TEXT_TOO_LONG", "The message is too long.", ErrorType.Validation);
    public static readonly AppError ReplyWindowClosed = new("CHANNEL_REPLY_WINDOW_CLOSED",
        "Messenger allows replies only for 24 hours after the customer's last message.", ErrorType.Validation);
    public static readonly AppError SendFailed = new("CHANNEL_SEND_FAILED",
        "The message could not be delivered. Try again.", ErrorType.Failure);
    public static readonly AppError InvalidQuery = new("CHANNEL_INVALID_QUERY", "The filters are not valid.", ErrorType.Validation);

    // ---- Connect links (2026-12-10): a customer connects their own Facebook Page. ----

    /// <summary>The same answer for a link that never existed, was used, revoked or expired, or can no longer be used.</summary>
    public static readonly AppError LinkInvalid = new("CHANNEL_LINK_INVALID",
        "This link is no longer valid. Ask for a new one.", ErrorType.NotFound);
    public static readonly AppError LinkNotConfigured = new("CHANNEL_LINK_NOT_CONFIGURED",
        "Connecting with Facebook is not set up on the server yet.", ErrorType.Validation);
    public static readonly AppError ConnectExpired = new("CHANNEL_CONNECT_EXPIRED",
        "The Facebook sign-in has expired. Start again.", ErrorType.Validation);
    public static readonly AppError FacebookFailed = new("CHANNEL_FACEBOOK_FAILED",
        "Facebook did not answer as expected. Try again in a moment.", ErrorType.Failure);
    public static readonly AppError NoPages = new("CHANNEL_NO_PAGES",
        "This Facebook account manages no Page Lumora can use.", ErrorType.Validation);
    public static readonly AppError PageNotAllowed = new("CHANNEL_PAGE_NOT_ALLOWED",
        "This Page cannot be connected with the access you gave.", ErrorType.Validation);
    public static readonly AppError PageMismatch = new("CHANNEL_PAGE_MISMATCH",
        "This link reconnects another Page. Choose that Page.", ErrorType.Validation);
    public static readonly AppError AgentHasPage = new("CHANNEL_AGENT_HAS_PAGE",
        "This agent already has a Facebook Page. Remove it first.", ErrorType.Conflict);
}

/// <summary>The webhook routes, shared by the API's controllers and the addresses given to the apps.</summary>
public static class ChannelWebhookRoutes
{
    public const string Telegram = "api/channels/telegram";
    public const string Messenger = "api/channels/messenger";
}

/// <summary>Configuration section <c>Channels</c>.</summary>
public sealed class ChannelOptions
{
    public const string SectionName = "Channels";

    /// <summary>The API's public address for webhooks; Email:PublicApiBaseUrl when empty.</summary>
    public string? PublicApiBaseUrl { get; set; }
    public string TelegramApiBaseUrl { get; set; } = "https://api.telegram.org";
    public string GraphApiBaseUrl { get; set; } = "https://graph.facebook.com";
    /// <summary>v26.0 was the newest version on 2026-12-10; v21.0 stops working in January 2027.</summary>
    public string GraphApiVersion { get; set; } = "v26.0";
    /// <summary>The Meta app's secret, to check the X-Hub-Signature-256 of Messenger webhooks.</summary>
    public string? MessengerAppSecret { get; set; }
    /// <summary>The verify token typed into the Meta app's webhook settings.</summary>
    public string? MessengerVerifyToken { get; set; }

    // ---- How the agent answers (defaults chosen for short customer chats; tune per deployment). ----

    /// <summary>How many recent messages the agent reads before answering.</summary>
    public int TranscriptMessages { get; set; } = 20;
    /// <summary>The most characters of those messages the agent reads.</summary>
    public int TranscriptCharacters { get; set; } = 12_000;
    /// <summary>Longer answers are cut (Messenger accepts up to 2,000 characters a message).</summary>
    public int MaxReplyCharacters { get; set; } = 2_000;
    /// <summary>Failed tries before the conversation goes to a person.</summary>
    public int MaxReplyAttempts { get; set; } = 3;
    public int ReplyTimeoutSeconds { get; set; } = 120;
    /// <summary>Messages a person sees when opening a conversation in the inbox.</summary>
    public int InboxHistoryMessages { get; set; } = 200;
    /// <summary>
    /// The hosts (and their subdomains) Messenger's attachment addresses may point to; any other address in a webhook is
    /// not downloaded. Meta serves them from its CDN.
    /// </summary>
    public string MessengerFileHosts { get; set; } = "fbcdn.net,fbsbx.com";

    // ---- Connect links (2026-12-10): the customer signs in with Facebook and picks their Page. ----

    /// <summary>The Meta app's id (the same app as the webhook, whose secret is <see cref="MessengerAppSecret"/>).</summary>
    public string? MessengerAppId { get; set; }
    /// <summary>The "Facebook Login for Business" configuration; when empty, <see cref="MessengerLoginScopes"/> are asked.</summary>
    public string? MessengerLoginConfigId { get; set; }
    public string MessengerLoginScopes { get; set; } = "pages_show_list,pages_manage_metadata,pages_messaging";
    public string FacebookDialogBaseUrl { get; set; } = "https://www.facebook.com";
    /// <summary>The web app's public address, for the link and the sign-in redirect; Email:PublicWebBaseUrl when empty.</summary>
    public string? PublicWebBaseUrl { get; set; }
    public int ConnectLinkHours { get; set; } = 72;
    /// <summary>How long the Facebook sign-in and the Page choice stay valid.</summary>
    public int ConnectSignInMinutes { get; set; } = 15;
    /// <summary>The most Pages read from one Facebook account.</summary>
    public int ConnectMaxPages { get; set; } = 500;

    public bool MessengerConfigured =>
        !string.IsNullOrWhiteSpace(MessengerAppSecret) && !string.IsNullOrWhiteSpace(MessengerVerifyToken);

    public bool MessengerConnectLinkConfigured => MessengerConfigured && !string.IsNullOrWhiteSpace(MessengerAppId);
}

public interface IAgentChannelService
{
    Task<Result<ChannelSetupResponse>> GetSetupAsync(CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<AgentChannelResponse>>> ListAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);
    Task<Result<AgentChannelResponse>> ConnectAsync(Guid tenantId, Guid userId, Guid agentId, ConnectAgentChannelRequest request,
        CancellationToken cancellationToken);
    Task<Result<AgentChannelResponse>> UpdateAsync(Guid tenantId, Guid agentId, Guid channelId, UpdateAgentChannelRequest request,
        CancellationToken cancellationToken);
    Task<Result> DeleteAsync(Guid tenantId, Guid agentId, Guid channelId, CancellationToken cancellationToken);
}

public interface IChannelWebhookService
{
    /// <summary>A Telegram update for one bot; false when the secret does not match (the call is refused).</summary>
    Task<bool> HandleTelegramAsync(Guid channelId, string? secret, string body, CancellationToken cancellationToken);
    /// <summary>The verify request Meta sends when the webhook URL is saved: the challenge, or null to refuse.</summary>
    string? VerifyMessenger(string? mode, string? verifyToken, string? challenge);
    /// <summary>A Messenger event batch; false when the signature does not match.</summary>
    Task<bool> HandleMessengerAsync(string? signature, byte[] body, CancellationToken cancellationToken);
}

public interface IChannelInboxService
{
    Task<Result<ChannelConversationPage>> ListAsync(Guid tenantId, ChannelInboxQuery query, CancellationToken cancellationToken);
    Task<Result<ChannelConversationDetail>> GetAsync(Guid tenantId, Guid conversationId, CancellationToken cancellationToken);
    /// <summary>Sends a staff message; replying takes the conversation over from the agent.</summary>
    Task<Result<ChannelConversationDetail>> ReplyAsync(Guid tenantId, Guid userId, Guid conversationId, ChannelReplyRequest request,
        CancellationToken cancellationToken);
    Task<Result<ChannelConversationDetail>> TakeOverAsync(Guid tenantId, Guid userId, Guid conversationId, CancellationToken cancellationToken);
    /// <summary>Gives the conversation back to the agent, which answers the customer's next message.</summary>
    Task<Result<ChannelConversationDetail>> ReturnToAgentAsync(Guid tenantId, Guid userId, Guid conversationId,
        CancellationToken cancellationToken);
    Task<Result<ChannelConversationDetail>> CloseAsync(Guid tenantId, Guid userId, Guid conversationId, CancellationToken cancellationToken);

    // ---- A person's files (2026-12-19), uploaded like chat attachments: granted, uploaded by the browser, verified. ----

    Task<Result<ChatAttachmentUploadResponse>> CreateAttachmentAsync(Guid tenantId, Guid userId, Guid conversationId,
        CreateChannelAttachmentRequest request, CancellationToken cancellationToken);
    Task<Result<ChannelAttachmentResponse>> VerifyAttachmentAsync(Guid tenantId, Guid userId, Guid conversationId, Guid attachmentId,
        CancellationToken cancellationToken);
    /// <summary>Removes an upload that was not sent.</summary>
    Task<Result> DeleteAttachmentAsync(Guid tenantId, Guid userId, Guid conversationId, Guid attachmentId,
        CancellationToken cancellationToken);
    /// <summary>A short-lived link to any kept file of the conversation (the customer's, the agent's or a person's).</summary>
    Task<Result<ChatAttachmentLink>> LinkAttachmentAsync(Guid tenantId, Guid conversationId, Guid attachmentId,
        CancellationToken cancellationToken);
}

/// <summary>Answers customer messages the agent has not answered yet (background work).</summary>
public interface IChannelReplyWorker
{
    Task<bool> RunNextAsync(string owner, CancellationToken cancellationToken);
}

// ---- The apps' APIs ----

public sealed record ChannelAccount(string ExternalId, string Name);

public sealed record ChannelSendResult(bool Sent, string? Error = null);

/// <summary>Telegram's Bot API and Facebook's Graph API, behind one port so the services can be tested.</summary>
public interface IChannelPlatformClient
{
    /// <summary>The bot (getMe) or the Page (/{page-id}) the token belongs to; null when the app refuses the token.</summary>
    Task<ChannelAccount?> IdentifyAsync(ChannelKind kind, string token, string? pageId, CancellationToken cancellationToken);
    /// <summary>Telegram setWebhook with the secret; Messenger subscribes the Page to the app. Null on success.</summary>
    Task<string?> RegisterAsync(ChannelKind kind, string token, string externalId, string webhookUrl, string secret,
        CancellationToken cancellationToken);
    /// <summary>Best effort: Telegram deleteWebhook; Messenger unsubscribes the Page.</summary>
    Task UnregisterAsync(ChannelKind kind, string token, string externalId, CancellationToken cancellationToken);
    Task<ChannelSendResult> SendTextAsync(ChannelKind kind, string token, string externalId, string recipientId, string text,
        CancellationToken cancellationToken);
    /// <summary>
    /// The bytes of a customer's file, at most <paramref name="maxBytes"/>: Telegram's getFile, or a Messenger attachment
    /// address on one of <see cref="ChannelOptions.MessengerFileHosts"/>.
    /// </summary>
    Task<ChannelDownload> DownloadAsync(ChannelKind kind, string token, ChannelInboundFile file, long maxBytes,
        CancellationToken cancellationToken);
    /// <summary>Sends a photo or a document (Telegram sendPhoto/sendDocument; Messenger's Send API with the file attached).</summary>
    Task<ChannelSendResult> SendFileAsync(ChannelKind kind, string token, string externalId, string recipientId,
        ChannelOutboundFile file, CancellationToken cancellationToken);
    /// <summary>
    /// Facebook Login: exchanges the dialog's code for a user token, then for a long-lived one. Null when Facebook refuses.
    /// </summary>
    Task<string?> ExchangeFacebookCodeAsync(string code, string redirectUri, CancellationToken cancellationToken);
    /// <summary>
    /// The Pages the person manages (/me/accounts), page by page up to <paramref name="max"/>. With
    /// <paramref name="withTokens"/> each Page carries its Page access token. Null when Facebook refuses.
    /// </summary>
    Task<FacebookPageList?> ListFacebookPagesAsync(string userToken, int max, bool withTokens, CancellationToken cancellationToken);
}

public sealed record FacebookPage(string Id, string Name, IReadOnlyList<string> Tasks, string? AccessToken);

/// <summary><c>Truncated</c>: the account has more Pages than the configured maximum.</summary>
public sealed record FacebookPageList(IReadOnlyList<FacebookPage> Pages, bool Truncated);
