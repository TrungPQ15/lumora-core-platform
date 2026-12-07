using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Notifications.Contracts;
using Lumora.Core.Application.Features.Notifications.Interfaces;
using Lumora.Core.Application.Validators;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Notifications.Services;

public sealed class NotificationService(
    INotificationRepository notificationRepository,
    INotificationPreferenceRepository preferenceRepository,
    IUnitOfWork unitOfWork) : INotificationService
{
    public async Task<Result> MarkAllReadAsync(
        Guid userId,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        await notificationRepository.MarkAllReadAsync(
            userId, tenantId, DateTime.UtcNow, cancellationToken);
        return Result.Success();
    }

    public async Task<Result<NotificationListResponse>> ListAsync(
        Guid userId,
        Guid? tenantId,
        bool unreadOnly,
        PageQuery pageQuery,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pageQuery);
        var page = PaginationDefaults.GetPage(pageQuery.Page);
        var pageSize = Math.Clamp(pageQuery.PageSize ?? 20, 1, PaginationDefaults.MaxPageSize);
        var totalCount = await notificationRepository.CountForUserAsync(
            userId,
            tenantId,
            unreadOnly: false,
            cancellationToken);
        var unreadCount = await notificationRepository.CountForUserAsync(
            userId,
            tenantId,
            unreadOnly: true,
            cancellationToken);
        var notifications = await notificationRepository.ListForUserAsync(
            userId,
            tenantId,
            unreadOnly,
            page,
            pageSize,
            cancellationToken);
        var totalItems = unreadOnly ? unreadCount : totalCount;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalItems / (double)pageSize));
        return Result<NotificationListResponse>.Success(
            new NotificationListResponse(
                new PagedResult<NotificationResponse>(
                    notifications.Select(Map).ToArray(),
                    page,
                    totalPages,
                    pageSize,
                    totalItems),
                totalCount,
                unreadCount));
    }

    public async Task<Result> CreateWelcomeAsync(
        Guid userId,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var notification = new NotificationEntity
        {
            UserId = userId,
            TenantId = tenantId,
            Type = NotificationType.Welcome,
            Title = "Welcome to Lumora",
            Body = "Your account is ready. Explore your workspace.",
        };
        await notificationRepository.AddAsync(notification, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> MarkReadAsync(
        Guid userId,
        Guid? tenantId,
        Guid notificationId,
        CancellationToken cancellationToken)
    {
        var notification = await notificationRepository.GetForUserAsync(
            notificationId,
            userId,
            tenantId,
            cancellationToken);
        if (notification is null)
        {
            return Result.Failure(NotificationErrors.NotFound);
        }

        if (!notification.IsRead)
        {
            notification.IsRead = true;
            notification.ReadAt = DateTime.UtcNow;
            notificationRepository.Update(notification);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return Result.Success();
    }

    public async Task<Result<NotificationPreferenceResponse>> GetPreferencesAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var preferences = await preferenceRepository.GetByUserIdAsync(
            userId,
            cancellationToken);
        return Result<NotificationPreferenceResponse>.Success(
            preferences is null
                ? new NotificationPreferenceResponse(true, false)
                : new NotificationPreferenceResponse(
                    preferences.InAppEnabled,
                    preferences.EmailEnabled));
    }

    public async Task<Result<NotificationPreferenceResponse>> UpdatePreferencesAsync(
        Guid userId,
        UpdateNotificationPreferencesRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.InAppEnabled.HasValue || !request.EmailEnabled.HasValue)
        {
            return Result<NotificationPreferenceResponse>.Failure(
                NotificationErrors.InvalidPreferences);
        }

        var preferences = await preferenceRepository.GetByUserIdAsync(
            userId,
            cancellationToken);
        var isNew = preferences is null;
        if (preferences is null)
        {
            preferences = new NotificationPreferenceEntity { UserId = userId };
        }

        preferences.InAppEnabled = request.InAppEnabled.Value;
        preferences.EmailEnabled = request.EmailEnabled.Value;
        preferences.UpdatedAt = DateTime.UtcNow;
        if (isNew)
        {
            await preferenceRepository.AddAsync(preferences, cancellationToken);
        }
        else
        {
            preferenceRepository.Update(preferences);
        }
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<NotificationPreferenceResponse>.Success(
            new NotificationPreferenceResponse(
                preferences.InAppEnabled,
                preferences.EmailEnabled));
    }

    private static NotificationResponse Map(NotificationEntity notification) => new(
        notification.Id,
        notification.Type,
        notification.Title,
        notification.Body,
        notification.IsRead,
        notification.CreatedAt,
        NotificationMetadata.Link(notification.Metadata),
        NotificationMetadata.Data(notification.Metadata));
}