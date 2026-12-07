using Lumora.Core.Domain.Enums;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

/// <summary>
/// Object store queries. On PostgreSQL every filter, sort and aggregate runs in the database through parameterized
/// jsonb expressions (property names and values are parameters, never SQL text). Other providers (the in-memory
/// test database) evaluate the same query with <see cref="OntologyObjectEvaluator"/>.
/// </summary>
public sealed class OntologyObjectRepository(CoreDbContext context) : IOntologyObjectRepository
{
    public async Task<IReadOnlyList<OntologyObjectEntity>> QueryAsync(OntologyObjectQuery query, CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational())
        {
            var rows = await Scope(query).ToListAsync(cancellationToken);
            return OntologyObjectEvaluator.Apply(rows, row => row.Properties.RootElement, row => row.PrimaryKey, query).ToArray();
        }
        var sql = new SqlBuilder();
        sql.Append("SELECT o.* FROM \"OntologyObjects\" o WHERE ");
        Where(sql, query);
        if (query.Sort is { } sort)
            sql.Append(" ORDER BY ").Append(Value(sql, sort.Property, sort.Kind)).Append(sort.Descending ? " DESC" : " ASC")
                .Append(" NULLS LAST, o.\"PrimaryKey\" COLLATE \"C\"");
        else
        {
            if (query.AfterPrimaryKey is { } after) sql.Append(" AND o.\"PrimaryKey\" COLLATE \"C\" > ").Append(sql.Parameter(after));
            sql.Append(" ORDER BY o.\"PrimaryKey\" COLLATE \"C\"");
        }
        sql.Append(" LIMIT ").Append(sql.Parameter(query.Limit));
        return await context.OntologyObject.FromSql(sql.Build()).AsNoTracking().ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<OntologyAggregateRow>> AggregateAsync(
        OntologyObjectQuery query, OntologyAggregateFunction function, string? property, string? groupBy,
        CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational())
        {
            var rows = await Scope(query).Select(row => row.Properties).ToListAsync(cancellationToken);
            return OntologyObjectEvaluator.Aggregate(rows.Select(row => row.RootElement), query, function, property, groupBy);
        }
        var sql = new SqlBuilder();
        var group = groupBy is null ? "NULL::text" : $"(o.\"Properties\" ->> {sql.Parameter(groupBy)})";
        var number = property is null ? "NULL::numeric" : NumericValue(sql, property);
        var aggregate = function switch
        {
            OntologyAggregateFunction.Sum => $"SUM({number})",
            OntologyAggregateFunction.Average => $"AVG({number})",
            OntologyAggregateFunction.Min => $"MIN({number})",
            OntologyAggregateFunction.Max => $"MAX({number})",
            _ => "NULL::numeric"
        };
        sql.Append($"SELECT {group} AS \"Group\", COUNT(*)::bigint AS \"Count\", {aggregate} AS \"Value\" FROM \"OntologyObjects\" o WHERE ");
        Where(sql, query);
        if (groupBy is not null) sql.Append(" GROUP BY 1");
        // Positional ORDER BY cannot take a collation, so the group expression is repeated for the tie-break.
        sql.Append(function == OntologyAggregateFunction.Count
            ? $" ORDER BY COUNT(*) DESC, {group} COLLATE \"C\" LIMIT 50"
            : $" ORDER BY {aggregate} DESC NULLS LAST, {group} COLLATE \"C\" LIMIT 50");
        return await context.Database.SqlQuery<OntologyAggregateRow>(sql.Build()).ToListAsync(cancellationToken);
    }

    public Task<OntologyObjectEntity?> GetAsync(
        Guid tenantId, Guid packId, string objectType, string primaryKey, CancellationToken cancellationToken) =>
        context.OntologyObject.AsNoTracking().SingleOrDefaultAsync(item => item.TenantId == tenantId && item.PackId == packId &&
            item.ObjectType == objectType && item.PrimaryKey == primaryKey, cancellationToken);

    public async Task<IReadOnlyDictionary<string, int>> CountByTypeAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken) =>
        await context.OntologyObject.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.PackId == packId)
            .GroupBy(item => item.ObjectType)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.Key, item => item.Count, cancellationToken);

    public async Task<int> DeleteForPackAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken)
    {
        var query = context.OntologyObject.Where(item => item.TenantId == tenantId && item.PackId == packId);
        if (context.Database.IsRelational()) return await query.ExecuteDeleteAsync(cancellationToken);
        var rows = await query.ToListAsync(cancellationToken);
        context.OntologyObject.RemoveRange(rows);
        await context.SaveChangesAsync(cancellationToken);
        return rows.Count;
    }

    public async Task RunWithPackLockAsync(
        Guid tenantId, Guid packId, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational())
        {
            await work(cancellationToken);
            return;
        }
        await using var transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken)
            : null;
        await OntologyPackLocks.AcquireAsync(context, tenantId, packId, cancellationToken);
        await work(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task ReplaceForSourceAsync(
        Guid tenantId, Guid sourceFileId, IReadOnlyList<OntologyObjectEntity> objects, CancellationToken cancellationToken)
    {
        var relational = context.Database.IsRelational();
        // Joins the caller's transaction when there is one (re-applying edits happens in the same transaction).
        await using var transaction = relational && context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken)
            : null;
        if (relational)
            await context.OntologyObject.Where(item => item.TenantId == tenantId && item.SourceFileId == sourceFileId)
                .ExecuteDeleteAsync(cancellationToken);
        else
            context.OntologyObject.RemoveRange(await context.OntologyObject
                .Where(item => item.TenantId == tenantId && item.SourceFileId == sourceFileId).ToListAsync(cancellationToken));
        context.OntologyObject.AddRange(objects);
        await context.SaveChangesAsync(cancellationToken);
        // Large files are written in one transaction; tracked rows are released so the context stays small.
        foreach (var item in objects) context.Entry(item).State = EntityState.Detached;
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task ReplaceForTypeAsync(
        Guid tenantId, Guid packId, string objectType, IReadOnlyList<OntologyObjectEntity> objects, CancellationToken cancellationToken)
    {
        var relational = context.Database.IsRelational();
        await using var transaction = relational && context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var existing = context.OntologyObject.Where(item => item.TenantId == tenantId && item.PackId == packId && item.ObjectType == objectType);
        if (relational) await existing.ExecuteDeleteAsync(cancellationToken);
        else context.OntologyObject.RemoveRange(await existing.ToListAsync(cancellationToken));
        context.OntologyObject.AddRange(objects);
        await context.SaveChangesAsync(cancellationToken);
        foreach (var item in objects) context.Entry(item).State = EntityState.Detached;
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    private IQueryable<OntologyObjectEntity> Scope(OntologyObjectQuery query) =>
        context.OntologyObject.AsNoTracking().Where(item =>
            item.TenantId == query.TenantId && item.PackId == query.PackId && item.ObjectType == query.ObjectType);

    private static void Where(SqlBuilder sql, OntologyObjectQuery query)
    {
        sql.Append("o.\"TenantId\" = ").Append(sql.Parameter(query.TenantId))
            .Append(" AND o.\"PackId\" = ").Append(sql.Parameter(query.PackId))
            .Append(" AND o.\"ObjectType\" = ").Append(sql.Parameter(query.ObjectType));
        foreach (var filter in query.Filters)
            sql.Append(" AND (").Append(Predicate(sql, filter)).Append(')');
    }

    private static string Predicate(SqlBuilder sql, OntologyObjectFilter filter)
    {
        var text = $"(o.\"Properties\" ->> {sql.Parameter(filter.Property)})";
        if (filter.Operator == OntologyFilterOperator.IsNull) return $"{text} IS NULL";
        if (filter.Operator == OntologyFilterOperator.IsNotNull) return $"{text} IS NOT NULL";
        if (filter.Kind == OntologyValueKind.TextArray)
        {
            var array = $"(o.\"Properties\" -> {sql.Parameter(filter.Property)})";
            return filter.Operator switch
            {
                OntologyFilterOperator.Equals or OntologyFilterOperator.Contains => $"{array} @> jsonb_build_array({sql.Parameter(filter.Values[0])}::text)",
                OntologyFilterOperator.NotEquals => $"NOT COALESCE({array} @> jsonb_build_array({sql.Parameter(filter.Values[0])}::text), false)",
                OntologyFilterOperator.In => $"{array} ?| {sql.Parameter(filter.Values.ToArray())}",
                _ => "false"
            };
        }
        var value = filter.Kind == OntologyValueKind.Number ? NumericValue(sql, filter.Property) : text;
        string Operand(string raw) => filter.Kind == OntologyValueKind.Number
            ? sql.Parameter(decimal.Parse(raw, NumberStyles.Number, CultureInfo.InvariantCulture))
            : $"({sql.Parameter(raw)} COLLATE \"C\")";
        var compared = filter.Kind == OntologyValueKind.Number ? value : $"({value} COLLATE \"C\")";
        return filter.Operator switch
        {
            OntologyFilterOperator.Equals => $"{compared} = {Operand(filter.Values[0])}",
            OntologyFilterOperator.NotEquals => $"{compared} IS DISTINCT FROM {Operand(filter.Values[0])}",
            OntologyFilterOperator.GreaterThan => $"{compared} > {Operand(filter.Values[0])}",
            OntologyFilterOperator.GreaterOrEqual => $"{compared} >= {Operand(filter.Values[0])}",
            OntologyFilterOperator.LessThan => $"{compared} < {Operand(filter.Values[0])}",
            OntologyFilterOperator.LessOrEqual => $"{compared} <= {Operand(filter.Values[0])}",
            OntologyFilterOperator.Contains => $"{text} ILIKE {sql.Parameter("%" + EscapeLike(filter.Values[0]) + "%")} ESCAPE '\\'",
            OntologyFilterOperator.In => filter.Kind == OntologyValueKind.Number
                ? $"{value} = ANY({sql.Parameter(filter.Values.Select(item => decimal.Parse(item, NumberStyles.Number, CultureInfo.InvariantCulture)).ToArray())})"
                : $"{text} = ANY({sql.Parameter(filter.Values.ToArray())})",
            _ => "false"
        };
    }

    // Values that are not numbers compare as NULL instead of failing the query.
    private static string NumericValue(SqlBuilder sql, string property)
    {
        var key = sql.Parameter(property);
        return $"(CASE WHEN jsonb_typeof(o.\"Properties\" -> {key}) = 'number' THEN (o.\"Properties\" ->> {key})::numeric END)";
    }

    private static string Value(SqlBuilder sql, string property, OntologyValueKind kind) => kind == OntologyValueKind.Number
        ? NumericValue(sql, property)
        : $"((o.\"Properties\" ->> {sql.Parameter(property)}) COLLATE \"C\")";

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    // Collects SQL with {n} placeholders and their arguments; EF turns each argument into a DbParameter.
    private sealed class SqlBuilder
    {
        private readonly StringBuilder _sql = new();
        private readonly List<object> _arguments = [];

        public SqlBuilder Append(string text)
        {
            _sql.Append(text.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal)
                .Replace("\u0001", "{", StringComparison.Ordinal).Replace("\u0002", "}", StringComparison.Ordinal));
            return this;
        }

        public SqlBuilder Append(char text) => Append(text.ToString());

        public string Parameter(object value)
        {
            _arguments.Add(value);
            return $"\u0001{_arguments.Count - 1}\u0002";
        }

        public FormattableString Build() => FormattableStringFactory.Create(_sql.ToString(), [.. _arguments]);
    }
}

