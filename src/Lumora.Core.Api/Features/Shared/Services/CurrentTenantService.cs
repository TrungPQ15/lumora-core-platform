using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Interfaces;

namespace Lumora.Core.Api.Services;

public sealed class CurrentTenantService(ICurrentUser currentUser)
    : ICurrentTenantService
{
    public Guid? TenantId => currentUser.TenantId;
}