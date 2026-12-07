using System.Text.Json.Nodes;
using Lumora.AI.Platform.Ingestion;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Ontology.Engine;

public sealed record IndexedObject(string ObjectType, string PrimaryKey, string? Title, JsonObject Properties);

public sealed record IndexError(string? Sheet, int? Row, string Message);

public sealed record IndexResult(IReadOnlyList<IndexedObject> Objects, IReadOnlyList<IndexError> Errors, int ErrorCount);

/// <summary>
/// Maps the sheets of one source file into objects through the File bindings that name it. Rows without a valid
/// primary key, rows with values that do not fit their property type, and duplicate keys are skipped and
/// reported; the first 100 errors are kept with their sheet and row number (1-based, as in a spreadsheet).
/// </summary>
public static class OntologyIndexer
{
    public const int MaxReportedErrors = 100;
    public const int MaxPrimaryKeyLength = 200;
    public const int MaxTitleLength = 300;

    public static IReadOnlyList<DatasourceBindingDefinition> BindingsFor(OntologyModel model, string fileName) =>
        model.Datasources.Where(binding => binding.Kind == OntologyBackingSourceKind.File &&
            string.Equals(binding.Source, fileName, StringComparison.OrdinalIgnoreCase)).ToArray();

    public static IndexResult Index(OntologyModel model, string fileName, IReadOnlyList<TabularSheet> sheets) =>
        IndexBindings(model, BindingsFor(model, fileName), sheets);

    // The same mapping for any rows shaped as sheets (connector records are one sheet whose first row is the field names).
    public static IndexResult IndexBindings(OntologyModel model, IReadOnlyList<DatasourceBindingDefinition> bindings, IReadOnlyList<TabularSheet> sheets)
    {
        var objects = new List<IndexedObject>();
        var errors = new List<IndexError>();
        var errorCount = 0;
        void Report(string? sheet, int? row, string message)
        {
            errorCount++;
            if (errors.Count < MaxReportedErrors) errors.Add(new(sheet, row, message));
        }

        foreach (var binding in bindings)
        {
            var type = model.ObjectTypes.FirstOrDefault(item => item.ApiName == binding.ObjectType);
            if (type is null) continue;
            var sheet = binding.Sheet is { } name
                ? sheets.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
                : sheets.FirstOrDefault();
            if (sheet is null)
            {
                Report(binding.Sheet, null, $"Sheet '{binding.Sheet}' for {type.ApiName} is not in the file.");
                continue;
            }
            var headerIndex = (binding.HeaderRow ?? 1) - 1;
            if (headerIndex >= sheet.Rows.Count)
            {
                Report(sheet.Name, headerIndex + 1, $"The header row for {type.ApiName} is missing.");
                continue;
            }
            var headers = sheet.Rows[headerIndex]
                .Select((header, index) => (Header: header?.Trim(), Index: index))
                .Where(item => !string.IsNullOrEmpty(item.Header))
                .GroupBy(item => item.Header!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Index, StringComparer.OrdinalIgnoreCase);

            var columns = new List<(PropertyDefinition Property, int Column, OntologyBaseType BaseType)>();
            var keyMissing = false;
            foreach (var mapping in binding.Mappings ?? [])
            {
                var property = (type.Properties ?? []).FirstOrDefault(item => item.ApiName == mapping.Property);
                if (property is null) continue;
                if (!headers.TryGetValue(mapping.SourceField.Trim(), out var column))
                {
                    Report(sheet.Name, headerIndex + 1, $"Column '{mapping.SourceField}' for {type.ApiName}.{property.ApiName} is missing.");
                    if (property.ApiName == type.PrimaryKeyProperty) keyMissing = true;
                    continue;
                }
                columns.Add((property, column, OntologyValues.BaseTypeOf(property, model)));
            }
            if (keyMissing) continue;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var rowIndex = headerIndex + 1; rowIndex < sheet.Rows.Count; rowIndex++)
            {
                var row = sheet.Rows[rowIndex];
                if (row.All(string.IsNullOrWhiteSpace)) continue;
                var properties = new JsonObject();
                string? failure = null;
                foreach (var (property, column, baseType) in columns)
                {
                    var raw = column < row.Count ? row[column] : null;
                    if (!OntologyValues.TryConvert(raw, baseType, property.IsArray, out var value, out var error))
                    {
                        failure = $"{type.ApiName}.{property.ApiName}: {error}";
                        break;
                    }
                    if (value is not null && property.ValueType is { } valueTypeName &&
                        model.ValueTypes.FirstOrDefault(item => item.ApiName == valueTypeName) is { } valueType &&
                        OntologyValues.CheckConstraints(value, valueType) is { } violation)
                    {
                        failure = $"{type.ApiName}.{property.ApiName}: {violation}";
                        break;
                    }
                    if (value is not null) properties[property.ApiName] = value;
                }
                if (failure is not null)
                {
                    Report(sheet.Name, rowIndex + 1, failure);
                    continue;
                }
                var key = properties[type.PrimaryKeyProperty] is { } keyNode ? KeyText(keyNode) : null;
                if (string.IsNullOrWhiteSpace(key) || key.Length > MaxPrimaryKeyLength)
                {
                    Report(sheet.Name, rowIndex + 1, $"{type.ApiName}: the primary key {type.PrimaryKeyProperty} is missing or too long.");
                    continue;
                }
                if (!seen.Add(key))
                {
                    Report(sheet.Name, rowIndex + 1, $"{type.ApiName}: duplicate primary key '{key}'; the first row is kept.");
                    continue;
                }
                var title = properties[type.TitleProperty] is { } titleNode ? KeyText(titleNode) : null;
                if (title?.Length > MaxTitleLength) title = string.Concat(title.AsSpan(0, MaxTitleLength - 1), "…");
                objects.Add(new IndexedObject(type.ApiName, key, title, properties));
            }
        }
        return new IndexResult(objects, errors, errorCount);
    }

    private static string? KeyText(JsonNode node) => node switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonValue value => value.ToJsonString(),
        _ => node.ToJsonString()
    };
}
