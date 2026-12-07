using System.Globalization;
using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Functions;

/// <summary>
/// objects.query: reads objects of the agent's ontology pack on behalf of the invoking user. Offered when the
/// scoped version has an object type with a datasource binding. Each returned object gets a run-wide citation.
/// </summary>
public sealed class ObjectsQueryFunction(IOntologyObjectService objects) : IOntologyFunction
{
    public const int MaxObjects = 50;
    public const int MaxContentLength = 12_000;

    private static readonly Dictionary<string, OntologyFilterOperator> Operators = new(StringComparer.Ordinal)
    {
        ["eq"] = OntologyFilterOperator.Equals,
        ["ne"] = OntologyFilterOperator.NotEquals,
        ["gt"] = OntologyFilterOperator.GreaterThan,
        ["gte"] = OntologyFilterOperator.GreaterOrEqual,
        ["lt"] = OntologyFilterOperator.LessThan,
        ["lte"] = OntologyFilterOperator.LessOrEqual,
        ["contains"] = OntologyFilterOperator.Contains,
        ["in"] = OntologyFilterOperator.In,
        ["isNull"] = OntologyFilterOperator.IsNull,
        ["isNotNull"] = OntologyFilterOperator.IsNotNull
    };

    private static readonly Dictionary<string, OntologyAggregateFunction> Aggregates = new(StringComparer.Ordinal)
    {
        ["count"] = OntologyAggregateFunction.Count,
        ["sum"] = OntologyAggregateFunction.Sum,
        ["average"] = OntologyAggregateFunction.Average,
        ["min"] = OntologyAggregateFunction.Min,
        ["max"] = OntologyAggregateFunction.Max
    };

    public string ApiName => OntologyFunctionApiNames.ObjectsQuery;
    public string DisplayName => "Object query";
    public string Description =>
        "Reads objects of this agent's LumoraOntology ontologies: filter, sort, count, sum, average or group them, or follow a link " +
        "from one object. Use it for questions about the organization's data. Use object types and properties exactly as named " +
        "in the pack summary. Each returned object has a label (S1, S2, ...) to cite it with, as [S1]; totals and empty results have none. When the instructions list " +
        "prepared data, set fromVariable to its name to query only those objects.";

    public string ParameterSchema => """
        {"type":"object","additionalProperties":false,"required":["objectType"],"properties":{
          "objectType":{"type":"string","minLength":1,"maxLength":100},
          "fromVariable":{"type":"string","minLength":1,"maxLength":40},
          "filters":{"type":"array","maxItems":10,"items":{"type":"object","additionalProperties":false,"required":["property","operator"],"properties":{
            "property":{"type":"string","minLength":1,"maxLength":100},
            "operator":{"type":"string","enum":["eq","ne","gt","gte","lt","lte","contains","in","isNull","isNotNull"]},
            "value":{}}}},
          "orderBy":{"type":"object","additionalProperties":false,"required":["property"],"properties":{
            "property":{"type":"string","minLength":1,"maxLength":100},"descending":{"type":"boolean"}}},
          "limit":{"type":"integer","minimum":1,"maximum":50},
          "properties":{"type":"array","maxItems":40,"items":{"type":"string","maxLength":100}},
          "aggregate":{"type":"object","additionalProperties":false,"required":["function"],"properties":{
            "function":{"type":"string","enum":["count","sum","average","min","max"]},
            "property":{"type":"string","maxLength":100},"groupBy":{"type":"string","maxLength":100}}},
          "traverse":{"type":"object","additionalProperties":false,"required":["fromPrimaryKey","link"],"properties":{
            "fromPrimaryKey":{"type":"string","minLength":1,"maxLength":200},"link":{"type":"string","minLength":1,"maxLength":100}}}
        }}
        """;

    public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(context.ObjectScope is { } scope &&
            scope.Model.ObjectTypes.Any(type => scope.Model.Datasources.Any(binding => binding.ObjectType == type.ApiName)));

    public string SummarizeInput(JsonElement arguments)
    {
        var summary = new StringBuilder(arguments.GetProperty("objectType").GetString());
        if (arguments.TryGetProperty("aggregate", out var aggregate))
            summary.Append(' ').Append(aggregate.GetProperty("function").GetString())
                .Append(aggregate.TryGetProperty("property", out var property) ? $" {property.GetString()}" : "")
                .Append(aggregate.TryGetProperty("groupBy", out var group) ? $" by {group.GetString()}" : "");
        if (arguments.TryGetProperty("traverse", out var traverse))
            summary.Append(' ').Append(traverse.GetProperty("fromPrimaryKey").GetString()).Append(" → ").Append(traverse.GetProperty("link").GetString());
        if (arguments.TryGetProperty("filters", out var filters))
            foreach (var filter in filters.EnumerateArray())
                summary.Append(", ").Append(filter.GetProperty("property").GetString()).Append(' ')
                    .Append(filter.GetProperty("operator").GetString())
                    .Append(filter.TryGetProperty("value", out var value) ? $" {value.GetRawText()}" : "");
        return summary.ToString();
    }

