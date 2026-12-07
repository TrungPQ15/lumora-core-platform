using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Errors;

public static class NotificationErrors
{
    public static readonly AppError InvalidPreferences = new(
        "NOTIFICATION_INVALID_PREFERENCES",
        "Notification preference values are required.",
        ErrorType.Validation);

    public static readonly AppError NotFound = new(
        "NOTIFICATION_NOT_FOUND",
        "The notification was not found.",
        ErrorType.NotFound);
}