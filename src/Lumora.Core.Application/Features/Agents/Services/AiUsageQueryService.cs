using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AiUsageQueryService(
    IAiUsageReader reader, ITenantMembershipService membership,
    IValidator<AiUsageQuery> validator) : IAiUsageQueryService
{
    public async Task<Result<AiUsageResponse>> ReadAsync(
        Guid tenantId, Guid userId, AiUsageQuery query, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty || userId == Guid.Empty ||
            !await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return Result<AiUsageResponse>.Failure(TenantErrors.MembershipRequired);
        if (!(await validator.ValidateAsync(query, cancellationToken)).IsValid)
            return Result<AiUsageResponse>.Failure(new(
                "AI_USAGE_INVALID_RANGE", "The usage report date range is invalid.", ErrorType.Validation));
        return Result<AiUsageResponse>.Success(await reader.ReadAsync(tenantId, query, cancellationToken));
    }
}
