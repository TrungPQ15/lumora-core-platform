using System.Text.Json;

namespace Lumora.Core.Application.Features.Ontology.Functions;

// Validates model-supplied arguments against the JSON Schema subset our function definitions use:
// an object with typed properties (string, integer, number, boolean), required names,
// string length and numeric range limits, and additionalProperties=false.
// Unsupported schema keywords are ignored, so definitions must stay within this subset.
public static class OntologyArgumentValidator
{
    public static bool TryValidate(string schemaJson, string? argumentsJson, out JsonElement arguments, out string error)
    {
        arguments = default;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        }
        catch (JsonException)
        {
            error = "The arguments are not valid JSON.";
            return false;
        }

        using (document)
        using (var schemaDocument = JsonDocument.Parse(schemaJson))
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The arguments must be a JSON object.";
                return false;
            }

            if (!IsValidObject(null, root, schemaDocument.RootElement, out error)) return false;

            arguments = root.Clone();
            error = "";
            return true;
        }
    }

    // Supported keywords: type (object, array, string, integer, number, boolean), properties, required,
    // additionalProperties: false, items, maxItems, enum, minLength, maxLength, minimum, maximum. A property without
    // a type accepts any JSON value.
    private static bool IsValidObject(string? path, JsonElement value, JsonElement schema, out string error)
    {
        error = "";
        var properties = schema.TryGetProperty("properties", out var declared) ? declared : default;
        if (schema.TryGetProperty("required", out var required))
        {
            foreach (var name in required.EnumerateArray().Select(item => item.GetString()!))
            {
                if (!value.TryGetProperty(name, out var item) || item.ValueKind == JsonValueKind.Null)
                {
                    error = $"'{Join(path, name)}' is required.";
                    return false;
                }
            }
        }
        var closed = schema.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind == JsonValueKind.False;
        foreach (var property in value.EnumerateObject())
        {
            if (properties.ValueKind != JsonValueKind.Object || !properties.TryGetProperty(property.Name, out var definition))
            {
                if (closed)
                {
                    error = $"'{Join(path, property.Name)}' is not a supported argument.";
                    return false;
                }
                continue;
            }
            if (!IsValidValue(Join(path, property.Name), property.Value, definition, out error)) return false;
        }
        return true;
    }

    private static string Join(string? path, string name) => path is null ? name : $"{path}.{name}";

    private static bool IsValidValue(string name, JsonElement value, JsonElement definition, out string error)
    {
        error = "";
        if (definition.TryGetProperty("enum", out var allowed) &&
            !allowed.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && value.ValueKind == JsonValueKind.String &&
                item.GetString() == value.GetString()))
        {
            error = $"'{name}' must be one of {string.Join(", ", allowed.EnumerateArray().Select(item => item.GetString()))}.";
            return false;
        }
        var type = definition.TryGetProperty("type", out var declared) ? declared.GetString() : null;
        switch (type)
        {
            case "object":
                if (value.ValueKind != JsonValueKind.Object)
                {
                    error = $"'{name}' must be an object.";
                    return false;
                }
                return IsValidObject(name, value, definition, out error);
            case "array":
                if (value.ValueKind != JsonValueKind.Array)
                {
                    error = $"'{name}' must be a list.";
                    return false;
                }
                if (definition.TryGetProperty("maxItems", out var maxItems) && value.GetArrayLength() > maxItems.GetInt32())
                {
                    error = $"'{name}' can have at most {maxItems.GetInt32()} items.";
                    return false;
                }
                if (definition.TryGetProperty("items", out var items))
                {
                    var index = 0;
                    foreach (var item in value.EnumerateArray())
                        if (!IsValidValue($"{name}[{index++}]", item, items, out error)) return false;
                }
                return true;
            case "string":
                if (value.ValueKind != JsonValueKind.String)
                {
                    error = $"'{name}' must be a string.";
                    return false;
                }
                var text = value.GetString()!;
                if (definition.TryGetProperty("minLength", out var min) && text.Trim().Length < min.GetInt32())
                {
                    error = $"'{name}' must contain at least {min.GetInt32()} characters.";
                    return false;
                }
                if (definition.TryGetProperty("maxLength", out var max) && text.Length > max.GetInt32())
                {
                    error = $"'{name}' must contain at most {max.GetInt32()} characters.";
                    return false;
                }
                return true;
            case "integer":
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var integer))
                {
                    error = $"'{name}' must be an integer.";
                    return false;
                }
                return IsInRange(name, integer, definition, out error);
            case "number":
                if (value.ValueKind != JsonValueKind.Number)
                {
                    error = $"'{name}' must be a number.";
                    return false;
                }
                return IsInRange(name, value.GetDouble(), definition, out error);
            case "boolean":
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    error = $"'{name}' must be true or false.";
                    return false;
                }
                return true;
            default:
                return true;
        }
    }

    private static bool IsInRange(string name, double value, JsonElement definition, out string error)
    {
        error = "";
        if (definition.TryGetProperty("minimum", out var min) && value < min.GetDouble())
            error = $"'{name}' must be at least {min.GetDouble()}.";
        else if (definition.TryGetProperty("maximum", out var max) && value > max.GetDouble())
            error = $"'{name}' must be at most {max.GetDouble()}.";
        return error.Length == 0;
    }
}
