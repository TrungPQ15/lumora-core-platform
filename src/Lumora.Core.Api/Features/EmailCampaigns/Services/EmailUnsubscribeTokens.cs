using Lumora.Core.Application.Features.EmailCampaigns;
using Microsoft.AspNetCore.DataProtection;

namespace Lumora.Core.Api.Features.EmailCampaigns.Services;

/// <summary>
/// Unsubscribe links (EC-D1): the workspace and person, signed and encrypted with ASP.NET Data Protection. They do not
/// expire, so a link in an old email still works; it can only change that person's promotions choice for that workspace.
/// </summary>
public sealed class EmailUnsubscribeTokens(IDataProtectionProvider provider) : IEmailUnsubscribeTokens
{
    private readonly IDataProtector _protector = provider.CreateProtector("Lumora.EmailCampaigns.Unsubscribe.v1");

    public string Create(Guid tenantId, Guid userId) => _protector.Protect($"{tenantId:N}.{userId:N}");

    public (Guid TenantId, Guid UserId)? Read(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 1000) return null;
        try
        {
            var parts = _protector.Unprotect(token.Trim()).Split('.');
            return parts.Length == 2 && Guid.TryParseExact(parts[0], "N", out var tenantId) && Guid.TryParseExact(parts[1], "N", out var userId)
                ? (tenantId, userId)
                : null;
        }
        catch (global::System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
