using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Ontology.Language;

// Converts between stored definition rows, the in-memory model and the ontology file. Exports are canonical
// (definitions ordered by API name) so the same content always produces the same hash.
public static class OntologyModelCodec
{
    public static OntologyPackHeader Header(OntologyPackEntity pack) =>
        new(pack.ApiName, pack.DisplayName, pack.Description, pack.Visibility, pack.Groups.ToArray());

    public static OntologyModel FromVersion(OntologyPackEntity pack, OntologyPackVersionEntity version)
    {
        var definitions = version.Definitions;
        List<T> Of<T>(OntologyDefinitionKind kind) => definitions
            .Where(definition => definition.Kind == kind)
            .OrderBy(definition => definition.ApiName, StringComparer.Ordinal)
            .Select(definition => definition.Body.RootElement.Deserialize<T>(OntologyJson.Options)!)
            .ToList();
        return new OntologyModel(
            Header(pack),
            version.OperationalSpec,
            Of<ValueTypeDefinition>(OntologyDefinitionKind.ValueType),
            Of<ObjectTypeDefinition>(OntologyDefinitionKind.ObjectType),
            Of<LinkTypeDefinition>(OntologyDefinitionKind.LinkType),
            Of<ActionTypeDefinition>(OntologyDefinitionKind.ActionType),
            Of<FunctionDefinition>(OntologyDefinitionKind.Function),
            Of<DatasourceBindingDefinition>(OntologyDefinitionKind.Datasource),
            NullIfEmpty(Of<InterfaceDefinition>(OntologyDefinitionKind.Interface)),
            NullIfEmpty(Of<AutomationDefinition>(OntologyDefinitionKind.Automation)),
            version.Imports is { Count: > 0 } imports ? imports.ToArray() : null);
    }

    private static IReadOnlyList<T>? NullIfEmpty<T>(List<T> items) => items.Count == 0 ? null : items;

    public static IEnumerable<(OntologyDefinitionKind Kind, object Body)> Definitions(OntologyModel model) =>
        model.ValueTypes.Select(item => (OntologyDefinitionKind.ValueType, (object)item))
            .Concat(model.ObjectTypes.Select(item => (OntologyDefinitionKind.ObjectType, (object)item)))
            .Concat(model.LinkTypes.Select(item => (OntologyDefinitionKind.LinkType, (object)item)))
            .Concat(model.ActionTypes.Select(item => (OntologyDefinitionKind.ActionType, (object)item)))
            .Concat(model.Functions.Select(item => (OntologyDefinitionKind.Function, (object)item)))
            .Concat(model.Datasources.Select(item => (OntologyDefinitionKind.Datasource, (object)item)))
            .Concat(model.InterfaceList.Select(item => (OntologyDefinitionKind.Interface, (object)item)))
            .Concat(model.AutomationList.Select(item => (OntologyDefinitionKind.Automation, (object)item)));

    public static JsonDocument ToBody(OntologyDefinitionKind kind, object body) =>
        JsonSerializer.SerializeToDocument(body, OntologyJson.BodyType(kind), OntologyJson.Options);

    // Parses a definition body of the given kind; returns an error message instead of throwing.
    public static object? ParseBody(OntologyDefinitionKind kind, JsonElement body, out string? error)
    {
        try
        {
            error = null;
            var value = body.Deserialize(OntologyJson.BodyType(kind), OntologyJson.Options);
            if (value is null) error = "The definition is empty.";
            return value;
        }
        catch (JsonException exception)
        {
            error = Describe(exception);
            return null;
        }
    }

    public static OntologyFileDocument ToFile(OntologyModel model) => new(
        OntologyFormats.Ontology,
        model.Pack,
        model.OperationalSpec,
        model.ValueTypes.OrderBy(item => item.ApiName, StringComparer.Ordinal).ToArray(),
        model.ObjectTypes.OrderBy(item => item.ApiName, StringComparer.Ordinal).ToArray(),
        model.LinkTypes.OrderBy(item => item.ApiName, StringComparer.Ordinal).ToArray(),
        model.ActionTypes.OrderBy(item => item.ApiName, StringComparer.Ordinal).ToArray(),
        model.Functions.OrderBy(item => item.ApiName, StringComparer.Ordinal).ToArray(),
        model.Datasources.OrderBy(item => item.ObjectType, StringComparer.Ordinal).ToArray(),
        model.InterfaceList.Count == 0 ? null : model.InterfaceList.OrderBy(item => item.ApiName, StringComparer.Ordinal).ToArray(),
        model.AutomationList.Count == 0 ? null : model.AutomationList.OrderBy(item => item.ApiName, StringComparer.Ordinal).ToArray(),
        model.ImportList.Count == 0 ? null : model.ImportList.Order(StringComparer.Ordinal).ToArray());

    public static string Serialize(OntologyFileDocument document) => JsonSerializer.Serialize(document, OntologyJson.Options);

    public static string ContentHash(OntologyModel model) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Serialize(ToFile(model)))));

    // Reads an ontology file and an optional mapping file. Mapping bindings replace the file's binding for the
    // same object type.
    public static OntologyModel? FromFile(JsonElement ontology, JsonElement? mapping, out string? error)
    {
        OntologyFileDocument? file;
        OntologyMappingDocument? map = null;
        try
        {
            file = ontology.Deserialize<OntologyFileDocument>(OntologyJson.Options);
            if (mapping is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } value)
                map = value.Deserialize<OntologyMappingDocument>(OntologyJson.Options);
        }
        catch (JsonException exception)
        {
            error = Describe(exception);
            return null;
        }
        if (file is null || file.Pack is null)
        {
            error = "The ontology file has no pack header.";
            return null;
        }
        if (file.Format != OntologyFormats.Ontology)
        {
            error = $"The ontology file format must be \"{OntologyFormats.Ontology}\".";
            return null;
        }
        if (map is not null && map.Format != OntologyFormats.Mapping)
        {
            error = $"The mapping file format must be \"{OntologyFormats.Mapping}\".";
            return null;
        }
        var datasources = (file.Datasources ?? []).ToList();
        if (map?.Datasources is { } mapped)
        {
            var replaced = mapped.Select(binding => binding.ObjectType).ToHashSet(StringComparer.Ordinal);
            datasources = [.. datasources.Where(binding => !replaced.Contains(binding.ObjectType)), .. mapped];
        }
        error = null;
        return new OntologyModel(
            file.Pack with { Groups = file.Pack.Groups ?? [] },
            string.IsNullOrWhiteSpace(file.OperationalSpec) ? null : file.OperationalSpec,
            file.ValueTypes ?? [], file.ObjectTypes ?? [], file.LinkTypes ?? [], file.ActionTypes ?? [],
            file.Functions ?? [], datasources,
            file.Interfaces is { Count: > 0 } interfaces ? interfaces : null,
            file.Automations is { Count: > 0 } automations ? automations : null,
            file.Imports is { Count: > 0 } imports ? imports.Select(name => name.Trim()).Distinct(StringComparer.Ordinal).ToArray() : null);
    }

    // JSON errors name the offending path ("$.objectTypes[0].properties[1].baseType") without echoing values.
    private static string Describe(JsonException exception) =>
        exception.Path is { Length: > 0 } path
            ? $"The JSON is not valid at {path}: {FirstSentence(exception.Message)}"
            : $"The JSON is not valid: {FirstSentence(exception.Message)}";

    private static string FirstSentence(string message)
    {
        var end = message.IndexOf(". ", StringComparison.Ordinal);
        return end > 0 ? message[..(end + 1)] : message;
    }
}
