using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Channels;
using Lumora.Core.Application.Features.Notifications.Services;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Infrastructure.Features.Channels;

/// <summary>
/// Connect links (2026-12-10). An admin sends a link; the customer opens it, signs in with Facebook ("Facebook Login for
/// Business") and picks one Page, which Lumora attaches to the agent. Only the token's hash is stored. The sign-in state
/// and the list of Pages are sealed with Data Protection, so the browser never holds a readable Facebook token. Every
/// unusable link gets the same answer, so a guess reveals nothing.
/// </summary>
public sealed partial class ChannelService
{
    public const string ConnectedNotificationKind = "channelConnected";
    /// <summary>Stored as the notification's title for clients that do not word it themselves.</summary>
    public const string ConnectedNotificationFallbackTitle = "A Facebook Page was connected";
    public const string ConnectPagePath = "/connect/messenger";
    public const string ConnectCallbackPath = "/connect/messenger/callback";
    private const string StatePurpose = "lumora.channels.connect.state.v1";
    private const string SelectionPurpose = "lumora.channels.connect.selection.v1";
    private const int MaxSealedLength = 8_000;
    private static readonly string[] RequiredPageTasks = ["MESSAGING", "MODERATE"];

    // ---------------- Admin ----------------

    public async Task<Result<ChannelConnectLinkCreated>> CreateLinkAsync(Guid tenantId, Guid userId, Guid agentId,
        CancellationToken cancellationToken)
    {
        var webUrl = PublicWebBaseUrl();
        if (!ConnectLinksAvailable() || webUrl is null) return Result<ChannelConnectLinkCreated>.Failure(ChannelErrors.LinkNotConfigured);
        if (!await AgentExistsAsync(tenantId, agentId, cancellationToken))
            return Result<ChannelConnectLinkCreated>.Failure(ChannelErrors.AgentNotFound);

        // One active link per agent: the new one revokes the old. Expired and revoked links are cleaned here (no loop).
        // Tried twice: the old link may be used at the same moment ("UsedAt" and "RevokedAt" are concurrency tokens).
        for (var attempt = 1; ; attempt++)
        {
            var now = Now;
            var links = await db.Set<ChannelConnectLinkEntity>().AsTracking()
                .Where(link => link.TenantId == tenantId && link.AgentId == agentId && (link.UsedAt == null || link.ExpiresAt <= now))
                .ToListAsync(cancellationToken);
            foreach (var link in links)
            {
                if (link.RevokedAt is not null || link.ExpiresAt <= now) db.Remove(link);
                else link.RevokedAt = now;
            }
            var token = Base64Url(RandomNumberGenerator.GetBytes(32));
            var created = new ChannelConnectLinkEntity
            {
                TenantId = tenantId,
                AgentId = agentId,
                CreatedByUserId = userId,
                TokenHash = Hash(token),
                ExpiresAt = now.AddHours(Math.Clamp(Settings.ConnectLinkHours, 1, 24 * 30)),
                CreatedAt = now
            };
            db.Add(created);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
                db.ChangeTracker.Clear();
                continue;
            }
            await AuditAsync(tenantId, userId, AuditActions.ChannelConnectLinkCreated, AuditEntityTypes.ChannelConnectLink, created.Id,
                new() { ["agentId"] = agentId.ToString() }, cancellationToken);
            return Result<ChannelConnectLinkCreated>.Success(new(created.Id, $"{webUrl}{ConnectPagePath}?token={token}", created.ExpiresAt));
        }
    }

    public async Task<Result<IReadOnlyList<ChannelConnectLinkResponse>>> ListLinksAsync(Guid tenantId, Guid agentId,
        CancellationToken cancellationToken)
    {
        if (!await AgentExistsAsync(tenantId, agentId, cancellationToken))
            return Result<IReadOnlyList<ChannelConnectLinkResponse>>.Failure(ChannelErrors.AgentNotFound);
        var now = Now;
        var links = await db.Set<ChannelConnectLinkEntity>().AsNoTracking()
            .Where(link => link.TenantId == tenantId && link.AgentId == agentId && link.UsedAt == null && link.RevokedAt == null &&
                link.ExpiresAt > now)
            .OrderByDescending(link => link.CreatedAt)
            .Take(1)
            .ToListAsync(cancellationToken);
        var names = await NamesAsync(links.Select(link => link.CreatedByUserId), cancellationToken);
        return Result<IReadOnlyList<ChannelConnectLinkResponse>>.Success(links
            .Select(link => new ChannelConnectLinkResponse(link.Id, link.ExpiresAt, link.CreatedAt, link.CreatedByUserId,
                names.GetValueOrDefault(link.CreatedByUserId)))
            .ToArray());
    }

    public async Task<Result> RevokeLinkAsync(Guid tenantId, Guid userId, Guid agentId, Guid linkId, CancellationToken cancellationToken)
    {
        var link = await db.Set<ChannelConnectLinkEntity>().AsTracking()
            .FirstOrDefaultAsync(item => item.Id == linkId && item.TenantId == tenantId && item.AgentId == agentId, cancellationToken);
        if (link is null) return Result.Failure(ChannelErrors.LinkInvalid);
        if (link.UsedAt is not null || link.RevokedAt is not null) return Result.Success();
        link.RevokedAt = Now;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return Result.Success(); // Used or revoked at the same moment: either way it no longer works.
        }
        await AuditAsync(tenantId, userId, AuditActions.ChannelConnectLinkRevoked, AuditEntityTypes.ChannelConnectLink, link.Id,
            new() { ["agentId"] = agentId.ToString() }, cancellationToken);
        return Result.Success();
    }

    // ---------------- Public (the link's token is the credential) ----------------

    public async Task<Result<ChannelConnectDescription>> DescribeLinkAsync(ChannelConnectTokenRequest request,
        CancellationToken cancellationToken)
    {
        var valid = await ValidLinkAsync(request.Token, cancellationToken);
        if (!valid.IsSuccess) return Result<ChannelConnectDescription>.Failure(valid.Error!);
        var (link, agent) = valid.Value!;
        var tenant = await db.Tenant.AsNoTracking().Where(item => item.Id == link.TenantId)
            .Select(item => new { item.Name, item.DisplayName }).FirstOrDefaultAsync(cancellationToken);
        var page = await ReconnectPageAsync(link, cancellationToken);
        return Result<ChannelConnectDescription>.Success(new(
            string.IsNullOrWhiteSpace(tenant?.DisplayName) ? tenant?.Name ?? string.Empty : tenant.DisplayName,
            agent.Name, link.ExpiresAt, page?.Name));
    }

    public async Task<Result<ChannelConnectStart>> StartLinkAsync(ChannelConnectTokenRequest request, CancellationToken cancellationToken)
    {
        var valid = await ValidLinkAsync(request.Token, cancellationToken);
        if (!valid.IsSuccess) return Result<ChannelConnectStart>.Failure(valid.Error!);
        var link = valid.Value!.Link;
        var state = Seal(new SealedConnect(StatePurpose, link.Id, Now.AddMinutes(SignInMinutes()), null));
        var query = new Dictionary<string, string>
        {
            ["client_id"] = Settings.MessengerAppId!,
            ["redirect_uri"] = RedirectUri(PublicWebBaseUrl()!),
            ["state"] = state,
            ["response_type"] = "code"
        };
        if (!string.IsNullOrWhiteSpace(Settings.MessengerLoginConfigId)) query["config_id"] = Settings.MessengerLoginConfigId.Trim();
        else query["scope"] = Settings.MessengerLoginScopes;
        var url = $"{Settings.FacebookDialogBaseUrl.TrimEnd('/')}/{Settings.GraphApiVersion}/dialog/oauth?" +
            string.Join('&', query.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));
        return Result<ChannelConnectStart>.Success(new(url));
    }

    public async Task<Result<ChannelConnectPages>> CompleteLinkAsync(ChannelConnectCompleteRequest request,
        CancellationToken cancellationToken)
    {
        var valid = await ValidLinkAsync(request.Token, cancellationToken);
        if (!valid.IsSuccess) return Result<ChannelConnectPages>.Failure(valid.Error!);
        var link = valid.Value!.Link;
        if (Unseal(request.State, StatePurpose, link.Id) is null) return Result<ChannelConnectPages>.Failure(ChannelErrors.ConnectExpired);
        var code = request.Code?.Trim();
        if (string.IsNullOrEmpty(code) || code.Length > 2_000) return Result<ChannelConnectPages>.Failure(ChannelErrors.FacebookFailed);

        var userToken = await platform.ExchangeFacebookCodeAsync(code, RedirectUri(PublicWebBaseUrl()!), cancellationToken);
        if (userToken is null) return Result<ChannelConnectPages>.Failure(ChannelErrors.FacebookFailed);
        var list = await platform.ListFacebookPagesAsync(userToken, MaxPages(), withTokens: false, cancellationToken);
        if (list is null) return Result<ChannelConnectPages>.Failure(ChannelErrors.FacebookFailed);
        if (list.Pages.Count == 0) return Result<ChannelConnectPages>.Failure(ChannelErrors.NoPages);

        var reconnect = await ReconnectPageAsync(link, cancellationToken);
        var ids = list.Pages.Select(page => page.Id).ToArray();
        var elsewhere = (await db.Set<AgentChannelEntity>().AsNoTracking()
                .Where(channel => channel.Kind == ChannelKind.Messenger && ids.Contains(channel.ExternalId) &&
                    !(channel.TenantId == link.TenantId && channel.AgentId == link.AgentId))
                .Select(channel => channel.ExternalId).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var pages = list.Pages
            .Select(page =>
            {
                var reason = reconnect is not null && page.Id != reconnect.ExternalId ? ChannelConnectReasons.NotReconnectPage
                    : !HasRequiredTasks(page) ? ChannelConnectReasons.MissingTasks
                    : elsewhere.Contains(page.Id) ? ChannelConnectReasons.AlreadyConnected
                    : null;
                return new ChannelConnectPage(page.Id, Clip(page.Name, AgentChannelEntity.MaxNameLength)!, reason is null, reason);
            })
            .OrderBy(page => page.Available ? 0 : 1)
            .ThenBy(page => page.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        var expiresAt = Now.AddMinutes(SignInMinutes());
        var selection = Seal(new SealedConnect(SelectionPurpose, link.Id, expiresAt, userToken));
        return Result<ChannelConnectPages>.Success(new(selection, pages, list.Truncated, expiresAt));
    }

    public async Task<Result<ChannelConnectResult>> SelectLinkPageAsync(ChannelConnectSelectRequest request,
        CancellationToken cancellationToken)
    {
        var valid = await ValidLinkAsync(request.Token, cancellationToken);
        if (!valid.IsSuccess) return Result<ChannelConnectResult>.Failure(valid.Error!);
        var (link, agent) = valid.Value!;
        var sealedSelection = Unseal(request.Selection, SelectionPurpose, link.Id);
        if (sealedSelection?.UserToken is not { Length: > 0 } userToken)
            return Result<ChannelConnectResult>.Failure(ChannelErrors.ConnectExpired);
        var pageId = request.PageId?.Trim();
        if (string.IsNullOrEmpty(pageId)) return Result<ChannelConnectResult>.Failure(ChannelErrors.PageNotAllowed);

        // The Page token is read again from Facebook: the Page must be one this person manages, with the tasks to answer.
        var list = await platform.ListFacebookPagesAsync(userToken, MaxPages(), withTokens: true, cancellationToken);
        if (list is null) return Result<ChannelConnectResult>.Failure(ChannelErrors.FacebookFailed);
        var page = list.Pages.FirstOrDefault(item => item.Id == pageId);
        if (page is null || !HasRequiredTasks(page) || string.IsNullOrEmpty(page.AccessToken))
            return Result<ChannelConnectResult>.Failure(ChannelErrors.PageNotAllowed);

        var attached = await AttachMessengerPageAsync(new(link.TenantId, link.AgentId, link.CreatedByUserId, page.Id, page.Name,
            page.AccessToken, null, link), cancellationToken);
        if (!attached.IsSuccess) return Result<ChannelConnectResult>.Failure(attached.Error!);
        var (channel, reconnected) = attached.Value!;

        db.Add(new NotificationEntity
        {
            UserId = link.CreatedByUserId,
            TenantId = link.TenantId,
            Type = NotificationType.Agent,
            // The web app words the title from the values.
            Title = ConnectedNotificationFallbackTitle,
            Body = Clip(channel.Name, 1000)!,
            Metadata = NotificationMetadata.Create($"/agents/{link.AgentId}?tab=channels", new Dictionary<string, string>
            {
                ["kind"] = ConnectedNotificationKind,
                ["page"] = Clip(channel.Name, 100)!,
                ["agent"] = Clip(agent.Name, 100) ?? string.Empty,
                ["reconnected"] = reconnected ? "true" : "false"
            }),
            CreatedAt = Now
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            // The Page is connected; only the bell notification is lost.
            logger.LogWarning(exception, "Channel connect notification failed. ChannelId={ChannelId}", channel.Id);
            db.ChangeTracker.Clear();
        }
        await AuditAsync(link.TenantId, link.CreatedByUserId, AuditActions.ChannelConnectedByLink, AuditEntityTypes.AgentChannel,
            channel.Id, new()
            {
                ["agentId"] = link.AgentId.ToString(),
                ["linkId"] = link.Id.ToString(),
                ["pageId"] = channel.ExternalId,
                ["reconnected"] = reconnected ? "true" : "false"
            }, cancellationToken);
        return Result<ChannelConnectResult>.Success(new(channel.Name, agent.Name, reconnected));
    }

    // ---------------- Attaching a Page (paste and link) ----------------

    private sealed record PageAttachRequest(Guid TenantId, Guid AgentId, Guid OwnerUserId, string PageId, string PageName,
        string PageToken, Guid? HandoffDepartmentId, ChannelConnectLinkEntity? Link);

    private sealed record PageAttachment(AgentChannelEntity Channel, bool Reconnected);

    /// <summary>
    /// One Messenger Page per agent. A new Page is attached and its webhook registered; the agent's own Page again only
    /// gets the new token (its conversations, handoff department and on/off state stay). The agent is locked for the
    /// check and the save, and a link is marked used in the same transaction, only while it is still unused.
    /// </summary>
    private async Task<Result<PageAttachment>> AttachMessengerPageAsync(PageAttachRequest request, CancellationToken cancellationToken)
    {
        var baseUrl = PublicBaseUrl();
        if (baseUrl is null || !Settings.MessengerConfigured) return Result<PageAttachment>.Failure(ChannelErrors.NotConfigured);

        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        if (transaction is not null)
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AgentLockKey(request.AgentId)})", cancellationToken);

        var existing = await db.Set<AgentChannelEntity>().AsTracking()
            .FirstOrDefaultAsync(channel => channel.TenantId == request.TenantId && channel.AgentId == request.AgentId &&
                channel.Kind == ChannelKind.Messenger, cancellationToken);
        if (existing is not null && existing.ExternalId != request.PageId)
            return Result<PageAttachment>.Failure(request.Link is null ? ChannelErrors.AgentHasPage : ChannelErrors.PageMismatch);
        // Attached to another agent or workspace: refused without saying which.
        if (existing is null && await db.Set<AgentChannelEntity>().AnyAsync(channel => channel.Kind == ChannelKind.Messenger &&
                channel.ExternalId == request.PageId, cancellationToken))
            return Result<PageAttachment>.Failure(ChannelErrors.AlreadyConnected);

        var channel = existing ?? NewChannel(request.TenantId, request.AgentId, request.OwnerUserId, ChannelKind.Messenger,
            new(request.PageId, request.PageName), request.PageToken, request.HandoffDepartmentId);
        var webhook = $"{baseUrl}/{ChannelWebhookRoutes.Messenger}";
        if (await platform.RegisterAsync(ChannelKind.Messenger, request.PageToken, request.PageId, webhook, channel.WebhookSecret,
                cancellationToken) is { } registerError)
        {
            logger.LogWarning("Channel webhook registration failed. Kind={Kind}, Error={Error}", ChannelKind.Messenger, registerError);
            return Result<PageAttachment>.Failure(ChannelErrors.WebhookFailed);
        }

        var now = Now;
        AppError? failure = null;
        try
        {
            if (request.Link is { } link)
            {
                if (link.ExpiresAt <= now) return Result<PageAttachment>.Failure(ChannelErrors.LinkInvalid);
                // Saved first and alone: "UsedAt" and "RevokedAt" are concurrency tokens, so this fails if either was set
                // meanwhile, before anything else is written.
                link.UsedAt = now;
                await db.SaveChangesAsync(cancellationToken);
            }
            if (existing is not null)
            {
                existing.ProtectedToken = secrets.Protect(request.PageToken);
                existing.Name = Clip(request.PageName, AgentChannelEntity.MaxNameLength)!;
                existing.OwnerUserId = request.OwnerUserId;
                existing.LastError = null;
                existing.UpdatedAt = now;
            }
            else db.Add(channel);
            if (request.Link is not null) request.Link.ChannelId = channel.Id;
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            failure = ChannelErrors.LinkInvalid;
        }
        catch (DbUpdateException)
        {
            failure = ChannelErrors.AlreadyConnected;
        }
        if (failure is null) return Result<PageAttachment>.Success(new(channel, existing is not null));

        if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
        db.ChangeTracker.Clear();
        // A Page this call subscribed for nothing is unsubscribed; never one that answers for an agent.
        if (existing is null && !await db.Set<AgentChannelEntity>().AnyAsync(item => item.Kind == ChannelKind.Messenger &&
                item.ExternalId == request.PageId, CancellationToken.None))
            await platform.UnregisterAsync(ChannelKind.Messenger, request.PageToken, request.PageId, CancellationToken.None);
        return Result<PageAttachment>.Failure(failure);
    }

    // ---------------- Helpers ----------------

    private sealed record ValidConnectLink(ChannelConnectLinkEntity Link, AgentEntity Agent);

    /// <summary>The link behind a token, while it can still be used; one answer for every other case.</summary>
    private async Task<Result<ValidConnectLink>> ValidLinkAsync(string? token, CancellationToken cancellationToken)
    {
        if (!ConnectLinksAvailable() || PublicWebBaseUrl() is null)
            return Result<ValidConnectLink>.Failure(ChannelErrors.LinkNotConfigured);
        token = token?.Trim();
        if (token is not { Length: >= 20 and <= 100 }) return Result<ValidConnectLink>.Failure(ChannelErrors.LinkInvalid);
        var hash = Hash(token);
        var now = Now;
        var link = await db.Set<ChannelConnectLinkEntity>().AsTracking()
            .FirstOrDefaultAsync(item => item.TokenHash == hash, cancellationToken);
        if (link is null || link.UsedAt is not null || link.RevokedAt is not null || link.ExpiresAt <= now)
            return Result<ValidConnectLink>.Failure(ChannelErrors.LinkInvalid);
        var agent = await db.Agent.AsNoTracking().FirstOrDefaultAsync(item => item.Id == link.AgentId && item.TenantId == link.TenantId &&
            item.ArchivedAt == null && item.DeletionStartedAt == null, cancellationToken);
        if (agent is null) return Result<ValidConnectLink>.Failure(ChannelErrors.LinkInvalid);
        // The channel will be the creator's: they must still be an active member who may manage channels.
        var managers = await directory.ListWithPermissionAsync(link.TenantId, Permissions.Agent.ManageChannels, cancellationToken);
        if (managers.All(person => person.UserId != link.CreatedByUserId))
            return Result<ValidConnectLink>.Failure(ChannelErrors.LinkInvalid);
        return Result<ValidConnectLink>.Success(new(link, agent));
    }

    private Task<AgentChannelEntity?> ReconnectPageAsync(ChannelConnectLinkEntity link, CancellationToken cancellationToken) =>
        db.Set<AgentChannelEntity>().AsNoTracking().FirstOrDefaultAsync(channel => channel.TenantId == link.TenantId &&
            channel.AgentId == link.AgentId && channel.Kind == ChannelKind.Messenger, cancellationToken);

    private bool ConnectLinksAvailable() =>
        PublicBaseUrl() is not null && PublicWebBaseUrl() is not null && Settings.MessengerConnectLinkConfigured;

    private string? PublicWebBaseUrl()
    {
        var value = Settings.PublicWebBaseUrl?.Trim().TrimEnd('/');
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? value : null;
    }

    private static string RedirectUri(string webUrl) => $"{webUrl}{ConnectCallbackPath}";

    private int SignInMinutes() => Math.Clamp(Settings.ConnectSignInMinutes, 1, 120);

    private int MaxPages() => Math.Clamp(Settings.ConnectMaxPages, 1, 5_000);

    private static bool HasRequiredTasks(FacebookPage page) =>
        RequiredPageTasks.All(task => page.Tasks.Contains(task, StringComparer.OrdinalIgnoreCase));

    private sealed record SealedConnect(string Purpose, Guid LinkId, DateTime ExpiresAt, string? UserToken);

    private string Seal(SealedConnect value) => secrets.Protect(JsonSerializer.Serialize(value));

    /// <summary>The sealed value when it is genuine, made for this purpose and link, and not expired.</summary>
    private SealedConnect? Unseal(string? value, string purpose, Guid linkId)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxSealedLength) return null;
        if (secrets.Unprotect(value) is not { } json) return null;
        try
        {
            var opened = JsonSerializer.Deserialize<SealedConnect>(json);
            return opened is not null && opened.Purpose == purpose && opened.LinkId == linkId && opened.ExpiresAt > Now ? opened : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // A stable advisory-lock key per agent, kept apart from other features' keys.
    private static long AgentLockKey(Guid agentId)
    {
        Span<byte> bytes = stackalloc byte[16];
        agentId.TryWriteBytes(bytes);
        return 0x4C43484E4C4E4B53L ^ BitConverter.ToInt64(bytes[..8]) ^ BitConverter.ToInt64(bytes[8..]) * 31;
    }

    private async Task AuditAsync(Guid tenantId, Guid userId, string action, string entityType, Guid entityId,
        Dictionary<string, string> metadata, CancellationToken cancellationToken)
    {
        try
        {
            await audit.WriteAsync(new AuditLogEntry(tenantId, userId, action, entityType, entityId, AuditOutcome.Succeeded, null, null,
                null, JsonSerializer.SerializeToDocument(metadata)), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Channel audit failed. Action={Action}", action);
        }
    }
}
