using System.Globalization;
using System.Linq.Expressions;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Infrastructure.Features.Ontology.Services;

/// <summary>
/// Pushes a System source's filters into SQL as a pre-filter. Only conditions that keep every row the evaluator keeps
/// are pushed (the evaluator re-applies all filters exactly): equality and membership on ids, text and enum names,
/// and time comparisons widened by a day on each side. Contains, numbers and anything else stay in memory.
/// </summary>
internal sealed class OntologySystemFilters<T>
{
    private readonly Dictionary<string, Func<IQueryable<T>, OntologySystemFilter, IQueryable<T>>> _fields = new(StringComparer.Ordinal);

    public OntologySystemFilters<T> Id(string name, Expression<Func<T, Guid>> field)
    {
        _fields[name] = (query, filter) => Members(filter) is { } values
            ? query.Where(In(field, values.Select(ParseGuid).OfType<Guid>().ToList()))
            : query;
        return this;
    }

    public OntologySystemFilters<T> NullableId(string name, Expression<Func<T, Guid?>> field)
    {
        _fields[name] = (query, filter) => Members(filter) is { } values
            ? query.Where(In(field, values.Select(ParseGuid).Where(value => value is not null).ToList()))
            : query;
        return this;
    }

    public OntologySystemFilters<T> Text(string name, Expression<Func<T, string?>> field)
    {
        _fields[name] = (query, filter) => Members(filter) is { } values ? query.Where(In(field, values.Cast<string?>().ToList())) : query;
        return this;
    }

    public OntologySystemFilters<T> Enum<TEnum>(string name, Expression<Func<T, TEnum>> field) where TEnum : struct, System.Enum
    {
        // Rows show the enum's name; a value that names no member matches nothing.
        _fields[name] = (query, filter) => Members(filter) is { } values
            ? query.Where(In(field, values.Select(value => System.Enum.TryParse<TEnum>(value, false, out var parsed) &&
                System.Enum.IsDefined(parsed) && parsed.ToString() == value ? parsed : (TEnum?)null).OfType<TEnum>().ToList()))
            : query;
        return this;
    }

    public OntologySystemFilters<T> Time(string name, Expression<Func<T, DateTime>> field)
    {
        _fields[name] = (query, filter) => TimeBounds(filter) is var (from, to)
            ? query.Where(Between(field, from, to))
            : query;
        return this;
    }

    public OntologySystemFilters<T> NullableTime(string name, Expression<Func<T, DateTime?>> field)
    {
        _fields[name] = (query, filter) => TimeBounds(filter) is var (from, to)
            ? query.Where(Between(field, from, to))
            : query;
        return this;
    }

    public IQueryable<T> Apply(IQueryable<T> query, IReadOnlyList<OntologySystemFilter> filters) =>
        filters.Aggregate(query, (current, filter) => _fields.TryGetValue(filter.Field, out var apply) ? apply(current, filter) : current);

    // Equals and In compare exact strings in the evaluator, so SQL equality keeps every row it keeps.
    private static IReadOnlyList<string>? Members(OntologySystemFilter filter) =>
        filter.Operator is OntologyFilterOperator.Equals or OntologyFilterOperator.In && filter.Values.Count > 0 ? filter.Values : null;

    private static Guid? ParseGuid(string value) => Guid.TryParse(value, out var id) ? id : null;

    // The evaluator compares ISO timestamps as text with date or timestamp values; a day of slack on each side keeps
    // every row it could match.
    private static (DateTime? From, DateTime? To)? TimeBounds(OntologySystemFilter filter)
    {
        if (filter.Values.Count == 0 || !DateTime.TryParse(filter.Values[0], CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
            return null;
        var day = DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
        return filter.Operator switch
        {
            OntologyFilterOperator.GreaterThan or OntologyFilterOperator.GreaterOrEqual => (day.AddDays(-1), null),
            OntologyFilterOperator.LessThan or OntologyFilterOperator.LessOrEqual => (null, day.AddDays(2)),
            OntologyFilterOperator.Equals => (day.AddDays(-1), day.AddDays(2)),
            _ => null
        };
    }

    private static Expression<Func<T, bool>> In<TValue>(Expression<Func<T, TValue>> field, List<TValue> values) =>
        Expression.Lambda<Func<T, bool>>(
            Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(TValue)], Expression.Constant(values), field.Body),
            field.Parameters);

    private static Expression<Func<T, bool>> Between<TValue>(Expression<Func<T, TValue>> field, DateTime? from, DateTime? to)
    {
        Expression body = Expression.Constant(true);
        if (from is { } lower)
            body = Expression.AndAlso(body, Expression.GreaterThanOrEqual(field.Body, Expression.Constant(lower, typeof(TValue))));
        if (to is { } upper)
            body = Expression.AndAlso(body, Expression.LessThan(field.Body, Expression.Constant(upper, typeof(TValue))));
        return Expression.Lambda<Func<T, bool>>(body, field.Parameters);
    }
}
