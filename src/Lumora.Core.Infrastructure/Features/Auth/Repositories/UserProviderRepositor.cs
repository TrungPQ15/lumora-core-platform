using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public class UserProviderRepository : BaseRepository<UserProviderEntity>, IUserProviderRepository
{
    public UserProviderRepository(CoreDbContext context) : base(context)
    {
    }

    public Task<UserProviderEntity?> FindByProviderKeyAsync(
        string provider,
        string providerUserId,
        CancellationToken cancellationToken) =>
        _context.UserProvider
            .Include(link => link.User)
            .FirstOrDefaultAsync(
                link => link.Provider == provider && link.ProviderUserId == providerUserId,
                cancellationToken);

    public Task<List<UserProviderEntity>> ListByUserAsync(Guid userId, CancellationToken cancellationToken) =>
        _context.UserProvider
            .Where(link => link.UserId == userId)
            .OrderBy(link => link.CreatedAt)
            .ToListAsync(cancellationToken);
}
