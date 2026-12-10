using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Features.Channels;

// ---- Connect links (2026-12-10): an admin sends a link, the customer signs in with Facebook and picks their Page. ----

/// <summary>A new link. <c>Url</c> carries the token and is shown once: only its hash is stored.</summary>
public sealed record ChannelConnectLinkCreated(Guid Id, string Url, DateTime ExpiresAt);

/// <summary>A link still waiting for the customer. The address is not returned (it is not stored).</summary>
public sealed record ChannelConnectLinkResponse(Guid Id, DateTime ExpiresAt, DateTime CreatedAt, Guid CreatedByUserId,
    string? CreatedByName);

public sealed record ChannelConnectTokenRequest(string? Token);

public sealed record ChannelConnectCompleteRequest(string? Token, string? Code, string? State);

public sealed record ChannelConnectSelectRequest(string? Token, string? Selection, string? PageId);

/// <summary>What the customer sees before signing in. <c>ReconnectPageName</c>: the Page this link reconnects.</summary>
public sealed record ChannelConnectDescription(string WorkspaceName, string AgentName, DateTime ExpiresAt, string? ReconnectPageName);

public sealed record ChannelConnectStart(string AuthorizeUrl);

/// <summary>
/// A Page the customer manages. When <c>Available</c> is false, <c>ReasonCode</c> says why: <c>missingTasks</c> (their role
/// on the Page cannot answer messages), <c>notReconnectPage</c> (this link reconnects another Page) or
/// <c>alreadyConnected</c> (the Page answers for another agent).
/// </summary>
public sealed record ChannelConnectPage(string Id, string Name, bool Available, string? ReasonCode);

/// <summary><c>Selection</c> is sealed by the server; it is sent back with the chosen Page and is never readable.</summary>
public sealed record ChannelConnectPages(string Selection, IReadOnlyList<ChannelConnectPage> Pages, bool Truncated,
    DateTime ExpiresAt);

public sealed record ChannelConnectResult(string PageName, string AgentName, bool Reconnected);

public static class ChannelConnectReasons
{
    public const string MissingTasks = "missingTasks";
    public const string NotReconnectPage = "notReconnectPage";
    public const string AlreadyConnected = "alreadyConnected";
}

public interface IChannelConnectLinkService
{
    // Admin (CAN_MANAGE_AGENT_CHANNELS).
    Task<Result<ChannelConnectLinkCreated>> CreateLinkAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<ChannelConnectLinkResponse>>> ListLinksAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);
    Task<Result> RevokeLinkAsync(Guid tenantId, Guid userId, Guid agentId, Guid linkId, CancellationToken cancellationToken);

    // Public (the link's token is the only credential).
    Task<Result<ChannelConnectDescription>> DescribeLinkAsync(ChannelConnectTokenRequest request, CancellationToken cancellationToken);
    Task<Result<ChannelConnectStart>> StartLinkAsync(ChannelConnectTokenRequest request, CancellationToken cancellationToken);
    Task<Result<ChannelConnectPages>> CompleteLinkAsync(ChannelConnectCompleteRequest request, CancellationToken cancellationToken);
    Task<Result<ChannelConnectResult>> SelectLinkPageAsync(ChannelConnectSelectRequest request, CancellationToken cancellationToken);
}
