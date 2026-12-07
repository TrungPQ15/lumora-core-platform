using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Engine;

// Converts source values to the stored JSON shape of a property and tells queries how to compare them.
public static class OntologyValues
{
    private static readonly DateTime ExcelEpoch = new(1899, 12, 30, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>The property's base type, resolving its value type.</summary>
    public static OntologyBaseType BaseTypeOf(PropertyDefinition property, OntologyModel model) =>
        property.BaseType ?? model.ValueTypes.FirstOrDefault(item => item.ApiName == property.ValueType)?.BaseType ?? OntologyBaseType.String;

    /// <summary>Each property's comparison kind (the first definition wins if a draft repeats a name).</summary>
    public static IReadOnlyDictionary<string, OntologyValueKind> KindsOf(ObjectTypeDefinition type, OntologyModel model)
    {
        var kinds = new Dictionary<string, OntologyValueKind>(StringComparer.Ordinal);
        foreach (var property in type.Properties ?? [])
            kinds.TryAdd(property.ApiName, KindOf(BaseTypeOf(property, model), property.IsArray));
        return kinds;
    }

    public static OntologyValueKind KindOf(OntologyBaseType baseType, bool isArray) => isArray
        ? OntologyValueKind.TextArray
        : baseType switch
        {
            OntologyBaseType.Integer or OntologyBaseType.Long or OntologyBaseType.Decimal => OntologyValueKind.Number,
            OntologyBaseType.Boolean => OntologyValueKind.Boolean,
            OntologyBaseType.Date or OntologyBaseType.Timestamp => OntologyValueKind.Date,
            _ => OntologyValueKind.Text
        };

    /// <summary>Converts one source cell; null input stays null. Returns false with a reason when it does not fit.</summary>
    public static bool TryConvert(string? raw, OntologyBaseType baseType, bool isArray, out JsonNode? value, out string? error)
    {
        value = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        var text = raw.Trim();
        if (isArray)
        {
            var items = new JsonArray();
            foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!TryConvert(part, baseType, false, out var item, out error)) return false;
                items.Add(item);
            }
            value = items;
            return true;
        }
        switch (baseType)
        {
            case OntologyBaseType.Integer or OntologyBaseType.Long:
                if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var whole) && whole == decimal.Truncate(whole) &&
                    (baseType == OntologyBaseType.Long || whole is >= int.MinValue and <= int.MaxValue))
                {
                    value = JsonValue.Create((long)whole);
                    return true;
                }
                error = $"'{Short(text)}' is not a whole number.";
                return false;
            case OntologyBaseType.Decimal:
                if (decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var number))
                {
                    value = JsonValue.Create(number);
                    return true;
                }
                error = $"'{Short(text)}' is not a number.";
                return false;
            case OntologyBaseType.Boolean:
                var lower = text.ToLowerInvariant();
                if (lower is "true" or "yes" or "1" or "false" or "no" or "0")
                {
                    value = JsonValue.Create(lower is "true" or "yes" or "1");
                    return true;
                }
                error = $"'{Short(text)}' is not true or false.";
                return false;
            case OntologyBaseType.Date or OntologyBaseType.Timestamp:
                if (TryDate(text, out var date))
                {
                    value = JsonValue.Create(baseType == OntologyBaseType.Date
                        ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                    return true;
                }
                error = $"'{Short(text)}' is not a date.";
                return false;
            case OntologyBaseType.Json:
                try
                {
                    value = JsonNode.Parse(text);
                    return true;
                }
                catch (JsonException)
                {
                    error = "The value is not valid JSON.";
                    return false;
                }
            default:
                value = JsonValue.Create(text);
                return true;
        }
    }

    /// <summary>Checks a converted value against its value type's constraints; returns a reason when it does not satisfy them.</summary>
    public static string? CheckConstraints(JsonNode value, ValueTypeDefinition valueType)
    {
        if (valueType.Constraints is not { } constraints) return null;
        foreach (var item in value is JsonArray array ? array.Where(node => node is not null).Select(node => node!) : [value])
        {
            var text = item is JsonValue scalar && scalar.TryGetValue<string>(out var str) ? str : item.ToJsonString();
            if (constraints.AllowedValues is { Count: > 0 } allowed && !allowed.Contains(text, StringComparer.Ordinal))
                return $"'{Short(text)}' is not one of {string.Join(", ", allowed.Take(10))} ({valueType.ApiName}).";
            if (constraints.Pattern is { } pattern &&
                !global::System.Text.RegularExpressions.Regex.IsMatch(text, pattern, global::System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100)))
                return $"'{Short(text)}' does not match the {valueType.ApiName} pattern.";
            if (constraints.MinLength is { } minLength && text.Length < minLength || constraints.MaxLength is { } maxLength && text.Length > maxLength)
                return $"'{Short(text)}' has the wrong length for {valueType.ApiName}.";
            if (item is JsonValue number && number.TryGetValue<decimal>(out var amount) &&
                (constraints.Minimum is { } minimum && amount < minimum || constraints.Maximum is { } maximum && amount > maximum))
                return $"{amount.ToString(CultureInfo.InvariantCulture)} is out of range for {valueType.ApiName}.";
        }
        return null;
    }

    // ISO text, or an Excel serial day number (workbooks store dates as numbers).
    private static bool TryDate(string text, out DateTime date)
    {
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out date))
            return true;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is > 0 and < 2_958_466)
        {
            date = ExcelEpoch.AddDays(serial);
            return true;
        }
        return false;
    }

    /// <summary>Normalizes a value given by a caller (agent or UI) for comparison with stored values.</summary>
    public static bool TryNormalize(JsonElement value, OntologyValueKind kind, out string normalized)
    {
        normalized = "";
        switch (kind)
        {
            case OntologyValueKind.Number:
                if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) ||
                    value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out number))
                {
                    normalized = number.ToString(CultureInfo.InvariantCulture);
                    return true;
                }
                return false;
            case OntologyValueKind.Boolean:
                if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    normalized = value.GetBoolean() ? "true" : "false";
                    return true;
                }
                if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var flag))
                {
                    normalized = flag ? "true" : "false";
                    return true;
                }
                return false;
            case OntologyValueKind.Date:
                if (value.ValueKind == JsonValueKind.String && TryDate(value.GetString()!, out var date))
                {
                    normalized = value.GetString()!.Length <= 10
                        ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                    return true;
                }
                return false;
            default:
                if (value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                {
                    normalized = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
                    return normalized.Length <= 500;
                }
                return false;
        }
    }

    /// <summary>A stored value as comparison text: numbers invariant, booleans "true", strings as-is.</summary>
    public static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.TryGetDecimal(out var number) ? number.ToString(CultureInfo.InvariantCulture) : value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => value.GetRawText()
    };

    private static string Short(string text) => text.Length <= 40 ? text : string.Concat(text.AsSpan(0, 39), "…");
}
