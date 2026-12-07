using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Ontology.Packs;

public sealed record OntologyDatabasesResponse(IReadOnlyList<OntologyDatabaseSummary> Databases);

public sealed record OntologyDatabaseColumnResponse(string Name, string DataType, bool IsNullable, bool Sensitive);

public sealed record OntologyDatabaseTableResponse(string Schema, string Name, IReadOnlyList<OntologyDatabaseColumnResponse> Columns,
    IReadOnlyList<string> PrimaryKey, IReadOnlyList<OntologyDatabaseForeignKey> ForeignKeys);

public sealed record OntologyDatabaseSchemaResponse(string Database, IReadOnlyList<OntologyDatabaseTableResponse> Tables);

// Tables are "schema.table" names from the schema response.
public sealed record CreatePackFromDatabaseRequest(string Database, string ApiName, string DisplayName, IReadOnlyList<string> Tables,
    string? Description = null);

/// <summary>
/// Phase 23 (P23-D3): a tenant's own database read as a draft pack. The schema is read in a read-only transaction; the
/// administrator chooses tables; Lumora writes one object type per table, a property per column (secrets left out), the
/// key, a title, links from foreign keys between chosen tables, and Sql bindings that name each column. The draft is then
/// edited and published like any other.
/// </summary>
public interface IOntologyDatabasePackService
{
    OntologyDatabasesResponse List(Guid tenantId);
    Task<Result<OntologyDatabaseSchemaResponse>> SchemaAsync(Guid tenantId, string database, CancellationToken cancellationToken);
    Task<Result<ImportOntologyResponse>> CreatePackAsync(Guid tenantId, Guid userId, CreatePackFromDatabaseRequest request,
        CancellationToken cancellationToken);
}

