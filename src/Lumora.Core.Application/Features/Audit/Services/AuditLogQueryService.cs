using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;

namespace Lumora.Core.Application.Features.Audit.Services;

public sealed class AuditLogQueryService(
    IAuditLogReader reader,
    ITenantMembershipService membership,
    IValidator<AuditLogQuery> validator) : IAuditLogQueryService
{
    public async Task<Result<AuditLogPageResponse>> ListAsync(
        Guid tenantId, Guid userId, AuditLogQuery query, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty || userId == Guid.Empty ||
            !await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return Result<AuditLogPageResponse>.Failure(TenantErrors.MembershipRequired);

        var validation = await validator.ValidateAsync(query, cancellationToken);
        if (!validation.IsValid)
            return Result<AuditLogPageResponse>.Failure(new(
                "AUDIT_LOG_INVALID_FILTERS", "The audit log filters are invalid.", ErrorType.Validation));

        return Result<AuditLogPageResponse>.Success(
            await reader.ListAsync(tenantId, query, cancellationToken));
    }
}
