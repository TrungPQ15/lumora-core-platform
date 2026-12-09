using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Engine;

/// <summary>
/// Phase 23 (P23-D1, P23-D2): databases that Sql bindings read, from configuration ("OntologyDatabases:{name}"). Connection
/// strings never come from a form or the database; the pages only show names and descriptions.
/// </summary>
public sealed class OntologyDatabaseOptions
{
    public const string SectionName = "OntologyDatabases";

    public Dictionary<string, OntologyDatabaseOption> Databases { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The product's own database ("app", which Core's system packs read) is always shared. Without its own read-only
    /// login it falls back to the product's connection string: every read still runs in a READ ONLY transaction, and only
    /// queries that ship with the code read a shared database.
    /// </summary>
    public void UseProductDatabase(string appDatabaseName, string? productConnectionString)
    {
        if (!Databases.TryGetValue(appDatabaseName, out var app))
        {
            if (string.IsNullOrWhiteSpace(productConnectionString)) return;
            Databases[appDatabaseName] = app = new OntologyDatabaseOption();
        }
        app.Shared = true;
        if (!app.IsConfigured) app.ConnectionString = productConnectionString;
    }
}

public sealed class OntologyDatabaseOption
{
    public string? ConnectionString { get; set; }
    // The product's own database, where every tenant's rows live: only system packs read it, always filtered by tenant.
    public bool Shared { get; set; }
    // The tenants that may bind and read this database (not used for a shared database).
    public List<Guid> TenantIds { get; set; } = [];
    public string? Description { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ConnectionString);
}

public sealed record OntologyDatabase(string Name, string ConnectionString, bool Shared, string? Description);

public sealed record OntologyDatabaseSummary(string Name, string? Description);

/// <summary>Which databases a tenant may read (P23-D2.5 and D2.6).</summary>
public interface IOntologyDatabaseCatalog
{
    IReadOnlyList<OntologyDatabaseSummary> ListFor(Guid tenantId);

    // systemPack: whether the reading pack ships with the code (only those may read a shared database).
    Result<OntologyDatabase> Resolve(Guid tenantId, string name, bool systemPack);
}

public sealed class OntologyDatabaseCatalog(Microsoft.Extensions.Options.IOptions<OntologyDatabaseOptions> options) : IOntologyDatabaseCatalog
{
    public IReadOnlyList<OntologyDatabaseSummary> ListFor(Guid tenantId) => options.Value.Databases
        .Where(pair => pair.Value.IsConfigured && !pair.Value.Shared && pair.Value.TenantIds.Contains(tenantId))
        .Select(pair => new OntologyDatabaseSummary(pair.Key, pair.Value.Description))
        .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    public Result<OntologyDatabase> Resolve(Guid tenantId, string name, bool systemPack)
    {
        if (!options.Value.Databases.TryGetValue(name, out var option) || !option.IsConfigured ||
            (option.Shared ? !systemPack : !option.TenantIds.Contains(tenantId)))
            return Result<OntologyDatabase>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_DATABASE_UNAVAILABLE", $"The database '{name}' is not available to this organization. Ask an administrator to configure it.", ("database", name)));
        return Result<OntologyDatabase>.Success(new OntologyDatabase(name, option.ConnectionString!, option.Shared, option.Description));
    }
}

