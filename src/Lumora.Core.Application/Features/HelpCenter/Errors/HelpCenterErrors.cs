using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.HelpCenter.Errors;

public static class HelpCenterErrors
{
    public static AppError Invalid(string message) => new(ErrorCode.VALIDATION_ERROR, message, ErrorType.Validation);
    public static AppError Invalid(string code, string message, params (string Name, object? Value)[] values) =>
        AppError.Validation(code, message, values);

    public static readonly AppError AccessDenied = new(
        "HELP_CENTER_ACCESS_DENIED", "An active membership of the current workspace is required.", ErrorType.Forbidden);
    public static readonly AppError ArticleNotFound = new(
        "HELP_CENTER_ARTICLE_NOT_FOUND", "The help article was not found.", ErrorType.NotFound);
    public static readonly AppError SlugTaken = new(
        "HELP_ARTICLE_SLUG_TAKEN", "Another article already uses this address.", ErrorType.Conflict);
    public static readonly AppError VersionConflict = new("HELP_CENTER_VERSION_CONFLICT",
        "The article changed; reload it and retry with its current version.", ErrorType.Conflict);
    public static readonly AppError PublishIncomplete = new("HELP_ARTICLE_INCOMPLETE",
        "Fill the English and Vietnamese title, summary and body before publishing.", ErrorType.Validation);
    public static readonly AppError TicketNotFound = new(
        "HELP_CENTER_TICKET_NOT_FOUND", "The support request was not found.", ErrorType.NotFound);
    public static readonly AppError TooManyOpenTickets = new("SUPPORT_TOO_MANY_OPEN",
        "You have many open requests. Close the ones that are solved before sending another.", ErrorType.Conflict);
    public static readonly AppError TicketClosed = new(
        "SUPPORT_TICKET_CLOSED", "This request is closed.", ErrorType.Conflict);
}
