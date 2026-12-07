using System.Linq.Expressions;

namespace Lumora.Core.Domain.Interfaces;

public interface IRepository<T> where T : class
{
    Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<List<T>> ListPaginationAsync(int page, int pageSize, Expression<Func<T, bool>>? whereClause, Expression<Func<T, object>>? orderByClause, CancellationToken cancellationToken);
    Task<List<T>> ListAsync(CancellationToken cancellationToken);
    Task AddAsync(T entity, CancellationToken cancellationToken);
    void Update(T entity);
    void Delete(T entity);
    Task<int> CountAsync(Expression<Func<T, bool>>? whereClause, CancellationToken cancellationToken);
}