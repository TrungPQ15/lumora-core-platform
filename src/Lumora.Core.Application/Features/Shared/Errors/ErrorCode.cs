namespace Lumora.Core.Application.Errors;

public static class ErrorCode
{
    public static readonly string ID_NOT_FOUND = "ID_NOT_FOUND";
    public static readonly string FIELD_IS_REQUIRED = "FIELD_IS_REQUIRED";
    public static readonly string BAD_REQUEST = "BAD_REQUEST";
    public static readonly string INTERNAL_SERVER_ERROR = "INTERNAL_SERVER_ERROR";
    public static readonly string CONFLICT = "CONFLICT";
    public static readonly string CONCURRENCY_CONFLICT = "CONCURRENCY_CONFLICT";
    public static readonly string DUPLICATE_RESOURCE = "DUPLICATE_RESOURCE";
    public static readonly string DATABASE_ERROR = "DATABASE_ERROR";
    public static readonly string REQUEST_CANCELED = "REQUEST_CANCELED";
    public static readonly string CONCURRENCY_VERSION_REQUIRED = "CONCURRENCY_VERSION_REQUIRED";
    public static readonly string PAYMENT_NOT_FOUND = "PAYMENT_NOT_FOUND";
    public static readonly string INVALID_SUBSCRIPTION_PLAN = "INVALID_SUBSCRIPTION_PLAN";
    public static readonly string IDEMPOTENCY_KEY_REQUIRED = "IDEMPOTENCY_KEY_REQUIRED";
    public static readonly string IDEMPOTENCY_KEY_TOO_LONG = "IDEMPOTENCY_KEY_TOO_LONG";
    public static readonly string IDEMPOTENCY_KEY_REUSED = "IDEMPOTENCY_KEY_REUSED";
    public static readonly string VALIDATION_ERROR = "VALIDATION_ERROR";
    public static readonly string UNAUTHORIZED = "UNAUTHORIZED";
    public static readonly string FORBIDDEN = "FORBIDDEN";
    public static readonly string REQUEST_TIMEOUT = "REQUEST_TIMEOUT";
    // 503 while the API is under maintenance (MaintenanceMiddleware); clients show their maintenance page.
    public static readonly string MAINTENANCE = "MAINTENANCE";
}

// Validation	400 BadRequest
// NotFound	404 NotFound
// Conflict	409 Conflict
// Unauthorized	401 Unauthorized
// Forbidden	403 Forbidden
// Failure	500 InternalServerError
// TooManyRequests	429 TooManyRequests
public enum ErrorType
{
    Validation,
    NotFound,
    Conflict,
    Unauthorized,
    Forbidden,
    Failure,
    TooManyRequests
}