    public async Task<OntologyFunctionResult> ExecuteAsync(
        OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (context.ObjectScope is not { } scope)
            return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.FunctionFailed, "This agent has no ontology pack.");
        var objectType = arguments.GetProperty("objectType").GetString()!;
        var requestFilters = arguments.TryGetProperty("filters", out var filters)
            ? filters.EnumerateArray().Select(filter => new ObjectFilterRequest(
                filter.GetProperty("property").GetString()!, Operators[filter.GetProperty("operator").GetString()!],
                filter.TryGetProperty("value", out var value) ? value.Clone() : null)).ToList()
            : null;
        // Starting from a prepared variable narrows the query to its objects (Palantir's deterministic tool input).
        if (arguments.TryGetProperty("fromVariable", out var fromVariable))
        {
            var name = fromVariable.GetString()!;
            var set = context.ObjectSets?.FirstOrDefault(item => item.Name == name);
            if (set is null)
                return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments, $"There is no prepared variable named '{name}'.");
            if (set.ObjectType != objectType)
                return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments,
                    $"Variable '{name}' holds {set.ObjectType} objects; set objectType to {set.ObjectType}.");
            if (set.PrimaryKeys.Count == 0) return OntologyFunctionResult.Success($"Variable '{name}' has no {objectType} objects.");
            if (scope.Model.ObjectTypes.FirstOrDefault(type => type.ApiName == objectType)?.PrimaryKeyProperty is not { } keyProperty)
                return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments, $"'{objectType}' is not an object type of this agent.");
            (requestFilters ??= []).Add(new ObjectFilterRequest(keyProperty, OntologyFilterOperator.In,
                JsonSerializer.SerializeToElement(set.PrimaryKeys)));
        }
        var request = new ObjectQueryRequest(
            objectType,
            requestFilters,
            arguments.TryGetProperty("orderBy", out var orderBy)
                ? new ObjectSortRequest(orderBy.GetProperty("property").GetString()!,
                    orderBy.TryGetProperty("descending", out var descending) && descending.GetBoolean())
                : null,
            arguments.TryGetProperty("limit", out var limit) ? limit.GetInt32() : null,
            arguments.TryGetProperty("properties", out var properties) ? properties.EnumerateArray().Select(item => item.GetString()!).ToArray() : null,
            arguments.TryGetProperty("aggregate", out var aggregate)
                ? new ObjectAggregateRequest(Aggregates[aggregate.GetProperty("function").GetString()!],
                    aggregate.TryGetProperty("property", out var aggregateProperty) ? aggregateProperty.GetString() : null,
                    aggregate.TryGetProperty("groupBy", out var groupBy) ? groupBy.GetString() : null)
                : null,
            arguments.TryGetProperty("traverse", out var traverse)
                ? new ObjectTraverseRequest(traverse.GetProperty("fromPrimaryKey").GetString()!, traverse.GetProperty("link").GetString()!)
                : null);

        var result = await objects.QueryInScopeAsync(scope, context.UserId, request, MaxObjects, cancellationToken);
        if (!result.IsSuccess)
        {
            var code = result.Error == OntologyEngineErrors.DataAccessDenied ? OntologyFunctionErrorCodes.AccessDenied : OntologyFunctionErrorCodes.InvalidArguments;
            return OntologyFunctionResult.Failure(code, result.Error!.Message);
        }
        var response = result.Value!;
        // An interface query returns rows of several types, each tagged with its own.
        Language.ObjectTypeDefinition TypeOf(ObjectRowResponse row) =>
            scope.Model.ObjectTypes.First(item => item.ApiName == (row.ObjectType ?? response.ObjectType));
        var text = new StringBuilder();
        if (response.Aggregates is { } groups)
        {
            text.Append("Aggregate of ").Append(response.ObjectType).AppendLine(":");
            foreach (var group in groups)
                text.Append("- ").Append(group.Group is null ? "(all)" : group.Group).Append(": count ").Append(group.Count)
                    .Append(group.Value is { } number ? $", value {number.ToString("0.####", CultureInfo.InvariantCulture)}" : "").AppendLine();
        }
        // A total carries no object rows; that is not "nothing matched".
        if (response.Objects.Count == 0 && response.Aggregates is not { Count: > 0 })
            text.Append("No ").Append(response.ObjectType).AppendLine(" objects match.");
        foreach (var row in response.Objects)
        {
            var type = TypeOf(row);
            var label = $"{type.DisplayName} {row.PrimaryKey}" + (row.Title is { } title && title != row.PrimaryKey ? $" · {title}" : "");
            var values = row.Properties.GetRawText();
            var marker = context.Citations.MarkerForObject(scope.PackOf(type.ApiName), type.ApiName, row.PrimaryKey, label,
                values.Length <= 300 ? values : string.Concat(values.AsSpan(0, 299), "…"));
            var line = $"[{marker}] {label}: {values}\n";
            if (text.Length + line.Length > MaxContentLength)
            {
                text.AppendLine("[More objects omitted]");
                break;
            }
            text.Append(line);
        }
        if (response.Truncated) text.AppendLine("[Only the first results are shown; narrow the filters to see others.]");
        // Without this, models make up labels for totals and empty results, which then show as stray text.
        text.Append(response.Objects.Count > 0
            ? "Cite the objects you use as [S1], [S2], ... using the labels above."
            : "This result has no objects, so it has no labels: do not write a [S1]-style marker for it.");
        return OntologyFunctionResult.Success(text.ToString().TrimEnd());
    }
}
