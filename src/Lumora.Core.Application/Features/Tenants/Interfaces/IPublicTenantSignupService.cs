using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Features.Tenants.Interfaces;

public interface IPublicTenantSignupService
{
    Task<Result<UserResponse>> SignupAsync(
        Guid tenantId,
        UserRequest request,
        CancellationToken cancellationToken);
}
