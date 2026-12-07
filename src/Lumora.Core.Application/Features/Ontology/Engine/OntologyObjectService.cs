using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Engine;

public interface IOntologyObjectService
{
    // For apps: the latest published version; the caller needs Viewer on the pack's workspace.
    Task<Result<ObjectQueryResponse>> QueryAsync(
        Guid tenantId, Guid userId, Guid packId, ObjectQueryRequest request, CancellationToken cancellationToken);

    Task<Result<ObjectRowResponse>> GetAsync(
        Guid tenantId, Guid userId, Guid packId, string objectType, string primaryKey, CancellationToken cancellationToken);

    // For the agent runtime: the agent's scoped version, read on behalf of the invoking user.
    Task<Result<ObjectQueryResponse>> QueryInScopeAsync(
        OntologyObjectScope scope, Guid userId, ObjectQueryRequest request, int maxLimit, CancellationToken cancellationToken);

    // The latest published version's policies for this caller, for stored snapshots of the given objects; null when it
    // has none.
    Task<OntologySnapshotMask?> SnapshotMaskAsync(Guid tenantId, Guid userId, OntologyPackEntity pack,
        IReadOnlyCollection<(string Type, string Key)> snapshotObjects, CancellationToken cancellationToken);
}

/// <summary>
/// The Ontology Engine's read path. Every request is checked against the pack version's definitions (types,
/// properties, operators, value types) before it reaches a backing source, and data access is checked for the
/// caller: workspace Viewer for File and Native types, the adapter's own rules for System types.
/// </summary>
public sealed class OntologyObjectService(
    IOntologyPackRepository packs,
    IOntologyObjectRepository objects,
    IOntologyAccessService workspaceAccess,
    IEnumerable<IOntologySystemSource> systemSources,
    IOntologyCallerResolver callers,
    IOntologyModelComposer? composer = null,
    IOntologyDatabaseCatalog? databases = null,
    IOntologySqlReader? sqlReader = null) : IOntologyObjectService
{
    private readonly IOntologyModelComposer _composer = composer ?? new OntologyModelComposer(packs);

    public const int DefaultLimit = 20;
    public const int MaxLimit = 100;
    public const int MaxSystemRows = 2_000;
    public const int MaxInValues = 50;

    public async Task<Result<ObjectQueryResponse>> QueryAsync(
        Guid tenantId, Guid userId, Guid packId, ObjectQueryRequest request, CancellationToken cancellationToken)
    {
        var scope = await LatestScopeAsync(tenantId, userId, packId, cancellationToken);
        return scope.IsSuccess
            ? await QueryInScopeAsync(scope.Value!, userId, request, MaxLimit, cancellationToken)
            : Result<ObjectQueryResponse>.Failure(scope.Error!);
    }

    public async Task<Result<ObjectRowResponse>> GetAsync(
        Guid tenantId, Guid userId, Guid packId, string objectType, string primaryKey, CancellationToken cancellationToken)
    {
        var scope = await LatestScopeAsync(tenantId, userId, packId, cancellationToken);
        if (!scope.IsSuccess) return Result<ObjectRowResponse>.Failure(scope.Error!);
        var type = scope.Value!.Model.ObjectTypes.FirstOrDefault(item => item.ApiName == objectType);
        if (type is null) return Result<ObjectRowResponse>.Failure(UnknownType(scope.Value.Model, objectType));
        var result = await QueryInScopeAsync(scope.Value, userId, new ObjectQueryRequest(objectType,
            [new ObjectFilterRequest(type.PrimaryKeyProperty, OntologyFilterOperator.Equals, JsonSerializer.SerializeToElement(primaryKey))],
            Limit: 1), 1, cancellationToken);
        if (!result.IsSuccess) return Result<ObjectRowResponse>.Failure(result.Error!);
        return result.Value!.Objects.FirstOrDefault() is { } row
            ? Result<ObjectRowResponse>.Success(row)
            : Result<ObjectRowResponse>.Failure(OntologyEngineErrors.ObjectNotFound);
    }

    // Object security policies (P8-D2) apply here, so every reader (object browser, objects.query, links, action parameter
    // lookups) gets the same rows and properties. The caller is read once per request, only when the version has policies.
    public async Task<Result<ObjectQueryResponse>> QueryInScopeAsync(
        OntologyObjectScope scope, Guid userId, ObjectQueryRequest request, int maxLimit, CancellationToken cancellationToken)
    {
        var caller = OntologyObjectSecurity.HasPolicies(scope.Model)
            ? await callers.ResolveAsync(scope.TenantId, userId, scope.PackId, cancellationToken)
            : null;
        return await QueryAsync(scope, userId, caller, request, maxLimit, cancellationToken);
    }

    private async Task<Result<ObjectQueryResponse>> QueryAsync(
        OntologyObjectScope scope, Guid userId, OntologyCaller? caller, ObjectQueryRequest request, int maxLimit,
        CancellationToken cancellationToken)
    {
        var model = scope.Model;
        if (model.InterfaceList.FirstOrDefault(item => item.ApiName == request.ObjectType) is { } shared)
            return await QueryInterfaceAsync(scope, userId, caller, shared, request, maxLimit, cancellationToken);
        var type = model.ObjectTypes.FirstOrDefault(item => item.ApiName == request.ObjectType);
        if (type is null) return Failure(UnknownType(model, request.ObjectType));
        var filters = new List<OntologyObjectFilter>();

        if (request.Traverse is { } traverse)
        {
            var target = await TraverseAsync(scope, userId, caller, type, traverse, maxLimit, cancellationToken);
            if (!target.IsSuccess) return Failure(target.Error!);
            type = target.Value.Type;
            filters.Add(target.Value.Filter);
        }

        var binding = model.Datasources.FirstOrDefault(item => item.ObjectType == type.ApiName);
        if (binding is null)
            return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_TYPE_NOT_BOUND", $"'{type.ApiName}' has no datasource binding, so its objects cannot be read.", ("objectType", type.ApiName)));
        var kinds = OntologyValues.KindsOf(type, model);
        // An imported type is read with the caller's role on the pack it comes from (Phase 23).
        var typePack = scope.PackOf(type.ApiName);
        if (typePack != scope.PackId && type.Security is not null)
            caller = await callers.ResolveAsync(scope.TenantId, userId, typePack, cancellationToken);
        var hidden = OntologyObjectSecurity.HiddenProperties(type, caller);
        // A restricted property cannot be used to select, order or summarize objects: the answer would reveal its values.
        if (UsedProperties(request).FirstOrDefault(hidden.Contains) is { } restricted)
            return Failure(OntologyEngineErrors.PropertyRestricted(type.ApiName, restricted));
        if (caller is not null)
        {
            var rowFilters = OntologyObjectSecurity.RowFilters(type, kinds, caller);
            if (!rowFilters.IsSuccess) return Failure(rowFilters.Error!);
            filters.AddRange(rowFilters.Value!);
        }

        foreach (var filter in request.Filters ?? [])
        {
            var built = BuildFilter(type, kinds, filter);
            if (!built.IsSuccess) return Failure(built.Error!);
            filters.Add(built.Value!);
        }
        OntologyObjectSort? sort = null;
        if (request.OrderBy is { } orderBy)
        {
            if (!kinds.TryGetValue(orderBy.Property, out var sortKind)) return Failure(UnknownProperty(type, orderBy.Property));
            if (sortKind == OntologyValueKind.TextArray) return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_SORT_LIST", $"'{orderBy.Property}' is a list and cannot be sorted.", ("property", orderBy.Property)));
            sort = new OntologyObjectSort(orderBy.Property, sortKind, orderBy.Descending);
        }
        foreach (var property in request.Properties ?? [])
            if (!kinds.ContainsKey(property)) return Failure(UnknownProperty(type, property));
        if (request.Aggregate is { } aggregate)
        {
            if (aggregate.Function != OntologyAggregateFunction.Count &&
                (aggregate.Property is null || !kinds.TryGetValue(aggregate.Property, out var numberKind) || numberKind != OntologyValueKind.Number))
                return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_AGGREGATE_NEEDS_NUMBER", $"{aggregate.Function} needs a number property of '{type.ApiName}'.", ("function", aggregate.Function), ("objectType", type.ApiName)));
            if (aggregate.GroupBy is { } groupBy && (!kinds.TryGetValue(groupBy, out var groupKind) || groupKind == OntologyValueKind.TextArray))
                return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_GROUP_BY_INVALID", $"'{groupBy}' is not a single-value property of '{type.ApiName}'.", ("property", groupBy), ("objectType", type.ApiName)));
        }
        var limit = Math.Clamp(request.Limit ?? DefaultLimit, 1, maxLimit);
        var query = new OntologyObjectQuery(scope.TenantId, typePack, type.ApiName, filters, sort, limit + 1,
            sort is null ? request.After : null);

        IReadOnlyList<(string Key, string? Title, JsonElement Properties)> rows;
        IReadOnlyList<OntologyAggregateRow>? aggregates = null;
        if (binding.Kind == OntologyBackingSourceKind.System)
        {
            var source = systemSources.FirstOrDefault(item => item.Key == binding.Source);
            if (source is null) return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_SYSTEM_SOURCE_UNAVAILABLE", $"The system source '{binding.Source}' is not available.", ("source", binding.Source)));
            var mapped = Map(type, binding, await source.ReadAsync(scope.TenantId, userId, SourceFilters(binding, filters), MaxSystemRows,
                cancellationToken));
            if (request.Aggregate is { } systemAggregate)
                aggregates = OntologyObjectEvaluator.Aggregate(mapped.Select(item => item.Properties), query,
                    systemAggregate.Function, systemAggregate.Property, systemAggregate.GroupBy);
            rows = OntologyObjectEvaluator.Apply(mapped, item => item.Properties, item => item.Key, query).ToArray();
        }
        // External objects are stored by their connector sync (P8-D7), so they read like file and native ones.
        else if (binding.Kind == OntologyBackingSourceKind.Sql)
        {
            // Phase 23: read live from the configured database, filtered in SQL.
            var origin = await packs.GetAsync(scope.TenantId, typePack, cancellationToken);
            if (origin is null || await workspaceAccess.AuthorizeAsync(origin, userId, OntologyAccessRequirement.View, cancellationToken) is not null)
                return Failure(OntologyEngineErrors.DataAccessDenied);
            if (databases is null || sqlReader is null) return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_DATABASE_NOT_CONFIGURED", "Database sources are not configured on this server."));
            var database = databases.Resolve(scope.TenantId, binding.Source, origin.SystemKey is not null);
            if (!database.IsSuccess) return Failure(database.Error!);
            if (database.Value!.Shared && binding.Global != true && string.IsNullOrWhiteSpace(binding.TenantField))
                return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_SHARED_DATABASE_NO_TENANT_COLUMN", $"'{type.ApiName}' reads a shared database but names no tenant column.", ("objectType", type.ApiName)));
            Guid? tenantFilter = database.Value.Shared && binding.Global != true ? scope.TenantId
                : !database.Value.Shared && !string.IsNullOrWhiteSpace(binding.TenantField) ? scope.TenantId : null;
            var command = OntologySqlComposer.Compose(type, binding, kinds, query, tenantFilter,
                request.Aggregate is { } sqlAggregate ? (sqlAggregate.Function, sqlAggregate.Property, sqlAggregate.GroupBy) : null);
            if (!command.IsSuccess) return Failure(command.Error!);
            var read = await sqlReader.ReadAsync(database.Value, command.Value!, cancellationToken);
            if (!read.IsSuccess) return Failure(read.Error!);
            if (command.Value!.IsAggregate)
            {
                aggregates = read.Value!.Select(row => new OntologyAggregateRow(row[0] as string ?? (row[0] is null or DBNull ? null : Convert.ToString(row[0], CultureInfo.InvariantCulture)),
                    Convert.ToInt64(row[1], CultureInfo.InvariantCulture),
                    row[2] is null or DBNull ? null : Convert.ToDecimal(row[2], CultureInfo.InvariantCulture))).ToArray();
                rows = [];
            }
            else
            {
                var definitions = (type.Properties ?? []).GroupBy(item => item.ApiName, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
                rows = read.Value!.Select(row =>
                {
                    var properties = new JsonObject();
                    for (var index = 0; index < command.Value.Properties.Count; index++)
                    {
                        var property = command.Value.Properties[index];
                        properties[property] = OntologySqlComposer.ToJson(row[index + 1], definitions.GetValueOrDefault(property), model);
                    }
                    var element = JsonSerializer.SerializeToElement(properties);
                    var title = element.TryGetProperty(type.TitleProperty, out var titleValue) ? OntologyValues.Text(titleValue) : null;
                    return (Key: row[0] as string ?? "", Title: title, Properties: element);
                }).Where(row => row.Key.Length > 0).ToArray();
            }
        }
        else if (binding.Kind is OntologyBackingSourceKind.File or OntologyBackingSourceKind.Native or OntologyBackingSourceKind.External)
        {
            if (await workspaceAccess.AuthorizeAsync(scope.TenantId, userId, typePack, OntologyAccessRequirement.View, cancellationToken) is not null)
                return Failure(OntologyEngineErrors.DataAccessDenied);
            if (request.Aggregate is { } storeAggregate)
                aggregates = await objects.AggregateAsync(query, storeAggregate.Function, storeAggregate.Property, storeAggregate.GroupBy, cancellationToken);
            rows = (await objects.QueryAsync(query, cancellationToken))
                .Select(item => (item.PrimaryKey, item.Title, item.Properties.RootElement)).ToArray();
        }
        else
        {
            return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_SOURCE_KIND_NOT_CONNECTED", $"{binding.Kind} sources are not connected yet.", ("sourceKind", binding.Kind)));
        }

        var truncated = rows.Count > limit;
        var page = rows.Take(limit)
            .Select(row => new ObjectRowResponse(row.Key, row.Title, Project(row.Properties, request.Properties, hidden))).ToArray();
        return Result<ObjectQueryResponse>.Success(new ObjectQueryResponse(type.ApiName, binding.Kind, page,
            aggregates?.Select(item => new ObjectAggregateResponse(item.Group, item.Count, item.Value)).ToArray(),
            truncated, truncated && sort is null ? page[^1].PrimaryKey : null));
    }

    // An interface reads every implementing type with that type's own policies and merges the rows (each tagged with its
    // type). Only interface properties can be used; there is no paging (Truncated says more exist) and no traversal.
    private async Task<Result<ObjectQueryResponse>> QueryInterfaceAsync(OntologyObjectScope scope, Guid userId, OntologyCaller? caller,
        InterfaceDefinition shared, ObjectQueryRequest request, int maxLimit, CancellationToken cancellationToken)
    {
        var names = (shared.Properties ?? []).Select(item => item.ApiName).ToHashSet(StringComparer.Ordinal);
        if (UsedProperties(request).FirstOrDefault(name => !names.Contains(name)) is { } unknown)
            return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_INTERFACE_PROPERTY_UNKNOWN", $"'{unknown}' is not a property of the interface '{shared.ApiName}'. Properties: {string.Join(", ", names)}.", ("property", unknown), ("interface", shared.ApiName), ("properties", string.Join(", ", names))));
        if (request.Traverse is not null)
            return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_INTERFACE_NO_LINKS", $"Links are followed from an object type, not from the interface '{shared.ApiName}'.", ("interface", shared.ApiName)));
        if (request.After is not null)
            return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_INTERFACE_NO_PAGES", "An interface query has no pages; narrow it with filters."));
        if (request.Aggregate?.Function == OntologyAggregateFunction.Average)
            return Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_INTERFACE_NO_AVERAGE", "Average is not available across an interface; use Sum and Count."));
        var limit = Math.Clamp(request.Limit ?? DefaultLimit, 1, maxLimit);
        var properties = request.Properties is { Count: > 0 } ? request.Properties : names.ToArray();
        var rows = new List<ObjectRowResponse>();
        var groups = new Dictionary<string, (long Count, decimal? Value)>(StringComparer.Ordinal);
        var truncated = false;
        OntologyBackingSourceKind? source = null;
        foreach (var type in scope.Model.Implementers(shared.ApiName))
        {
            var result = await QueryAsync(scope, userId, caller, request with { ObjectType = type.ApiName, Properties = properties, Limit = limit },
                maxLimit, cancellationToken);
            if (!result.IsSuccess) return result;
            source ??= result.Value!.Source;
            truncated |= result.Value!.Truncated;
            rows.AddRange(result.Value.Objects.Select(row => row with { ObjectType = type.ApiName }));
            foreach (var aggregate in result.Value.Aggregates ?? [])
            {
                var key = aggregate.Group ?? "";
                var (count, value) = groups.GetValueOrDefault(key);
                groups[key] = (count + aggregate.Count, request.Aggregate!.Function switch
                {
                    OntologyAggregateFunction.Min => value is null ? aggregate.Value : aggregate.Value is null ? value : Math.Min(value.Value, aggregate.Value.Value),
                    OntologyAggregateFunction.Max => value is null ? aggregate.Value : aggregate.Value is null ? value : Math.Max(value.Value, aggregate.Value.Value),
                    OntologyAggregateFunction.Sum => (value ?? 0) + (aggregate.Value ?? 0),
                    _ => null
                });
            }
        }
        IEnumerable<ObjectRowResponse> ordered = rows.OrderBy(row => row.ObjectType, StringComparer.Ordinal).ThenBy(row => row.PrimaryKey, StringComparer.Ordinal);
        if (request.OrderBy is { } orderBy)
        {
            var comparer = Comparer<string?>.Create((left, right) =>
                decimal.TryParse(left, NumberStyles.Number, CultureInfo.InvariantCulture, out var a) &&
                decimal.TryParse(right, NumberStyles.Number, CultureInfo.InvariantCulture, out var b)
                    ? a.CompareTo(b) : string.CompareOrdinal(left, right));
            string? Value(ObjectRowResponse row) => row.Properties.TryGetProperty(orderBy.Property, out var value) ? OntologyValues.Text(value) : null;
            ordered = orderBy.Descending ? rows.OrderByDescending(Value, comparer) : rows.OrderBy(Value, comparer);
        }
        var page = ordered.Take(limit).ToArray();
        IReadOnlyList<ObjectAggregateResponse>? aggregates = request.Aggregate is null ? null : groups
            .OrderByDescending(pair => pair.Value.Count).Take(50)
            .Select(pair => new ObjectAggregateResponse(request.Aggregate.GroupBy is null ? null : pair.Key, pair.Value.Count, pair.Value.Value)).ToArray();
        return Result<ObjectQueryResponse>.Success(new ObjectQueryResponse(shared.ApiName, source ?? OntologyBackingSourceKind.Native, page,
            aggregates, truncated || rows.Count > limit, null));
    }

    public async Task<OntologySnapshotMask?> SnapshotMaskAsync(Guid tenantId, Guid userId, OntologyPackEntity pack,
        IReadOnlyCollection<(string Type, string Key)> snapshotObjects, CancellationToken cancellationToken)
    {
        var version = await packs.GetLatestPublishedAsync(tenantId, pack.Id, cancellationToken);
        if (version is null) return null;
        var model = OntologyModelCodec.FromVersion(pack, version);
        if (!OntologyObjectSecurity.HasPolicies(model)) return null;
        var caller = await callers.ResolveAsync(tenantId, userId, pack.Id, cancellationToken);
        var scope = new OntologyObjectScope(tenantId, pack.Id, version.Id, model);
        // Which of the snapshot objects of row-restricted types the caller can see now, read with the caller's filters.
        var visible = new HashSet<(string, string)>();
        foreach (var group in snapshotObjects.Where(item => model.ObjectTypes.Any(type => type.ApiName == item.Type && type.Security?.Rows is { Count: > 0 }))
                     .GroupBy(item => item.Type, StringComparer.Ordinal))
        {
            var type = model.ObjectTypes.First(item => item.ApiName == group.Key);
            foreach (var keys in group.Select(item => item.Key).Distinct(StringComparer.Ordinal).Chunk(MaxInValues))
            {
                var found = await QueryAsync(scope, userId, caller, new ObjectQueryRequest(type.ApiName,
                    [new ObjectFilterRequest(type.PrimaryKeyProperty, OntologyFilterOperator.In, JsonSerializer.SerializeToElement(keys))],
                    Limit: MaxInValues, Properties: [type.PrimaryKeyProperty]), MaxInValues, cancellationToken);
                if (found.IsSuccess) visible.UnionWith(found.Value!.Objects.Select(row => (type.ApiName, row.PrimaryKey)));
            }
        }
        return new OntologySnapshotMask(model, caller, visible);
    }

    private async Task<Result<OntologyObjectScope>> LatestScopeAsync(
        Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        if (pack is null) return Result<OntologyObjectScope>.Failure(OntologyErrors.PackNotFound);
        var denied = await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.View, cancellationToken);
        if (denied is not null)
            return Result<OntologyObjectScope>.Failure(denied == OntologyErrors.PackNotFound ? OntologyErrors.PackNotFound : denied);
        var version = await packs.GetLatestPublishedAsync(tenantId, packId, cancellationToken);
        if (version is null) return Result<OntologyObjectScope>.Failure(OntologyEngineErrors.NoPublishedVersion);
        // Imported packs' types are read through this pack too (Phase 23).
        var composed = await _composer.ComposeAsync(tenantId, packId, OntologyModelCodec.FromVersion(pack, version), cancellationToken);
        return Result<OntologyObjectScope>.Success(new(tenantId, packId, version.Id, composed.Model, composed.TypePacks));
    }

    private async Task<Result<(ObjectTypeDefinition Type, OntologyObjectFilter Filter)>> TraverseAsync(
        OntologyObjectScope scope, Guid userId, OntologyCaller? caller, ObjectTypeDefinition from, ObjectTraverseRequest traverse,
        int maxLimit, CancellationToken cancellationToken)
    {
        var model = scope.Model;
        var forward = model.LinkTypes.FirstOrDefault(link => link.Source.ObjectType == from.ApiName && link.Source.ApiName == traverse.Link);
        var reverse = model.LinkTypes.FirstOrDefault(link => link.Target.ObjectType == from.ApiName && link.Target.ApiName == traverse.Link);
        var link = forward ?? reverse;
        if (link is null)
            return Result<(ObjectTypeDefinition, OntologyObjectFilter)>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_LINK_UNKNOWN", $"'{traverse.Link}' is not a link of '{from.ApiName}'. Links: {string.Join(", ", LinkNames(model, from.ApiName))}.", ("link", traverse.Link), ("objectType", from.ApiName), ("links", string.Join(", ", LinkNames(model, from.ApiName)))));
        if (link.Cardinality == OntologyLinkCardinality.ManyToMany)
            return await TraverseThroughAsync(scope, userId, caller, link, forward is not null, traverse.FromPrimaryKey, maxLimit,
                cancellationToken);
        if (link.ForeignKeyProperty is null)
            return Result<(ObjectTypeDefinition, OntologyObjectFilter)>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_LINK_NO_FOREIGN_KEY", $"The link '{link.ApiName}' has no foreign key property, so it cannot be followed.", ("link", link.ApiName)));

        // The foreign key lives on the target type; following the link reveals it, so it must be visible to the caller.
        var keyHolder = model.ObjectTypes.First(item => item.ApiName == link.Target.ObjectType);
        if (OntologyObjectSecurity.HiddenProperties(keyHolder, caller).Contains(link.ForeignKeyProperty))
            return Result<(ObjectTypeDefinition, OntologyObjectFilter)>.Failure(
                OntologyEngineErrors.PropertyRestricted(keyHolder.ApiName, link.ForeignKeyProperty));

        if (forward is not null)
        {
            // One (source) -> many (target): targets whose foreign key equals the source key.
            var target = keyHolder;
            var kind = KindOfProperty(model, target, link.ForeignKeyProperty);
            return Result<(ObjectTypeDefinition, OntologyObjectFilter)>.Success((target,
                new OntologyObjectFilter(link.ForeignKeyProperty, OntologyFilterOperator.Equals, kind, [traverse.FromPrimaryKey])));
        }

        // Many (target) -> one (source): read this object's foreign key, then select the source by its key.
        var fromRow = await QueryAsync(scope, userId, caller, new ObjectQueryRequest(from.ApiName,
            [new ObjectFilterRequest(from.PrimaryKeyProperty, OntologyFilterOperator.Equals, JsonSerializer.SerializeToElement(traverse.FromPrimaryKey))],
            Limit: 1), maxLimit, cancellationToken);
        if (!fromRow.IsSuccess) return Result<(ObjectTypeDefinition, OntologyObjectFilter)>.Failure(fromRow.Error!);
        var row = fromRow.Value!.Objects.FirstOrDefault();
        if (row is null) return Result<(ObjectTypeDefinition, OntologyObjectFilter)>.Failure(OntologyEngineErrors.ObjectNotFound);
        var foreignKey = row.Properties.TryGetProperty(link.ForeignKeyProperty, out var value) ? OntologyValues.Text(value) : null;
        var source = model.ObjectTypes.First(item => item.ApiName == link.Source.ObjectType);
        return Result<(ObjectTypeDefinition, OntologyObjectFilter)>.Success((source, new OntologyObjectFilter(
            source.PrimaryKeyProperty, foreignKey is null ? OntologyFilterOperator.IsNull : OntologyFilterOperator.Equals,
            KindOfProperty(model, source, source.PrimaryKeyProperty), foreignKey is null ? [] : [foreignKey])));
    }

    // Many-to-many: the join objects whose key on this side is the object's key give the other side's keys (at most
    // MaxInValues of them), and the other side is selected by its primary key.
    private async Task<Result<(ObjectTypeDefinition Type, OntologyObjectFilter Filter)>> TraverseThroughAsync(
        OntologyObjectScope scope, Guid userId, OntologyCaller? caller, LinkTypeDefinition link, bool fromSource, string fromKey,
        int maxLimit, CancellationToken cancellationToken)
    {
        if (link.Through is not { } through)
            return Result<(ObjectTypeDefinition, OntologyObjectFilter)>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_LINK_NO_JOIN_TYPE", $"The many-to-many link '{link.ApiName}' has no join type, so it cannot be followed.", ("link", link.ApiName)));
        var (ownKey, otherKey, otherType) = fromSource
            ? (through.SourceKeyProperty, through.TargetKeyProperty, link.Target.ObjectType)
            : (through.TargetKeyProperty, through.SourceKeyProperty, link.Source.ObjectType);
        var joins = await QueryAsync(scope, userId, caller, new ObjectQueryRequest(through.ObjectType,
            [new ObjectFilterRequest(ownKey, OntologyFilterOperator.Equals, JsonSerializer.SerializeToElement(fromKey))],
            Properties: [otherKey], Limit: MaxInValues), Math.Max(maxLimit, MaxInValues), cancellationToken);
        if (!joins.IsSuccess) return Result<(ObjectTypeDefinition, OntologyObjectFilter)>.Failure(joins.Error!);
        var keys = joins.Value!.Objects
            .Select(row => row.Properties.TryGetProperty(otherKey, out var value) ? OntologyValues.Text(value) : null)
            .OfType<string>().Where(key => key.Length > 0).Distinct(StringComparer.Ordinal).Take(MaxInValues).ToArray();
        var target = scope.Model.ObjectTypes.First(item => item.ApiName == otherType);
        var kind = KindOfProperty(scope.Model, target, target.PrimaryKeyProperty);
        // No pairs: a key is never null, so this matches nothing.
        return Result<(ObjectTypeDefinition, OntologyObjectFilter)>.Success((target, keys.Length == 0
            ? new OntologyObjectFilter(target.PrimaryKeyProperty, OntologyFilterOperator.IsNull, kind, [])
            : new OntologyObjectFilter(target.PrimaryKeyProperty, OntologyFilterOperator.In, kind, keys)));
    }

    internal static Result<OntologyObjectFilter> BuildFilter(
        ObjectTypeDefinition type, IReadOnlyDictionary<string, OntologyValueKind> kinds, ObjectFilterRequest filter)
    {
        if (!kinds.TryGetValue(filter.Property, out var kind)) return Result<OntologyObjectFilter>.Failure(UnknownProperty(type, filter.Property));
        if (!Enum.IsDefined(filter.Operator)) return Result<OntologyObjectFilter>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_OPERATOR_UNKNOWN", "Unknown operator."));
        if (filter.Operator is OntologyFilterOperator.IsNull or OntologyFilterOperator.IsNotNull)
            return Result<OntologyObjectFilter>.Success(new(filter.Property, filter.Operator, kind, []));
        var comparison = filter.Operator is OntologyFilterOperator.GreaterThan or OntologyFilterOperator.GreaterOrEqual
            or OntologyFilterOperator.LessThan or OntologyFilterOperator.LessOrEqual;
        if (comparison && kind is OntologyValueKind.Boolean or OntologyValueKind.TextArray ||
            filter.Operator == OntologyFilterOperator.Contains && kind is not (OntologyValueKind.Text or OntologyValueKind.TextArray))
            return Result<OntologyObjectFilter>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_OPERATOR_NOT_APPLICABLE", $"{filter.Operator} does not apply to '{filter.Property}' ({kind}).", ("operator", filter.Operator), ("property", filter.Property), ("valueKind", kind)));
        if (filter.Value is not { } value || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return Result<OntologyObjectFilter>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_FILTER_VALUE_REQUIRED", $"The filter on '{filter.Property}' needs a value.", ("property", filter.Property)));

        var items = filter.Operator == OntologyFilterOperator.In
            ? value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : []
            : [value];
        if (items.Length is 0 or > MaxInValues)
            return Result<OntologyObjectFilter>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_IN_VALUES_INVALID", $"In needs a list of 1 to {MaxInValues} values.", ("max", MaxInValues)));
        var elementKind = kind == OntologyValueKind.TextArray ? OntologyValueKind.Text : kind;
        var normalized = new List<string>(items.Length);
        foreach (var item in items)
        {
            if (!OntologyValues.TryNormalize(item, elementKind, out var text))
                return Result<OntologyObjectFilter>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_FILTER_VALUE_INVALID", $"'{Short(item.GetRawText())}' is not a valid {elementKind} value for '{filter.Property}'.", ("value", Short(item.GetRawText())), ("valueKind", elementKind), ("property", filter.Property)));
            normalized.Add(text);
        }
        return Result<OntologyObjectFilter>.Success(new(filter.Property, filter.Operator, kind, normalized));
    }

    // Maps adapter fields to properties through the binding; rows without a key are dropped.
    // Property filters renamed to the source's fields; mappings with a transform are left to the evaluator.
    private static IReadOnlyList<OntologySystemFilter> SourceFilters(DatasourceBindingDefinition binding, IReadOnlyList<OntologyObjectFilter> filters) =>
        filters.Select(filter => (filter, mapping: (binding.Mappings ?? []).FirstOrDefault(item => item.Property == filter.Property)))
            .Where(item => item.mapping is not null && string.IsNullOrWhiteSpace(item.mapping.Transform) && item.filter.Kind != OntologyValueKind.TextArray)
            .Select(item => new OntologySystemFilter(item.mapping!.SourceField, item.filter.Operator, item.filter.Values))
            .ToArray();

    private static List<(string Key, string? Title, JsonElement Properties)> Map(
        ObjectTypeDefinition type, DatasourceBindingDefinition binding, IReadOnlyList<OntologySystemRow> rows)
    {
        var result = new List<(string, string?, JsonElement)>(rows.Count);
        foreach (var row in rows)
        {
            var properties = new JsonObject();
            foreach (var mapping in binding.Mappings ?? [])
                if (row.Fields.TryGetValue(mapping.SourceField, out var value) && value is not null)
                    properties[mapping.Property] = value.DeepClone();
            var element = JsonSerializer.SerializeToElement(properties);
            var key = element.TryGetProperty(type.PrimaryKeyProperty, out var keyValue) ? OntologyValues.Text(keyValue) : null;
            if (string.IsNullOrEmpty(key)) continue;
            var title = element.TryGetProperty(type.TitleProperty, out var titleValue) ? OntologyValues.Text(titleValue) : null;
            result.Add((key, title, element));
        }
        return result;
    }

    // The requested properties (all when none are named), without those hidden from the caller.
    private static JsonElement Project(JsonElement properties, IReadOnlyList<string>? names, IReadOnlySet<string> hidden)
    {
        if (properties.ValueKind != JsonValueKind.Object) return properties.Clone();
        if (names is not { Count: > 0 } && hidden.Count == 0) return properties.Clone();
        var projected = new JsonObject();
        var selected = names is { Count: > 0 } ? names : properties.EnumerateObject().Select(property => property.Name).ToArray();
        foreach (var name in selected)
            if (!hidden.Contains(name) && properties.TryGetProperty(name, out var value)) projected[name] = JsonNode.Parse(value.GetRawText());
        return JsonSerializer.SerializeToElement(projected);
    }

    // Every property the request selects, orders, summarizes or returns by name.
    private static IEnumerable<string> UsedProperties(ObjectQueryRequest request) =>
        (request.Filters ?? []).Select(filter => filter.Property)
            .Concat(request.Properties ?? [])
            .Append(request.OrderBy?.Property)
            .Append(request.Aggregate?.Property)
            .Append(request.Aggregate?.GroupBy)
            .OfType<string>();

    private static OntologyValueKind KindOfProperty(OntologyModel model, ObjectTypeDefinition type, string property)
    {
        var definition = (type.Properties ?? []).FirstOrDefault(item => item.ApiName == property);
        return definition is null ? OntologyValueKind.Text : OntologyValues.KindOf(OntologyValues.BaseTypeOf(definition, model), definition.IsArray);
    }

    private static IEnumerable<string> LinkNames(OntologyModel model, string objectType) =>
        model.LinkTypes.Where(link => link.Source.ObjectType == objectType).Select(link => link.Source.ApiName)
            .Concat(model.LinkTypes.Where(link => link.Target.ObjectType == objectType).Select(link => link.Target.ApiName));

    private static AppError UnknownType(OntologyModel model, string name) => OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_TYPE_UNKNOWN", $"'{name}' is not an object type of this pack. Types: {string.Join(", ", model.ObjectTypes.Select(item => item.ApiName))}.", ("objectType", name), ("objectTypes", string.Join(", ", model.ObjectTypes.Select(item => item.ApiName))));

    private static AppError UnknownProperty(ObjectTypeDefinition type, string name) => OntologyEngineErrors.Invalid("ONTOLOGY_QUERY_PROPERTY_UNKNOWN", $"'{name}' is not a property of '{type.ApiName}'. Properties: {string.Join(", ", (type.Properties ?? []).Select(item => item.ApiName))}.", ("property", name), ("objectType", type.ApiName), ("properties", string.Join(", ", (type.Properties ?? []).Select(item => item.ApiName))));

    private static string Short(string text) => text.Length <= 40 ? text : string.Concat(text.AsSpan(0, 39), "…");

    private static Result<ObjectQueryResponse> Failure(AppError error) => Result<ObjectQueryResponse>.Failure(error);
}
