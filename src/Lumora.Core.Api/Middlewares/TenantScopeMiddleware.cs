using Lumora.Core.Api.Contracts;
using Lumora.Core.Api.Features.Shared.Attributes;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;

namespace Lumora.Core.Api.Middlewares;

public sealed class TenantScopeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(
        HttpContext context,
        ICurrentUser currentUser,
        ITenantMembershipService tenantMembershipService)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<IAllowAnonymous>() is not null ||
            endpoint?.Metadata.GetMetadata<TenantScopeOptionalAttribute>() is not null ||
            context.User.Identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }

        if (!currentUser.UserId.HasValue)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                ErrorCode.UNAUTHORIZED,
                "The authenticated user ID is missing.");
            return;
        }

        if (!currentUser.TenantId.HasValue)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status403Forbidden,
                ErrorCode.FORBIDDEN,
                "An active tenant context is required.");
            return;
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(
                currentUser.TenantId.Value,
                currentUser.UserId.Value,
                context.RequestAborted))
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status403Forbidden,
                ErrorCode.FORBIDDEN,
                "The authenticated user is not an active member of this tenant.");
            return;
        }

        await next(context);
    }

    private static Task WriteErrorAsync(
        HttpContext context,
        int statusCode,
        string code,
        string message)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(
            new ErrorResponse(code, message),
            context.RequestAborted);
    }
}