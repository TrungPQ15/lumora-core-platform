using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;

namespace Lumora.Core.Infrastructure.Persistence;

public class UnitOfWork : IUnitOfWork
{
    readonly CoreDbContext _context;

    public UnitOfWork(CoreDbContext context)
    {
        _context = context;
    }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        return _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IUnitOfWorkTransaction> BeginTransactionAsync(
        CancellationToken cancellationToken = default)
    {
        var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        return new EfCoreUnitOfWorkTransaction(transaction);
    }

    public async Task<IUnitOfWorkTransaction> BeginAuthorizationChangeAsync(CancellationToken cancellationToken = default)
    {
        var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            // Serialize every privilege-reducing workflow before checking the last recovery administrator.
            await _context.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock(61503, 1)", cancellationToken);
            return new EfCoreUnitOfWorkTransaction(transaction);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }
}

internal sealed class EfCoreUnitOfWorkTransaction(IDbContextTransaction transaction)
    : IUnitOfWorkTransaction
{
    public Task CommitAsync(CancellationToken cancellationToken = default) =>
        transaction.CommitAsync(cancellationToken);

    public ValueTask DisposeAsync() => transaction.DisposeAsync();
}