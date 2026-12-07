using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Billing.Contracts;

namespace Lumora.Core.Application.Features.Billing.Interfaces;

/// <summary>
/// Chat usage limits of an account. The allowance comes from the account's tier and the billing settings in the
/// tenant where it chats; the usage windows count its chats in every tenant.
/// </summary>
public interface IUsageLimitService
{
    /// <summary>
    /// Checks the account's limits before a chat message is answered and opens its session and week. Every tier is
    /// limited the same way; only the allowance differs. Fails with <c>USAGE_LIMIT_REACHED</c> (HTTP 429) when a limit is used up.
    /// </summary>
    Task<Result> TryStartAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken);

    Task<UsageResponse> GetAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken);
}
