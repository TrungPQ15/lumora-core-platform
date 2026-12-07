using System.Linq.Expressions;

namespace Lumora.Core.Infrastructure.Extensions;

public static class QueryableExtensions
{
    public static IQueryable<T> ApplyFilter<T>(
        this IQueryable<T> query,
        Expression<Func<T, bool>>? predicate)
    {
        ArgumentNullException.ThrowIfNull(query);

        return predicate is null
            ? query
            : query.Where(predicate);
    }

    public static IQueryable<T> ApplyOrderBy<T, TKey>(
        this IQueryable<T> query,
        Expression<Func<T, TKey>>? orderBy,
        bool descending = false)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (orderBy is null)
        {
            return query;
        }

        return descending
            ? query.OrderByDescending(orderBy)
            : query.OrderBy(orderBy);
    }

    public static IQueryable<T> ApplyPaging<T>(
        this IQueryable<T> query,
        int page,
        int pageSize)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (page < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(page));
        }

        if (pageSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        }

        return query
            .Skip((page - 1) * pageSize)
            .Take(pageSize);
    }
}