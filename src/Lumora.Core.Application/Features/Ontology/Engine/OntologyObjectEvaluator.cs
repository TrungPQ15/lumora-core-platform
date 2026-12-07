using System.Globalization;
using System.Text.Json;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Engine;

/// <summary>
/// The reference semantics of object queries, evaluated in memory: System adapters use it over their scoped rows,
/// and the PostgreSQL pushdown is tested against the same cases. Null never matches a comparison.
/// </summary>
public static class OntologyObjectEvaluator
{
    public static bool Matches(JsonElement properties, OntologyObjectFilter filter)
    {
        var present = properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(filter.Property, out var raw) &&
            raw.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
        if (filter.Operator == OntologyFilterOperator.IsNull) return !present;
        if (filter.Operator == OntologyFilterOperator.IsNotNull) return present;
        if (filter.Operator == OntologyFilterOperator.NotEquals && !present) return true;
        if (!present) return false;
        var value = properties.GetProperty(filter.Property);

        if (filter.Kind == OntologyValueKind.TextArray)
        {
            var items = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().Select(OntologyValues.Text).ToArray() : [];
            return filter.Operator switch
            {
                OntologyFilterOperator.Equals or OntologyFilterOperator.Contains => items.Contains(filter.Values[0], StringComparer.Ordinal),
                OntologyFilterOperator.NotEquals => !items.Contains(filter.Values[0], StringComparer.Ordinal),
                OntologyFilterOperator.In => filter.Values.Any(candidate => items.Contains(candidate, StringComparer.Ordinal)),
                _ => false
            };
        }

        var text = OntologyValues.Text(value);
        if (text is null) return filter.Operator == OntologyFilterOperator.NotEquals;
        int Compare(string other) => filter.Kind == OntologyValueKind.Number
            ? decimal.Parse(text, CultureInfo.InvariantCulture).CompareTo(decimal.Parse(other, CultureInfo.InvariantCulture))
            : string.CompareOrdinal(text, other);
        if (filter.Kind == OntologyValueKind.Number && !decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
            return filter.Operator == OntologyFilterOperator.NotEquals;
        return filter.Operator switch
        {
            OntologyFilterOperator.Equals => Compare(filter.Values[0]) == 0,
            OntologyFilterOperator.NotEquals => Compare(filter.Values[0]) != 0,
            OntologyFilterOperator.GreaterThan => Compare(filter.Values[0]) > 0,
            OntologyFilterOperator.GreaterOrEqual => Compare(filter.Values[0]) >= 0,
            OntologyFilterOperator.LessThan => Compare(filter.Values[0]) < 0,
            OntologyFilterOperator.LessOrEqual => Compare(filter.Values[0]) <= 0,
            OntologyFilterOperator.Contains => text.Contains(filter.Values[0], StringComparison.OrdinalIgnoreCase),
            OntologyFilterOperator.In => filter.Values.Any(candidate => Compare(candidate) == 0),
            _ => false
        };
    }

    public static IEnumerable<T> Apply<T>(
        IEnumerable<T> rows, Func<T, JsonElement> properties, Func<T, string> primaryKey, OntologyObjectQuery query)
    {
        var filtered = rows.Where(row => query.Filters.All(filter => Matches(properties(row), filter)));
        if (query.Sort is null)
        {
            var ordered = filtered.OrderBy(primaryKey, StringComparer.Ordinal).AsEnumerable();
            if (query.AfterPrimaryKey is { } after) ordered = ordered.Where(row => string.CompareOrdinal(primaryKey(row), after) > 0);
            return ordered.Take(query.Limit);
        }
        var sort = query.Sort;
        var keyed = filtered.Select(row => (Row: row, Key: SortKey(properties(row), sort))).ToArray();
        var withValue = keyed.Where(item => item.Key is not null);
        var sorted = sort.Descending
            ? withValue.OrderByDescending(item => item.Key, SortComparer.For(sort.Kind)).ThenBy(item => primaryKey(item.Row), StringComparer.Ordinal)
            : withValue.OrderBy(item => item.Key, SortComparer.For(sort.Kind)).ThenBy(item => primaryKey(item.Row), StringComparer.Ordinal);
        // NULLS LAST, as in PostgreSQL.
        return sorted.Concat(keyed.Where(item => item.Key is null).OrderBy(item => primaryKey(item.Row), StringComparer.Ordinal))
            .Select(item => item.Row).Take(query.Limit);
    }

    public static IReadOnlyList<OntologyAggregateRow> Aggregate(
        IEnumerable<JsonElement> rows, OntologyObjectQuery query, OntologyAggregateFunction function, string? property, string? groupBy)
    {
        var matching = rows.Where(row => query.Filters.All(filter => Matches(row, filter)));
        var groups = groupBy is null
            ? [new Grouping(null, matching.ToArray())]
            : matching.GroupBy(row => row.TryGetProperty(groupBy, out var value) ? OntologyValues.Text(value) : null)
                .Select(group => new Grouping(group.Key, group.ToArray())).ToArray();
        var result = groups.Select(group =>
        {
            var numbers = property is null ? [] : group.Rows
                .Select(row => row.TryGetProperty(property, out var value) ? OntologyValues.Text(value) : null)
                .Where(text => text is not null && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
                .Select(text => decimal.Parse(text!, CultureInfo.InvariantCulture)).ToArray();
            decimal? value = function switch
            {
                OntologyAggregateFunction.Count => null,
                OntologyAggregateFunction.Sum => numbers.Length == 0 ? null : numbers.Sum(),
                OntologyAggregateFunction.Average => numbers.Length == 0 ? null : numbers.Average(),
                OntologyAggregateFunction.Min => numbers.Length == 0 ? null : numbers.Min(),
                OntologyAggregateFunction.Max => numbers.Length == 0 ? null : numbers.Max(),
                _ => null
            };
            return new OntologyAggregateRow(group.Key, group.Rows.Length, value);
        });
        return (function == OntologyAggregateFunction.Count
                ? result.OrderByDescending(row => row.Count)
                : result.OrderByDescending(row => row.Value ?? decimal.MinValue))
            .ThenBy(row => row.Group, StringComparer.Ordinal)
            .Take(50).ToArray();
    }

    private sealed record Grouping(string? Key, JsonElement[] Rows);

    private static string? SortKey(JsonElement properties, OntologyObjectSort sort) =>
        properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(sort.Property, out var value) ? OntologyValues.Text(value) : null;

    private sealed class SortComparer(OntologyValueKind kind) : IComparer<string?>
    {
        public static SortComparer For(OntologyValueKind kind) => new(kind);

        public int Compare(string? left, string? right)
        {
            if (kind == OntologyValueKind.Number &&
                decimal.TryParse(left, NumberStyles.Number, CultureInfo.InvariantCulture, out var a) &&
                decimal.TryParse(right, NumberStyles.Number, CultureInfo.InvariantCulture, out var b))
                return a.CompareTo(b);
            return string.CompareOrdinal(left, right);
        }
    }
}
