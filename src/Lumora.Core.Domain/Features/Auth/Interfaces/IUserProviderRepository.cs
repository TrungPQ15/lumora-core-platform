using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IUserProviderRepository : IRepository<UserProviderEntity>
{
    /// <summary>The link for one provider identity, with its user; null when nobody linked it.</summary>
    Task<UserProviderEntity?> FindByProviderKeyAsync(
        string provider,
        string providerUserId,
        CancellationToken cancellationToken);

    Task<List<UserProviderEntity>> ListByUserAsync(Guid userId, CancellationToken cancellationToken);
}
