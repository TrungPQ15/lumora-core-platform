using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Ontology.Actions;

/// <summary>
/// Validated parameters: converted values, and the objects that object parameters name (with their own type when the
/// parameter names an interface). Stored holds the full stored properties of objects a function rule reads (the caller's
/// view may hide restricted ones); JoinKeys the join objects that already pair two objects, by JoinKey(link, from, to).
/// </summary>
public sealed record ResolvedParameters(
    IReadOnlyDictionary<string, JsonNode?> Values,
    IReadOnlyDictionary<string, ObjectRowResponse> Objects,
    JsonObject Normalized,
    IReadOnlyDictionary<string, JsonElement>? Stored = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? JoinKeys = null)
{
    public static string JoinKey(string link, string from, string to) => $"{link}\u001f{from}\u001f{to}";
}

/// <summary>One object edit an action will make; Values holds the properties to set (all of them when creating).</summary>
public sealed record PlannedEdit(
    string ObjectType,
    string PrimaryKey,
    OntologyObjectEditOperation Operation,
    IReadOnlyDictionary<string, JsonNode?> Values);

/// <summary>
/// The pure part of the action service: parameter conversion, submission criteria and the edits rules produce.
/// Reads (objects named by parameters) are done by the caller and passed in.
/// </summary>
public static class OntologyActionPlanner
{
    public const int MaxSummaryLength = 500;

    // Keys of native objects created without a mapped key: 10 Crockford base32 characters (50 random bits), grouped as
    // "4K7QM-2PX9A". Short enough to read aloud; the unique index on the object key is the final guard.
    public const string NativeKeyAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public static string NewNativeKey()
    {
        Span<byte> random = stackalloc byte[10];
        global::System.Security.Cryptography.RandomNumberGenerator.Fill(random);
        Span<char> key = stackalloc char[11];
        for (int index = 0, position = 0; index < 10; index++, position++)
        {
            if (index == 5) key[position++] = '-';
            key[position] = NativeKeyAlphabet[random[index] & 31];
        }
        return new string(key);
    }