public sealed class OntologySourceFileRepository(CoreDbContext context) : IOntologySourceFileRepository
{
    public async Task<IReadOnlyList<OntologySourceFileEntity>> ListAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken) =>
        await context.OntologySourceFile.AsNoTracking()
            .Where(file => file.TenantId == tenantId && file.PackId == packId)
            .OrderBy(file => file.FileName).ToListAsync(cancellationToken);

    public Task<OntologySourceFileEntity?> GetAsync(Guid tenantId, Guid packId, Guid fileId, CancellationToken cancellationToken) =>
        context.OntologySourceFile.AsTracking().Include(file => file.File).SingleOrDefaultAsync(file =>
            file.TenantId == tenantId && file.PackId == packId && file.Id == fileId, cancellationToken);

    public async Task<OntologySourceFileEntity?> ClaimNextQueuedAsync(DateTime now, DateTime staleBefore, CancellationToken cancellationToken)
    {
        var candidate = await context.OntologySourceFile.AsNoTracking()
            .Where(file => file.Status == OntologySourceFileStatus.Queued ||
                file.Status == OntologySourceFileStatus.Indexing && file.UpdatedAt < staleBefore)
            .OrderBy(file => file.UpdatedAt).ThenBy(file => file.Id)
            .Select(file => new { file.Id, file.Status, file.UpdatedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (candidate is null) return null;
        if (context.Database.IsRelational())
        {
            // Conditional on the state that was read, so two workers never claim the same file.
            var claimed = await context.OntologySourceFile
                .Where(file => file.Id == candidate.Id && file.Status == candidate.Status && file.UpdatedAt == candidate.UpdatedAt)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(file => file.Status, OntologySourceFileStatus.Indexing)
                    .SetProperty(file => file.UpdatedAt, now), cancellationToken);
            if (claimed == 0) return null;
            return await context.OntologySourceFile.AsTracking().Include(file => file.File).SingleAsync(file => file.Id == candidate.Id, cancellationToken);
        }
        var tracked = await context.OntologySourceFile.AsTracking().Include(file => file.File).SingleAsync(file => file.Id == candidate.Id, cancellationToken);
        tracked.Status = OntologySourceFileStatus.Indexing;
        tracked.UpdatedAt = now;
        await context.SaveChangesAsync(cancellationToken);
        return tracked;
    }

    public Task<OntologySourceFileEntity?> GetByNameAsync(Guid tenantId, Guid packId, string fileName, CancellationToken cancellationToken) =>
        context.OntologySourceFile.AsTracking().Include(file => file.File).SingleOrDefaultAsync(file =>
            file.TenantId == tenantId && file.PackId == packId && file.FileName == fileName, cancellationToken);

    public void Add(OntologySourceFileEntity file) => context.OntologySourceFile.Add(file);

    public void Remove(OntologySourceFileEntity file) => context.OntologySourceFile.Remove(file);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}
