using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Tenants.Contracts;
using Lumora.Core.Application.Features.Tenants.Queries;

namespace Lumora.Core.Application.Features.Tenants.Interfaces;

public interface ITenantQueryService
{
    Task<Result<TenantResolutionResponse>> ResolveByHostAsync(
        ResolveTenantByHostQuery query,
        CancellationToken cancellationToken);
}