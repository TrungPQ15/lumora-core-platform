using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Extensions;

namespace Lumora.Core.Infrastructure.Repositories;

public class BaseRepository<T> : IRepository<T> where T : class
{
    protected readonly CoreDbContext _context;
    protected readonly DbSet<T> _dbSet;

    public BaseRepository(CoreDbContext context)
    {
        _context = context;
        _dbSet = context.Set<T>();
    }

    public async Task AddAsync(T entity, CancellationToken cancellationToken = default)
    {
        await _dbSet.AddAsync(entity, cancellationToken);
    }

    public void Update(T entity)
    {
        _dbSet.Update(entity);
    }

    public void Delete(T entity)
    {
        _dbSet.Remove(entity);
    }

    public async Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _dbSet.FindAsync([id], cancellationToken);
    }

    public async Task<List<T>> ListAsync(CancellationToken cancellationToken = default)
    {
        return await _dbSet.ToListAsync(cancellationToken);
    }

    public async Task<List<T>> ListPaginationAsync(
        int page,
        int perItemInPage,
        Expression<Func<T, bool>>? whereClause,
        Expression<Func<T, object>>? orderByClause,
        CancellationToken cancellationToken = default)
    {
        IQueryable<T> queryable = _dbSet;

        if (whereClause is not null)
        {
            queryable = queryable.Where(whereClause);
        }

        if (orderByClause is not null)
        {
            queryable = queryable.OrderBy(orderByClause);
        }

        // queryable.aver

        return await queryable
            .Skip((page - 1) * perItemInPage)
            .Take(perItemInPage)
            .ToListAsync(cancellationToken);
    }

    public async Task<int> CountAsync(
        Expression<Func<T, bool>>? whereClause = null,
        CancellationToken cancellationToken = default)
    {
        IQueryable<T> queryable = _dbSet;

        if (whereClause is not null)
        {
            queryable = queryable.Where(whereClause);
        }

        return await queryable.CountAsync(cancellationToken);
    }
}