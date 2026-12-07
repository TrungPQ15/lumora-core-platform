using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Features.Tenants.Interfaces;

public interface ITenantAuthenticationService
{
    Task<Result<Guid>> GetPublicTenantIdForSignupAsync(
        string host,
        CancellationToken cancellationToken);

    Task<Result> PreparePublicSignupAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken);

    Task<Result<Guid>> GetTenantIdForAuthenticatedUserAsync(
        string host,
        Guid userId,
        bool allowDevelopmentLoopbackFallback,
        CancellationToken cancellationToken,
        Guid? requestedTenantId = null);

    Task<Result> ActivateInvitedMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken);
}
