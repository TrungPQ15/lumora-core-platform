using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Features.Ontology.Engine;

namespace Lumora.Core.Application.Features.Ontology.Language;

/// <summary>
/// Registered .NET implementations that action rules of kind CallFunction run (Phase 8 P2.3). A pack function names one
/// through its implementationKey; the rule names the pack function, the object parameter it acts on ("object") and the
/// function's arguments ("values": a literal, "$parameter", "$today" or "$now"). Implementations are pure: they read
/// the target object and the arguments and return the properties to set, so they are planned, previewed, logged and
/// reverted like every other edit.
/// </summary>
public static class OntologyRuleFunctions
{
    public sealed record Argument(string Name, bool Required, string Description);

    public sealed record Implementation(
        string Key,
        string Description,
        IReadOnlyList<Argument> Arguments,
        // Checks the arguments against the target type; returns an error message or null.
        Func<ObjectTypeDefinition, OntologyModel, IReadOnlyDictionary<string, string>, string?> Check,
        // The properties to set on the target object, or an error message.
        Func<ObjectTypeDefinition, OntologyModel, JsonElement, IReadOnlyDictionary<string, string?>, (IReadOnlyDictionary<string, JsonNode?>? Values, string? Error)> Run);

    public static readonly IReadOnlyDictionary<string, Implementation> All = new Implementation[]
    {
        new("objects.increment", "Adds a number to a number property of the object (a missing value counts as 0).",
            [new("property", true, "The number property to change."), new("by", true, "The amount to add; may be negative.")],
            (type, model, args) => NumberProperty(type, model, args.GetValueOrDefault("property")),
            (type, model, current, args) =>
            {
                var property = args["property"]!;
                if (!decimal.TryParse(args.GetValueOrDefault("by"), NumberStyles.Number, CultureInfo.InvariantCulture, out var by))
                    return (null, "'by' must be a number.");
                var now = current.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : 0m;
                return (new Dictionary<string, JsonNode?> { [property] = JsonValue.Create(now + by) }, null);
            }),
        new("objects.copy", "Copies one property of the object into another property of the same type.",
            [new("from", true, "The property to read."), new("to", true, "The property to set.")],
            (type, model, args) =>
            {
                var from = Find(type, args.GetValueOrDefault("from"));
                var to = Find(type, args.GetValueOrDefault("to"));
                if (from is null || to is null) return "'from' and 'to' must name properties of the object.";
                if (to.ApiName == type.PrimaryKeyProperty) return "A primary key cannot be changed.";
                return OntologyValues.BaseTypeOf(from, model) == OntologyValues.BaseTypeOf(to, model) && from.IsArray == to.IsArray
                    ? null : "'from' and 'to' must have the same type.";
            },
            (type, model, current, args) => (new Dictionary<string, JsonNode?>
            {
                [args["to"]!] = current.TryGetProperty(args["from"]!, out var value) ? JsonNode.Parse(value.GetRawText()) : null
            }, null)),
        new("objects.multiply", "Multiplies a number property of the object (a missing value stays empty).",
            [new("property", true, "The number property to change."), new("by", true, "The factor, for example 1.1.")],
            (type, model, args) => NumberProperty(type, model, args.GetValueOrDefault("property")),
            (type, model, current, args) =>
            {
                var property = args["property"]!;
                if (!decimal.TryParse(args.GetValueOrDefault("by"), NumberStyles.Number, CultureInfo.InvariantCulture, out var by))
                    return (null, "'by' must be a number.");
                if (!current.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Number)
                    return (new Dictionary<string, JsonNode?>(), null);
                return (new Dictionary<string, JsonNode?> { [property] = JsonValue.Create(decimal.Round(value.GetDecimal() * by, 6)) }, null);
            }),
        new("objects.stamp", "Sets a date or timestamp property of the object to now (UTC).",
            [new("property", true, "The Date or Timestamp property to set.")],
            (type, model, args) =>
            {
                var property = Find(type, args.GetValueOrDefault("property"));
                if (property is null) return $"'property' must name a property of '{type.ApiName}'.";
                return OntologyValues.BaseTypeOf(property, model) is Domain.Enums.OntologyBaseType.Date or Domain.Enums.OntologyBaseType.Timestamp && !property.IsArray
                    ? null : $"'{property.ApiName}' is not a Date or Timestamp property.";
            },
            (type, model, current, args) =>
            {
                var property = Find(type, args["property"])!;
                var now = DateTime.UtcNow;
                var text = OntologyValues.BaseTypeOf(property, model) == Domain.Enums.OntologyBaseType.Date
                    ? now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : now.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                return (new Dictionary<string, JsonNode?> { [property.ApiName] = JsonValue.Create(text) }, null);
            }),
    }.ToDictionary(item => item.Key, StringComparer.Ordinal);

    public static IReadOnlySet<string> Keys { get; } = All.Keys.ToHashSet(StringComparer.Ordinal);

    private static PropertyDefinition? Find(ObjectTypeDefinition type, string? name) =>
        (type.Properties ?? []).FirstOrDefault(item => item.ApiName == name);

    private static string? NumberProperty(ObjectTypeDefinition type, OntologyModel model, string? name)
    {
        var property = Find(type, name);
        if (property is null) return $"'property' must name a property of '{type.ApiName}'.";
        if (property.ApiName == type.PrimaryKeyProperty) return "A primary key cannot be changed.";
        return OntologyValues.KindOf(OntologyValues.BaseTypeOf(property, model), property.IsArray) == Domain.Interfaces.OntologyValueKind.Number
            ? null : $"'{property.ApiName}' is not a number property.";
    }
}
