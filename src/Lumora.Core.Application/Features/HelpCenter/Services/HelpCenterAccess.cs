using FluentValidation.Results;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;

namespace Lumora.Core.Application.Features.HelpCenter.Services;

/// <summary>Resolves the caller and checks active membership of the current workspace.</summary>
public sealed class HelpCenterAccess(ICurrentUser currentUser, ITenantMembershipService membership)
{
    public async Task<(Guid UserId, Guid TenantId)?> ResolveAsync(CancellationToken cancellationToken) =>
        currentUser is { IsAuthenticated: true, UserId: Guid userId, TenantId: Guid tenantId } &&
        await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken)
            ? (userId, tenantId)
            : null;

    public static AppError Invalid(ValidationResult validation) => ValidationErrors.From(validation);
}
