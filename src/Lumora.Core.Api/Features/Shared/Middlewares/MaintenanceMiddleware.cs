using System.Globalization;
using Lumora.Core.Api.Contracts;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.System.Configurations;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Api.Middlewares;

/// <summary>
/// Marks an endpoint that keeps working while the API is under maintenance: the status endpoint (the maintenance page
/// reads it), payment webhooks (a payment made just before must still be recorded) and the health checks (Azure must
/// not replace instances because of a planned maintenance).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AllowDuringMaintenanceAttribute : Attribute;

/// <summary>
/// While <c>Maintenance:Enabled</c> is true (App Service settings in Azure), every request is answered with 503 and the
/// error code <c>MAINTENANCE</c>, for every person and role alike, except endpoints marked
/// <see cref="AllowDuringMaintenanceAttribute"/>. The web sends the person to its maintenance page on that answer, so no
/// client polls for the status. Background work and jobs keep running: they are not requests.
/// </summary>
public sealed class MaintenanceMiddleware(RequestDelegate next, IOptionsMonitor<MaintenanceOptions> options)
{
    public const string DefaultMessage = "Lumora is currently under maintenance.";

    public async Task InvokeAsync(HttpContext context)
    {
        var maintenance = options.CurrentValue;
        if (!maintenance.Enabled || context.GetEndpoint()?.Metadata.GetMetadata<AllowDuringMaintenanceAttribute>() is not null)
        {
            await next(context);
            return;
        }
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.CacheControl = "no-store";
        if (maintenance.EstimatedEndAt is { } end && end > DateTimeOffset.UtcNow)
            context.Response.Headers.RetryAfter = Math.Ceiling((end - DateTimeOffset.UtcNow).TotalSeconds).ToString(CultureInfo.InvariantCulture);
        var message = string.IsNullOrWhiteSpace(maintenance.Message) ? DefaultMessage : maintenance.Message.Trim();
        await context.Response.WriteAsJsonAsync(new ErrorResponse(ErrorCode.MAINTENANCE, message));
    }
}
