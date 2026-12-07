using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Api.Constants;
using Lumora.Identity.Platform.Abstractions.Contracts;

namespace Lumora.Core.Api.Services;

public sealed class CurrentUser(IHttpContextAccessor httpContextAccessor) : ICurrentUser
{
    private ClaimsPrincipal Principal =>
      httpContextAccessor.HttpContext?.User ?? new ClaimsPrincipal();

    public bool IsAuthenticated => Principal.Identity?.IsAuthenticated == true;

    public Guid? UserId
    {
        get
        {
            var value = Principal.FindFirstValue(ClaimTypes.NameIdentifier)
              ?? Principal.FindFirstValue("sub");

            return Guid.TryParse(value, out var userId) ? userId : null;
        }
    }

    public Guid? TenantId
    {
        get
        {
            var value = httpContextAccessor.HttpContext?.Request.Headers[ApiHeaderNames.TenantId].FirstOrDefault()
              ?? Principal.FindFirstValue(ClaimNames.TenantId);
            return Guid.TryParse(value, out var tenantId) ? tenantId : null;
        }
    }

    public string? Email =>
      Principal.FindFirstValue(ClaimTypes.Email)
      ?? Principal.FindFirstValue("email");

    public IReadOnlyCollection<string> Permissions =>
      Principal.FindAll(ClaimNames.Permission)
        .Select(claim => claim.Value)
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    public CurrentUserDescriptor Current => new(
      IsAuthenticated,
      UserId?.ToString(),
      TenantId?.ToString(),
      Email,
      Permissions);
}