    // Converts every non-object parameter; object parameters are returned by key in objectKeys for the caller to load.
    public static Result<(Dictionary<string, JsonNode?> Values, Dictionary<string, string> ObjectKeys, JsonObject Normalized)> ReadParameters(
        OntologyModel model, ActionTypeDefinition action, JsonElement parameters)
    {
        var known = (action.Parameters ?? []).ToDictionary(parameter => parameter.ApiName, StringComparer.Ordinal);
        if (parameters.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null))
            return Invalid("ONTOLOGY_ACTION_PARAMETERS_NOT_OBJECT", "Parameters must be a JSON object of parameter name to value.");
        if (parameters.ValueKind == JsonValueKind.Object)
            foreach (var property in parameters.EnumerateObject())
                if (!known.ContainsKey(property.Name))
                    return Invalid("ONTOLOGY_ACTION_UNKNOWN_PARAMETER", $"Unknown parameter '{property.Name}'. Parameters: {string.Join(", ", known.Keys)}.", ("parameter", property.Name), ("parameters", string.Join(", ", known.Keys)));

        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        var objectKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        var normalized = new JsonObject();
        foreach (var parameter in action.Parameters ?? [])
        {
            var supplied = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty(parameter.ApiName, out var element)
                ? element
                : (JsonElement?)null;
            // Models often pass an object parameter as the object (or a part of it); its primary key is what counts.
            if (parameter.ObjectType is { } objectType && supplied is { ValueKind: JsonValueKind.Object } given)
            {
                var keyProperty = model.ObjectTypes.FirstOrDefault(item => item.ApiName == objectType)?.PrimaryKeyProperty;
                if (keyProperty is null || !given.TryGetProperty(keyProperty, out var keyElement))
                    return Invalid("ONTOLOGY_ACTION_PARAMETER_TAKES_KEY", $"'{parameter.DisplayName}' ({parameter.ApiName}) takes the {objectType} key" +
                        (keyProperty is null ? "." : $" (its {keyProperty}) as a string, not an object."), ("parameter", parameter.DisplayName), ("apiName", parameter.ApiName), ("objectType", objectType));
                supplied = keyElement;
            }
            var raw = supplied is { } value ? OntologyValues.Text(value) : null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                if (parameter.IsRequired) return Invalid("ONTOLOGY_ACTION_PARAMETER_REQUIRED", $"'{parameter.DisplayName}' ({parameter.ApiName}) is required.", ("parameter", parameter.DisplayName), ("apiName", parameter.ApiName));
                values[parameter.ApiName] = null;
                continue;
            }
            if (parameter.ObjectType is not null)
            {
                objectKeys[parameter.ApiName] = raw.Trim();
                normalized[parameter.ApiName] = raw.Trim();
                continue;
            }
            var baseType = parameter.BaseType
                ?? model.ValueTypes.FirstOrDefault(item => item.ApiName == parameter.ValueType)?.BaseType ?? OntologyBaseType.String;
            if (!OntologyValues.TryConvert(raw, baseType, false, out var converted, out var error))
                return Invalid("ONTOLOGY_ACTION_PARAMETER_INVALID", $"'{parameter.DisplayName}': {error}", ("parameter", parameter.DisplayName), ("problem", error));
            if (converted is not null && model.ValueTypes.FirstOrDefault(item => item.ApiName == parameter.ValueType) is { } valueType &&
                OntologyValues.CheckConstraints(converted, valueType) is { } violation)
                return Invalid("ONTOLOGY_ACTION_PARAMETER_VIOLATION", $"'{parameter.DisplayName}': {violation}", ("parameter", parameter.DisplayName), ("problem", violation));
            if (parameter.AllowedValues is { Count: > 0 } allowed && !allowed.Contains(raw.Trim(), StringComparer.Ordinal))
                return Invalid("ONTOLOGY_ACTION_PARAMETER_NOT_ALLOWED", $"'{parameter.DisplayName}' must be one of {string.Join(", ", allowed)}.", ("parameter", parameter.DisplayName), ("allowed", string.Join(", ", allowed)));
            values[parameter.ApiName] = converted;
            normalized[parameter.ApiName] = converted?.DeepClone();
        }
        return Result<(Dictionary<string, JsonNode?>, Dictionary<string, string>, JsonObject)>.Success((values, objectKeys, normalized));
    }

    // Null when every criterion holds; otherwise the first failing criterion's message.
    public static string? FailedCriterion(ActionTypeDefinition action, ResolvedParameters parameters)
    {
        foreach (var criterion in action.SubmissionCriteria ?? [])
        {
            var (name, property) = OntologyActionRules.SplitCriterion(criterion.Parameter);
            JsonNode? actual;
            if (property is null) actual = parameters.Values.GetValueOrDefault(name);
            else if (parameters.Objects.TryGetValue(name, out var row) && row.Properties.TryGetProperty(property, out var element))
                actual = JsonNode.Parse(element.GetRawText());
            else actual = null;
            if (!Holds(actual, criterion.Operator, criterion.Value)) return criterion.Message;
        }
        return null;
    }

    public static bool Holds(JsonNode? actual, OntologyCriterionOperator op, string? expected)
    {
        var text = TextOf(actual);
        return op switch
        {
            OntologyCriterionOperator.IsSet => !string.IsNullOrEmpty(text),
            OntologyCriterionOperator.Equals => Compare(text, expected) == 0,
            OntologyCriterionOperator.NotEquals => Compare(text, expected) != 0,
            OntologyCriterionOperator.GreaterThan => text is not null && expected is not null && Compare(text, expected) > 0,
            OntologyCriterionOperator.LessThan => text is not null && expected is not null && Compare(text, expected) < 0,
            _ => false
        };
    }

    // Numbers compare numerically; everything else (including ISO dates) ordinally. Null equals only null.
    private static int Compare(string? left, string? right)
    {
        if (left is null || right is null) return left is null && right is null ? 0 : left is null ? -1 : 1;
        if (decimal.TryParse(left, NumberStyles.Number, CultureInfo.InvariantCulture, out var a) &&
            decimal.TryParse(right, NumberStyles.Number, CultureInfo.InvariantCulture, out var b))
            return a.CompareTo(b);
        return string.CompareOrdinal(left, right);
    }

    public static string? TextOf(JsonNode? node) => node switch
    {
        null => null,
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonValue value when value.TryGetValue<decimal>(out var number) => number.ToString(CultureInfo.InvariantCulture),
        JsonValue value when value.TryGetValue<bool>(out var flag) => flag ? "true" : "false",
        _ => node.ToJsonString()
    };

    /// <summary>The edits the rules make, merged per object, in rule order.</summary>
    public static Result<IReadOnlyList<PlannedEdit>> Plan(
        OntologyModel model, ActionTypeDefinition action, ResolvedParameters parameters, DateTime now, Func<string> newKey)
    {
        var edits = new List<(string Type, string Key, OntologyObjectEditOperation Operation, Dictionary<string, JsonNode?> Values)>();
        void Modify(string type, string key, Dictionary<string, JsonNode?> values)
        {
            var existing = edits.FindIndex(item => item.Type == type && item.Key == key && item.Operation == OntologyObjectEditOperation.Modified);
            if (existing < 0) edits.Add((type, key, OntologyObjectEditOperation.Modified, values));
            else foreach (var (name, value) in values) edits[existing].Values[name] = value;
        }

        foreach (var rule in action.Rules ?? [])
        {
            switch (rule.Kind)
            {
                case OntologyActionRuleKind.ModifyObject or OntologyActionRuleKind.DeleteObject:
                    {
                        var parameter = OntologyActionRules.TargetParameter(action, rule)!;
                        if (!parameters.Objects.TryGetValue(parameter.ApiName, out var row))
                            return InvalidPlan("ONTOLOGY_PLAN_PARAMETER_REQUIRED", $"'{parameter.DisplayName}' is required for this action.", ("parameter", parameter.DisplayName));
                        // A rule on an interface edits the object's own type.
                        var type = model.ObjectTypes.First(item => item.ApiName == (row.ObjectType ?? rule.ObjectType));
                        if (rule.Kind == OntologyActionRuleKind.DeleteObject)
                        {
                            edits.Add((type.ApiName, row.PrimaryKey, OntologyObjectEditOperation.Deleted, []));
                            break;
                        }
                        var values = ResolveValues(model, type, rule.Values, parameters, now);
                        if (!values.IsSuccess) return Result<IReadOnlyList<PlannedEdit>>.Failure(values.Error!);
                        Modify(type.ApiName, row.PrimaryKey, values.Value!);
                        break;
                    }
                case OntologyActionRuleKind.CreateObject:
                    {
                        var type = model.ObjectTypes.First(item => item.ApiName == rule.ObjectType);
                        var values = ResolveValues(model, type, rule.Values, parameters, now);
                        if (!values.IsSuccess) return Result<IReadOnlyList<PlannedEdit>>.Failure(values.Error!);
                        var created = values.Value!;
                        if (created.GetValueOrDefault(type.PrimaryKeyProperty) is null) created[type.PrimaryKeyProperty] = newKey();
                        var missing = (type.Properties ?? []).FirstOrDefault(property => property.IsRequired && created.GetValueOrDefault(property.ApiName) is null);
                        if (missing is not null) return InvalidPlan("ONTOLOGY_PLAN_PROPERTY_REQUIRED", $"'{missing.DisplayName}' is required to create a {type.DisplayName}.", ("property", missing.DisplayName), ("objectType", type.DisplayName));
                        edits.Add((type.ApiName, TextOf(created[type.PrimaryKeyProperty])!, OntologyObjectEditOperation.Created, created));
                        break;
                    }
                case OntologyActionRuleKind.AddLink or OntologyActionRuleKind.RemoveLink:
                    {
                        var link = model.LinkTypes.First(item => item.ApiName == rule.LinkType);
                        var from = parameters.Objects.GetValueOrDefault(OntologyActionRules.ParameterName(rule.From)!);
                        var to = parameters.Objects.GetValueOrDefault(OntologyActionRules.ParameterName(rule.To)!);
                        if (from is null || to is null) return InvalidPlan("ONTOLOGY_PLAN_LINK_OBJECTS_REQUIRED", "Both objects of the link are required.");
                        if (link.Cardinality == OntologyLinkCardinality.ManyToMany)
                        {
                            // The join object pairing the two keys is created or deleted.
                            var through = link.Through!;
                            var join = model.ObjectTypes.First(item => item.ApiName == through.ObjectType);
                            var existing = parameters.JoinKeys?.GetValueOrDefault(ResolvedParameters.JoinKey(link.ApiName, from.PrimaryKey, to.PrimaryKey)) ?? [];
                            if (rule.Kind == OntologyActionRuleKind.RemoveLink)
                            {
                                if (existing.Count == 0) return InvalidPlan("ONTOLOGY_PLAN_NOT_LINKED", $"{from.PrimaryKey} and {to.PrimaryKey} are not linked.", ("from", from.PrimaryKey), ("to", to.PrimaryKey));
                                foreach (var key in existing) edits.Add((join.ApiName, key, OntologyObjectEditOperation.Deleted, []));
                                break;
                            }
                            if (existing.Count > 0) return InvalidPlan("ONTOLOGY_PLAN_ALREADY_LINKED", $"{from.PrimaryKey} and {to.PrimaryKey} are already linked.", ("from", from.PrimaryKey), ("to", to.PrimaryKey));
                            var pair = new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                            {
                                [through.SourceKeyProperty] = JsonValue.Create(from.PrimaryKey),
                                [through.TargetKeyProperty] = JsonValue.Create(to.PrimaryKey)
                            };
                            if (pair.GetValueOrDefault(join.PrimaryKeyProperty) is null) pair[join.PrimaryKeyProperty] = newKey();
                            var unset = (join.Properties ?? []).FirstOrDefault(property => property.IsRequired && pair.GetValueOrDefault(property.ApiName) is null);
                            if (unset is not null) return InvalidPlan("ONTOLOGY_PLAN_LINK_PROPERTY_REQUIRED", $"'{unset.DisplayName}' is required to link {from.PrimaryKey} and {to.PrimaryKey}.", ("property", unset.DisplayName), ("from", from.PrimaryKey), ("to", to.PrimaryKey));
                            edits.Add((join.ApiName, TextOf(pair[join.PrimaryKeyProperty])!, OntologyObjectEditOperation.Created, pair));
                            break;
                        }
                        var foreignKey = link.ForeignKeyProperty!;
                        if (rule.Kind == OntologyActionRuleKind.RemoveLink)
                        {
                            var current = to.Properties.TryGetProperty(foreignKey, out var element) ? OntologyValues.Text(element) : null;
                            if (current != from.PrimaryKey) return InvalidPlan("ONTOLOGY_PLAN_NOT_LINKED_TO", $"{to.PrimaryKey} is not linked to {from.PrimaryKey}.", ("to", to.PrimaryKey), ("from", from.PrimaryKey));
                        }
                        Modify(link.Target.ObjectType, to.PrimaryKey,
                            new() { [foreignKey] = rule.Kind == OntologyActionRuleKind.AddLink ? JsonValue.Create(from.PrimaryKey) : null });
                        break;
                    }
                case OntologyActionRuleKind.CallFunction:
                    {
                        var function = model.Functions.First(item => item.ApiName == rule.Function);
                        var implementation = OntologyRuleFunctions.All[function.ImplementationKey];
                        var name = OntologyActionRules.ParameterName(rule.Object)!;
                        if (!parameters.Objects.TryGetValue(name, out var row)) return InvalidPlan("ONTOLOGY_PLAN_PARAMETER_REQUIRED", $"'{name}' is required for this action.", ("parameter", name));
                        var parameter = (action.Parameters ?? []).First(item => item.ApiName == name);
                        var type = model.ObjectTypes.First(item => item.ApiName == (row.ObjectType ?? parameter.ObjectType));
                        var arguments = (rule.Values ?? new Dictionary<string, string>()).ToDictionary(pair => pair.Key,
                            pair => ArgumentText(pair.Value, parameters, now), StringComparer.Ordinal);
                        var stored = parameters.Stored?.GetValueOrDefault(name) is { ValueKind: JsonValueKind.Object } full ? full : row.Properties;
                        var (changes, error) = implementation.Run(type, model, stored, arguments);
                        if (error is not null) return InvalidPlan("ONTOLOGY_PLAN_FUNCTION_FAILED", $"{function.DisplayName}: {error}", ("function", function.DisplayName), ("problem", error));
                        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
                        foreach (var (property, value) in changes!)
                        {
                            var definition = (type.Properties ?? []).First(item => item.ApiName == property);
                            if (!OntologyValues.TryConvert(TextOf(value), OntologyValues.BaseTypeOf(definition, model), definition.IsArray, out var converted, out var problem))
                                return InvalidPlan("ONTOLOGY_PLAN_FUNCTION_VALUE_INVALID", $"{function.DisplayName}: '{definition.DisplayName}': {problem}", ("function", function.DisplayName), ("property", definition.DisplayName), ("problem", problem));
                            values[property] = definition.IsArray ? value?.DeepClone() : converted;
                        }
                        Modify(type.ApiName, row.PrimaryKey, values);
                        break;
                    }
                default:
                    return InvalidPlan("ONTOLOGY_PLAN_RULE_KIND_UNKNOWN", "Unknown rule kind.");
            }
        }
        return Result<IReadOnlyList<PlannedEdit>>.Success(edits.Select(item => new PlannedEdit(item.Type, item.Key, item.Operation, item.Values)).ToList());
    }

    private static string? ArgumentText(string raw, ResolvedParameters parameters, DateTime now)
    {
        if (raw == OntologyActionRules.Today) return now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (raw == OntologyActionRules.Now) return now.ToString("O", CultureInfo.InvariantCulture);
        if (OntologyActionRules.ParameterName(raw) is { } parameter)
            return parameters.Objects.TryGetValue(parameter, out var row) ? row.PrimaryKey : TextOf(parameters.Values.GetValueOrDefault(parameter));
        return raw;
    }

    private static Result<Dictionary<string, JsonNode?>> ResolveValues(
        OntologyModel model, ObjectTypeDefinition type, IReadOnlyDictionary<string, string>? rules, ResolvedParameters parameters, DateTime now)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var (name, raw) in rules ?? new Dictionary<string, string>())
        {
            var property = (type.Properties ?? []).First(item => item.ApiName == name);
            string? text;
            if (raw == OntologyActionRules.Today) text = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            else if (raw == OntologyActionRules.Now) text = now.ToString("O", CultureInfo.InvariantCulture);
            else if (OntologyActionRules.ParameterName(raw) is { } parameter)
                text = parameters.Objects.TryGetValue(parameter, out var row) ? row.PrimaryKey : TextOf(parameters.Values.GetValueOrDefault(parameter));
            else text = raw;
            if (!OntologyValues.TryConvert(text, OntologyValues.BaseTypeOf(property, model), property.IsArray, out var converted, out var error))
                return Result<Dictionary<string, JsonNode?>>.Failure(OntologyActionErrors.Invalid("ONTOLOGY_ACTION_PROPERTY_INVALID", $"'{property.DisplayName}': {error}", ("property", property.DisplayName), ("problem", error)));
            if (converted is null && property.IsRequired)
                return Result<Dictionary<string, JsonNode?>>.Failure(OntologyActionErrors.Invalid("ONTOLOGY_ACTION_PROPERTY_EMPTY", $"'{property.DisplayName}' cannot be empty.", ("property", property.DisplayName)));
            if (converted is not null && model.ValueTypes.FirstOrDefault(item => item.ApiName == property.ValueType) is { } valueType &&
                OntologyValues.CheckConstraints(converted, valueType) is { } violation)
                return Result<Dictionary<string, JsonNode?>>.Failure(OntologyActionErrors.Invalid("ONTOLOGY_ACTION_PROPERTY_VIOLATION", $"'{property.DisplayName}': {violation}", ("property", property.DisplayName), ("problem", violation)));
            values[name] = converted;
        }
        return Result<Dictionary<string, JsonNode?>>.Success(values);
    }

    /// <summary>"Submit estimate: P-104 · Station roof", bounded.</summary>
    public static string Summary(ActionTypeDefinition action, ResolvedParameters parameters)
    {
        var parts = (action.Parameters ?? []).Select(parameter =>
            parameters.Objects.TryGetValue(parameter.ApiName, out var row)
                ? row.Title is { } title && title != row.PrimaryKey ? $"{row.PrimaryKey} · {title}" : row.PrimaryKey
                : TextOf(parameters.Values.GetValueOrDefault(parameter.ApiName)))
            .Where(part => !string.IsNullOrWhiteSpace(part)).Take(4).ToList();
        var summary = parts.Count == 0 ? action.DisplayName : $"{action.DisplayName}: {string.Join(", ", parts)}";
        return summary.Length <= MaxSummaryLength ? summary : string.Concat(summary.AsSpan(0, MaxSummaryLength - 1), "…");
    }

    private static Result<(Dictionary<string, JsonNode?>, Dictionary<string, string>, JsonObject)> Invalid(string message) =>
        Result<(Dictionary<string, JsonNode?>, Dictionary<string, string>, JsonObject)>.Failure(OntologyActionErrors.Invalid(message));

    private static Result<(Dictionary<string, JsonNode?>, Dictionary<string, string>, JsonObject)> Invalid(string code, string message,
        params (string Name, object? Value)[] values) =>
        Result<(Dictionary<string, JsonNode?>, Dictionary<string, string>, JsonObject)>.Failure(
            OntologyActionErrors.Invalid(code, message, values));

    private static Result<IReadOnlyList<PlannedEdit>> InvalidPlan(string code, string message,
        params (string Name, object? Value)[] values) =>
        Result<IReadOnlyList<PlannedEdit>>.Failure(OntologyActionErrors.Invalid(code, message, values));
}