public sealed class OntologyDatabasePackService(
    IOntologyDatabaseCatalog databases,
    IOntologySqlReader reader,
    IOntologyPackCommandService commands,
    IOntologyAccessService access) : IOntologyDatabasePackService
{
    public const int MaxTables = 50;
    private static readonly string[] SensitiveWords = ["password", "passwd", "hash", "token", "secret", "salt", "apikey", "api_key"];

    public OntologyDatabasesResponse List(Guid tenantId) => new(databases.ListFor(tenantId));

    public async Task<Result<OntologyDatabaseSchemaResponse>> SchemaAsync(Guid tenantId, string database, CancellationToken cancellationToken)
    {
        var resolved = databases.Resolve(tenantId, database, systemPack: false);
        if (!resolved.IsSuccess) return Result<OntologyDatabaseSchemaResponse>.Failure(resolved.Error!);
        var schema = await reader.ReadSchemaAsync(resolved.Value!, cancellationToken);
        if (!schema.IsSuccess) return Result<OntologyDatabaseSchemaResponse>.Failure(schema.Error!);
        return Result<OntologyDatabaseSchemaResponse>.Success(new OntologyDatabaseSchemaResponse(resolved.Value!.Name, schema.Value!
            .OrderBy(table => table.Schema, StringComparer.Ordinal).ThenBy(table => table.Name, StringComparer.Ordinal)
            .Select(table => new OntologyDatabaseTableResponse(table.Schema, table.Name,
                table.Columns.Select(column => new OntologyDatabaseColumnResponse(column.Name, column.DataType, column.IsNullable,
                    IsSensitive(column.Name))).ToArray(), table.PrimaryKey, table.ForeignKeys)).ToArray()));
    }

    public async Task<Result<ImportOntologyResponse>> CreatePackAsync(Guid tenantId, Guid userId, CreatePackFromDatabaseRequest request,
        CancellationToken cancellationToken)
    {
        if (!access.CanCreate(userId)) return Result<ImportOntologyResponse>.Failure(OntologyErrors.CreateDenied);
        var chosen = (request.Tables ?? []).Select(name => name?.Trim() ?? "").Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        if (chosen.Length is 0 or > MaxTables)
            return Result<ImportOntologyResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_DATABASE_TABLE_COUNT_INVALID", $"Choose between 1 and {MaxTables} tables.", ("max", MaxTables)));
        var schema = await SchemaAsync(tenantId, request.Database ?? "", cancellationToken);
        if (!schema.IsSuccess) return Result<ImportOntologyResponse>.Failure(schema.Error!);
        var tables = schema.Value!.Tables.ToDictionary(table => $"{table.Schema}.{table.Name}", StringComparer.Ordinal);
        if (chosen.FirstOrDefault(name => !tables.ContainsKey(name)) is { } unknown)
            return Result<ImportOntologyResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_DATABASE_TABLE_UNKNOWN", $"The database has no table '{unknown}'.", ("table", unknown)));

        var header = new OntologyPackHeader(request.ApiName?.Trim() ?? "", request.DisplayName?.Trim() ?? "",
            string.IsNullOrWhiteSpace(request.Description) ? $"Read live from the {schema.Value.Database} database." : request.Description.Trim());
        var model = Generate(header, schema.Value.Database, chosen.Select(name => tables[name]).ToArray());
        var file = JsonSerializer.SerializeToElement(OntologyModelCodec.ToFile(model), OntologyJson.Options);
        return await commands.ImportAsync(tenantId, userId, new ImportOntologyRequest(file), cancellationToken);
    }

    public static bool IsSensitive(string column)
    {
        var lower = column.ToLowerInvariant();
        return SensitiveWords.Any(lower.Contains);
    }

    // The draft model for the chosen tables (also used by tests).
    public static OntologyModel Generate(OntologyPackHeader header, string database, IReadOnlyList<OntologyDatabaseTableResponse> tables)
    {
        var typeNames = new HashSet<string>(StringComparer.Ordinal);
        var typeOf = new Dictionary<(string, string), string>();
        foreach (var table in tables)
            typeOf[(table.Schema, table.Name)] = Unique(Pascal(table.Name), typeNames);

        var objectTypes = new List<ObjectTypeDefinition>();
        var datasources = new List<DatasourceBindingDefinition>();
        var columnProperty = new Dictionary<(string, string, string), string>();
        foreach (var table in tables)
        {
            var typeName = typeOf[(table.Schema, table.Name)];
            var names = new HashSet<string>(StringComparer.Ordinal);
            var properties = new List<PropertyDefinition>();
            var mappings = new List<PropertyMappingDefinition>();
            var columns = table.Columns.Where(column => !column.Sensitive).Take(OntologyLimits.MaxProperties - 1).ToArray();
            foreach (var column in columns)
            {
                var name = Unique(OntologyTurtleConverter.Snake(column.Name), names);
                var key = table.PrimaryKey.Count == 1 && table.PrimaryKey[0] == column.Name;
                var baseType = BaseType(column.DataType);
                if (key && baseType is not (OntologyBaseType.String or OntologyBaseType.Integer or OntologyBaseType.Long)) baseType = OntologyBaseType.String;
                properties.Add(new PropertyDefinition(name, Display(column.Name), null, baseType, IsRequired: key || !column.IsNullable));
                mappings.Add(new PropertyMappingDefinition(column.Name, name));
                columnProperty[(table.Schema, table.Name, column.Name)] = name;
            }
            string keyProperty;
            string keyField;
            var keyColumns = table.PrimaryKey.Where(column => columns.Any(item => item.Name == column)).ToArray();
            if (keyColumns.Length == 1)
            {
                keyProperty = columnProperty[(table.Schema, table.Name, keyColumns[0])];
                keyField = keyColumns[0];
            }
            else
            {
                // A composite key (or none: every column) is joined with '/' into a hidden key property.
                keyColumns = keyColumns.Length > 1 ? keyColumns : columns.Take(1).Select(column => column.Name).ToArray();
                keyField = string.Join('/', keyColumns);
                keyProperty = Unique("object_key", names);
                properties.Add(new PropertyDefinition(keyProperty, "Key", $"Key: {string.Join(", ", keyColumns)}.", OntologyBaseType.String,
                    IsRequired: true, Visibility: OntologyVisibility.Hidden));
                mappings.Add(new PropertyMappingDefinition(keyField, keyProperty));
            }
            var title = properties.FirstOrDefault(property => property.BaseType == OntologyBaseType.String && property.Visibility == OntologyVisibility.Normal &&
                    (property.ApiName.Contains("name", StringComparison.Ordinal) || property.ApiName.Contains("title", StringComparison.Ordinal)))?.ApiName
                ?? keyProperty;
            objectTypes.Add(new ObjectTypeDefinition(typeName, Display(table.Name), null, $"Rows of {table.Schema}.{table.Name}.",
                keyProperty, title, properties, Groups: [header.DisplayName.Length > 100 ? header.DisplayName[..100] : header.DisplayName],
                Status: OntologyTypeStatus.Active));
            var query = "SELECT " + string.Join(", ", columns.Select(column => OntologySqlComposer.Quote(column.Name))) +
                $" FROM {OntologySqlComposer.Quote(table.Schema)}.{OntologySqlComposer.Quote(table.Name)}";
            datasources.Add(new DatasourceBindingDefinition(typeName, OntologyBackingSourceKind.Sql, database, keyField, mappings,
                SqlSources: [new SqlSourceDefinition(table.Name, query, keyColumns)]));
        }

        // A foreign key to another chosen table's single-column key: the target (one) has many of this table.
        var links = new List<LinkTypeDefinition>();
        var linkNames = new HashSet<string>(StringComparer.Ordinal);
        // Link side names share a type's namespace with its properties: model_code (a column) cannot also name the link,
        // and two keys to the same table (start_station_id, end_station_id) need different names on that table.
        var taken = objectTypes.ToDictionary(type => type.ApiName,
            type => type.Properties.Select(property => property.ApiName).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var table in tables)
            foreach (var foreign in table.ForeignKeys)
            {
                if (!typeOf.TryGetValue((foreign.TargetSchema, foreign.TargetTable), out var targetType)) continue;
                var target = tables.First(item => item.Schema == foreign.TargetSchema && item.Name == foreign.TargetTable);
                if (target.PrimaryKey.Count != 1 || target.PrimaryKey[0] != foreign.TargetColumn) continue;
                if (!columnProperty.TryGetValue((table.Schema, table.Name, foreign.Column), out var foreignKey)) continue;
                var fromType = typeOf[(table.Schema, table.Name)];
                var trimmed = OntologyTurtleConverter.Snake(foreign.Column);
                trimmed = trimmed.EndsWith("_id", StringComparison.Ordinal) ? trimmed[..^3] : trimmed;
                var one = OntologyTurtleConverter.Name(trimmed.Length > 0 ? trimmed : OntologyTurtleConverter.Snake(targetType));
                if (taken[fromType].Contains(one)) one = OntologyTurtleConverter.Snake(targetType);
                one = Unique(one, taken[fromType]);
                var many = Plural(OntologyTurtleConverter.Snake(fromType));
                if (fromType == targetType && one == many) many = "child_" + many;
                if (taken[targetType].Contains(many)) many = $"{many}_by_{one}";
                many = Unique(many, taken[targetType]);
                links.Add(new LinkTypeDefinition(Unique($"{fromType}_{one}", linkNames), null, OntologyLinkCardinality.OneToMany,
                    new LinkSideDefinition(targetType, many, Display(table.Name)),
                    new LinkSideDefinition(fromType, one, Display(one)), foreignKey));
            }

        return new OntologyModel(header, null, [], objectTypes, links, [], [], datasources);
    }

    private static OntologyBaseType BaseType(string dataType) => dataType.ToLowerInvariant() switch
    {
        "smallint" or "integer" => OntologyBaseType.Integer,
        "bigint" => OntologyBaseType.Long,
        "numeric" or "decimal" or "real" or "double precision" or "money" => OntologyBaseType.Decimal,
        "boolean" => OntologyBaseType.Boolean,
        "date" => OntologyBaseType.Date,
        var type when type.StartsWith("timestamp", StringComparison.Ordinal) => OntologyBaseType.Timestamp,
        "json" or "jsonb" => OntologyBaseType.Json,
        _ => OntologyBaseType.String
    };

    private static string Pascal(string name)
    {
        var camel = OntologyTurtleConverter.Camel(name);
        return char.ToUpperInvariant(camel[0]) + camel[1..];
    }

    // order_lines → "Order lines"
    private static string Display(string name)
    {
        var words = OntologyTurtleConverter.Snake(name).Replace('_', ' ').Trim();
        return words.Length == 0 ? name : char.ToUpperInvariant(words[0]) + words[1..];
    }

    private static string Plural(string name) =>
        name.EndsWith('y') && name.Length > 1 && !"aeiou".Contains(name[^2]) ? name[..^1] + "ies"
        : name.EndsWith('s') || name.EndsWith('x') || name.EndsWith("ch", StringComparison.Ordinal) ? name + "es"
        : name + "s";

    private static string Unique(string name, ISet<string> taken)
    {
        var candidate = name;
        for (var i = 2; !taken.Add(candidate); i++) candidate = $"{name}{i}";
        return candidate;
    }
}