/// <summary>Checks a mapping query before it is saved or run (P23-D2.2): one read-only statement.</summary>
public static partial class OntologySqlQueryCheck
{
    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "insert", "update", "delete", "merge", "drop", "alter", "create", "truncate", "grant", "revoke", "copy", "call",
        "do", "execute", "prepare", "vacuum", "lock", "listen", "notify", "set", "reset", "begin", "commit", "rollback",
        "savepoint", "discard", "into", "set_config", "dblink", "dblink_exec", "lo_import", "lo_export", "query_to_xml"
    };

    // Null when the query may be used; otherwise the reason.
    public static string? Check(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return "The query is empty.";
        if (query.Length > OntologyLimits.MaxSqlQueryLength) return $"The query is longer than {OntologyLimits.MaxSqlQueryLength} characters.";
        if (query.Contains('\0')) return "The query contains a null character.";
        // Words outside string literals and quoted names.
        var code = Literal().Replace(query, " ");
        if (code.Contains("--", StringComparison.Ordinal) || code.Contains("/*", StringComparison.Ordinal)) return "Comments are not allowed in a mapping query.";
        if (code.Contains('$')) return "Dollar-quoted text and parameters are not allowed in a mapping query.";
        if (code.TrimEnd().TrimEnd(';').Contains(';')) return "A mapping query is one statement.";
        var words = Word().Matches(code).Select(match => match.Value).ToArray();
        if (words.Length == 0 || !(words[0].Equals("select", StringComparison.OrdinalIgnoreCase) || words[0].Equals("with", StringComparison.OrdinalIgnoreCase)))
            return "A mapping query starts with SELECT or WITH.";
        if (words.FirstOrDefault(Forbidden.Contains) is { } word) return $"'{word.ToUpperInvariant()}' is not allowed in a mapping query.";
        if (words.FirstOrDefault(item => item.StartsWith("pg_", StringComparison.OrdinalIgnoreCase)) is { } function)
            return $"'{function}' is not allowed in a mapping query.";
        return null;
    }

    [GeneratedRegex("'(?:[^']|'')*'|\"(?:[^\"]|\"\")*\"")]
    private static partial Regex Literal();

    [GeneratedRegex("[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Word();
}

/// <summary>A composed read: parameterized SQL and the properties its value columns hold (column "k" is the key).</summary>
public sealed record OntologySqlCommand(string Sql, IReadOnlyList<KeyValuePair<string, string>> Parameters, IReadOnlyList<string> Properties,
    bool IsAggregate);

/// <summary>
/// Builds the SQL for one objects.query over a Sql binding (P23-D1). Names come only from the published binding; every value
/// the caller gives becomes a parameter. The mapping's first query is s0; the others are joined on the key columns.
/// </summary>
public static class OntologySqlComposer
{
    public const int MaxGroups = 50;

    public static Result<OntologySqlCommand> Compose(ObjectTypeDefinition type, DatasourceBindingDefinition binding,
        IReadOnlyDictionary<string, OntologyValueKind> kinds, OntologyObjectQuery query, Guid? tenantId,
        (OntologyAggregateFunction Function, string? Property, string? GroupBy)? aggregate)
    {
        var sources = binding.SqlSources ?? [];
        if (sources.Count == 0) return Fail($"'{type.ApiName}' has no mapping query.");
        foreach (var source in sources)
            if (OntologySqlQueryCheck.Check(source.Query) is { } problem) return Fail($"The mapping query {source.Name} of '{type.ApiName}': {problem}");

        var parameters = new List<KeyValuePair<string, string>>();
        string Parameter(string value)
        {
            var name = "p" + parameters.Count.ToString(CultureInfo.InvariantCulture);
            parameters.Add(new(name, value));
            return "@" + name;
        }

        string? AliasOf(string? sourceName)
        {
            if (sourceName is null) return "s0";
            for (var index = 0; index < sources.Count; index++)
                if (sources[index].Name == sourceName) return "s" + index.ToString(CultureInfo.InvariantCulture);
            return null;
        }

        // Each mapped property becomes column p{i} of the inner select.
        var properties = new List<string>();
        var inner = new StringBuilder("SELECT ");
        var key = ColumnExpression(binding.PrimaryKeyField, "s0");
        inner.Append('(').Append(key).Append(")::text AS \"k\"");
        var columns = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var mapping in binding.Mappings ?? [])
        {
            if (columns.ContainsKey(mapping.Property)) continue;
            var alias = AliasOf(mapping.SourceName);
            if (alias is null) return Fail($"The mapping of '{type.ApiName}.{mapping.Property}' names an unknown query.");
            var column = "p" + properties.Count.ToString(CultureInfo.InvariantCulture);
            inner.Append(", ").Append(ColumnExpression(mapping.SourceField, alias)).Append(" AS \"").Append(column).Append('"');
            properties.Add(mapping.Property);
            columns[mapping.Property] = column;
        }
        inner.Append(" FROM (").Append(sources[0].Query.Trim().TrimEnd(';')).Append(") AS s0");
        for (var index = 1; index < sources.Count; index++)
        {
            var source = sources[index];
            var alias = "s" + index.ToString(CultureInfo.InvariantCulture);
            var keys = source.KeyColumns ?? [];
            var firstKeys = sources[0].KeyColumns ?? [];
            if (keys.Count == 0 || keys.Count != firstKeys.Count) return Fail($"The mapping query {source.Name} of '{type.ApiName}' has other key columns than the first.");
            inner.Append(" LEFT JOIN (").Append(source.Query.Trim().TrimEnd(';')).Append(") AS ").Append(alias).Append(" ON ");
            inner.AppendJoin(" AND ", keys.Select((column, at) => $"s0.{Quote(firstKeys[at])} = {alias}.{Quote(column)}"));
        }
        if (tenantId is { } tenant)
        {
            if (string.IsNullOrWhiteSpace(binding.TenantField)) return Fail($"'{type.ApiName}' reads a shared database but names no tenant column.");
            inner.Append(" WHERE (s0.").Append(Quote(binding.TenantField)).Append(")::text = ").Append(Parameter(tenant.ToString()));
        }

        var where = new List<string>();
        foreach (var filter in query.Filters)
        {
            if (!columns.TryGetValue(filter.Property, out var column)) return Fail($"'{type.ApiName}.{filter.Property}' has no column in the mapping.");
            var condition = Condition($"o.\"{column}\"", filter, Parameter);
            if (condition is null) return Fail($"{filter.Operator} does not apply to '{filter.Property}'.");
            where.Add(condition);
        }

        var sql = new StringBuilder();
        if (aggregate is { } summary)
        {
            string? value = null;
            if (summary.Function != OntologyAggregateFunction.Count)
            {
                if (summary.Property is null || !columns.TryGetValue(summary.Property, out var valueColumn))
                    return Fail($"'{summary.Property}' has no column in the mapping.");
                value = $"o.\"{valueColumn}\"";
            }
            string? group = null;
            if (summary.GroupBy is { } groupBy)
            {
                if (!columns.TryGetValue(groupBy, out var groupColumn)) return Fail($"'{groupBy}' has no column in the mapping.");
                group = $"(o.\"{groupColumn}\")::text";
            }
            var function = summary.Function switch
            {
                OntologyAggregateFunction.Sum => $"sum(({value})::numeric)",
                OntologyAggregateFunction.Average => $"avg(({value})::numeric)",
                OntologyAggregateFunction.Min => $"min(({value})::numeric)",
                OntologyAggregateFunction.Max => $"max(({value})::numeric)",
                _ => "NULL::numeric"
            };
            sql.Append("SELECT ").Append(group ?? "NULL::text").Append(" AS \"g\", count(*) AS \"c\", ").Append(function).Append(" AS \"v\" FROM (")
                .Append(inner).Append(") AS o");
            if (where.Count > 0) sql.Append(" WHERE ").AppendJoin(" AND ", where);
            if (group is not null) sql.Append(" GROUP BY 1 ORDER BY 2 DESC, 1 LIMIT ").Append(MaxGroups.ToString(CultureInfo.InvariantCulture));
            return Result<OntologySqlCommand>.Success(new OntologySqlCommand(sql.ToString(), parameters, ["g", "c", "v"], true));
        }

        if (query.AfterPrimaryKey is { } after && query.Sort is null) where.Add($"o.\"k\" > {Parameter(after)}");
        sql.Append("SELECT o.\"k\"");
        foreach (var column in properties.Select((_, index) => "p" + index.ToString(CultureInfo.InvariantCulture)))
            sql.Append(", o.\"").Append(column).Append('"');
        sql.Append(" FROM (").Append(inner).Append(") AS o");
        if (where.Count > 0) sql.Append(" WHERE ").AppendJoin(" AND ", where);
        if (query.Sort is { } sort)
        {
            if (!columns.TryGetValue(sort.Property, out var sortColumn)) return Fail($"'{sort.Property}' has no column in the mapping.");
            sql.Append(" ORDER BY ").Append(Typed($"o.\"{sortColumn}\"", sort.Kind)).Append(sort.Descending ? " DESC NULLS LAST" : " ASC NULLS LAST")
                .Append(", o.\"k\"");
        }
        else sql.Append(" ORDER BY o.\"k\"");
        sql.Append(" LIMIT ").Append(Math.Clamp(query.Limit, 1, 1000).ToString(CultureInfo.InvariantCulture));
        return Result<OntologySqlCommand>.Success(new OntologySqlCommand(sql.ToString(), parameters, properties, false));
    }

    // A column of a query, or "a/b" for a composite key joined with '/' (Phase 12).
    private static string ColumnExpression(string field, string alias) =>
        field.Contains('/', StringComparison.Ordinal)
            ? "concat_ws('/', " + string.Join(", ", field.Split('/').Select(part => $"({alias}.{Quote(part)})::text")) + ")"
            : $"{alias}.{Quote(field)}";

    public static string Quote(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string Typed(string expression, OntologyValueKind kind) => kind switch
    {
        OntologyValueKind.Number => $"({expression})::numeric",
        OntologyValueKind.Boolean => $"({expression})::boolean",
        OntologyValueKind.Date => $"({expression})::timestamptz",
        _ => $"({expression})::text"
    };

    private static string TypedParameter(string parameter, OntologyValueKind kind) => kind switch
    {
        OntologyValueKind.Number => $"{parameter}::numeric",
        OntologyValueKind.Boolean => $"{parameter}::boolean",
        OntologyValueKind.Date => $"{parameter}::timestamptz",
        _ => $"{parameter}::text"
    };

    private static string? Condition(string column, OntologyObjectFilter filter, Func<string, string> parameter)
    {
        var kind = filter.Kind == OntologyValueKind.TextArray ? OntologyValueKind.Text : filter.Kind;
        var left = Typed(column, kind);
        string Value(int index) => TypedParameter(parameter(filter.Values[index]), kind);
        return filter.Operator switch
        {
            OntologyFilterOperator.IsNull => $"{column} IS NULL",
            OntologyFilterOperator.IsNotNull => $"{column} IS NOT NULL",
            _ when filter.Values.Count == 0 => null,
            OntologyFilterOperator.Equals => $"{left} = {Value(0)}",
            OntologyFilterOperator.NotEquals => $"{left} IS DISTINCT FROM {Value(0)}",
            OntologyFilterOperator.GreaterThan => $"{left} > {Value(0)}",
            OntologyFilterOperator.GreaterOrEqual => $"{left} >= {Value(0)}",
            OntologyFilterOperator.LessThan => $"{left} < {Value(0)}",
            OntologyFilterOperator.LessOrEqual => $"{left} <= {Value(0)}",
            OntologyFilterOperator.Contains when kind == OntologyValueKind.Text =>
                $"{left} ILIKE '%' || {parameter(EscapeLike(filter.Values[0]))} || '%' ESCAPE '\\'",
            OntologyFilterOperator.In => $"{left} IN (" + string.Join(", ", filter.Values.Select((_, index) => Value(index))) + ")",
            _ => null
        };
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    // A database value as the stored JSON shape of the property (numbers, booleans, ISO dates, text).
    public static JsonNode? ToJson(object? value, PropertyDefinition? property, OntologyModel model)
    {
        if (value is null or DBNull) return null;
        var baseType = property is null ? OntologyBaseType.String : OntologyValues.BaseTypeOf(property, model);
        switch (value)
        {
            case bool flag: return JsonValue.Create(flag);
            case DateTime date:
                var utc = date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : DateTime.SpecifyKind(date, DateTimeKind.Utc);
                return JsonValue.Create(baseType == OntologyBaseType.Date
                    ? utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            case DateTimeOffset offset:
                return JsonValue.Create(baseType == OntologyBaseType.Date
                    ? offset.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : offset.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            case DateOnly day: return JsonValue.Create(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            case byte or short or int or long or sbyte or ushort or uint or ulong:
                return JsonValue.Create(Convert.ToInt64(value, CultureInfo.InvariantCulture));
            case float or double or decimal:
                return JsonValue.Create(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
            case string text when baseType is OntologyBaseType.Json:
                try { return JsonNode.Parse(text); } catch (JsonException) { return JsonValue.Create(text); }
            case Array items when property?.IsArray == true:
                var array = new JsonArray();
                foreach (var item in items) array.Add(ToJson(item, property with { IsArray = false }, model));
                return array;
            default:
                var converted = Convert.ToString(value, CultureInfo.InvariantCulture);
                if (converted is null) return null;
                if (baseType is OntologyBaseType.Integer or OntologyBaseType.Long or OntologyBaseType.Decimal &&
                    decimal.TryParse(converted, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
                    return JsonValue.Create(number);
                return JsonValue.Create(converted);
        }
    }

    // Mapping diagnostics for the ontology's author: one code, the English detail as a value.
    private static Result<OntologySqlCommand> Fail(string message) =>
        Result<OntologySqlCommand>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_MAPPING_INVALID", message, ("detail", message)));
}

/// <summary>Database schema, for generating a pack (P23-D3).</summary>
public sealed record OntologyDatabaseColumn(string Name, string DataType, bool IsNullable);

public sealed record OntologyDatabaseForeignKey(string Column, string TargetSchema, string TargetTable, string TargetColumn);

public sealed record OntologyDatabaseTable(string Schema, string Name, IReadOnlyList<OntologyDatabaseColumn> Columns,
    IReadOnlyList<string> PrimaryKey, IReadOnlyList<OntologyDatabaseForeignKey> ForeignKeys);

/// <summary>Runs composed reads in a read-only transaction with a statement timeout (P23-D2.3). Implemented with Npgsql.</summary>
public interface IOntologySqlReader
{
    public const int MaxRows = 2_000;
    public const int TimeoutMilliseconds = 5_000;

    Task<Result<IReadOnlyList<object?[]>>> ReadAsync(OntologyDatabase database, OntologySqlCommand command, CancellationToken cancellationToken);

    // The column names a mapping query returns (it runs with LIMIT 0), or the database's error.
    Task<Result<IReadOnlyList<string>>> ProbeAsync(OntologyDatabase database, string query, CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<OntologyDatabaseTable>>> ReadSchemaAsync(OntologyDatabase database, CancellationToken cancellationToken);
}
