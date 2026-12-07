using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Notifications.Contracts;

namespace Lumora.Core.Application.Features.Notifications.Interfaces;

public interface INotificationService
{
    Task<Result> MarkAllReadAsync(
        Guid userId,
        Guid tenantId,
        CancellationToken cancellationToken);

    Task<Result<NotificationListResponse>> ListAsync(
        Guid userId,
        Guid? tenantId,
        bool unreadOnly,
        PageQuery pageQuery,
        CancellationToken cancellationToken);

    Task<Result> CreateWelcomeAsync(
        Guid userId,
        Guid tenantId,
        CancellationToken cancellationToken);

    Task<Result> MarkReadAsync(
        Guid userId,
        Guid? tenantId,
        Guid notificationId,
        CancellationToken cancellationToken);

    Task<Result<NotificationPreferenceResponse>> GetPreferencesAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<Result<NotificationPreferenceResponse>> UpdatePreferencesAsync(
        Guid userId,
        UpdateNotificationPreferencesRequest request,
        CancellationToken cancellationToken);
}