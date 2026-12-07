namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface ICurrentTenantService
{
    Guid? TenantId { get; }
}