using Lumora.Core.Application.DTOs;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Notifications.Contracts;

/// <summary>Contains one tenant-scoped page of notifications and the unread totals for the current user.</summary>
public sealed record NotificationListResponse(
    PagedResult<NotificationResponse> Page,
    int TotalCount,
    int UnreadCount);

public sealed record NotificationResponse(
    Guid Id,
    NotificationType Type,
    string Title,
    string Body,
    bool IsRead,
    DateTime CreatedAt,
    // An in-app path to open (always starting with "/"), and short values the client uses to word the notification
    // in the user's language; both come from the notification's metadata.
    string? Link = null,
    IReadOnlyDictionary<string, string>? Data = null);

public sealed record NotificationPreferenceResponse(
    bool InAppEnabled,
    bool EmailEnabled);

public sealed record UpdateNotificationPreferencesRequest(
    bool? InAppEnabled,
    bool? EmailEnabled);