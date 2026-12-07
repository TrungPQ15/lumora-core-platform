using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Engine;

/// <summary>The person a read is evaluated for: their id, email and role on the ontology (null: none).</summary>
public sealed record OntologyCaller(Guid UserId, string? Email, OntologyRole? Role);

public interface IOntologyCallerResolver
{
    // Read fresh on every read, so a changed role or a removed membership takes effect at once (P8-D3).
    Task<OntologyCaller> ResolveAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);
}

public sealed class OntologyCallerResolver(IOntologyAccessService access, IOntologyPackRepository packs, IUserRepository users)
    : IOntologyCallerResolver
{
    public async Task<OntologyCaller> ResolveAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        var role = pack is null ? null : await access.GetRoleAsync(pack, userId, cancellationToken);
        var user = await users.GetByIdAsync(userId, cancellationToken);
        return new OntologyCaller(userId, string.IsNullOrWhiteSpace(user?.Email) ? null : user.Email, role);
    }
}

/// <summary>
/// Object security policies (P8-D2). Row conditions become ordinary object filters for the caller, so the object store
/// applies them in SQL like any objects.query filter; restricted properties are removed from what the caller sees.
/// </summary>
public static class OntologyObjectSecurity
{
    public const int MaxRowConditions = 10;
    public const int MaxRestrictedGroups = 20;

    private static readonly OntologyCaller SampleCaller = new(Guid.Empty, "caller@example.com", null);

    // The filters the policy adds for this caller: none without row conditions or when the caller's role sees every row.
    // A condition on a caller value the caller lacks (no email) matches nothing.
    public static Result<IReadOnlyList<OntologyObjectFilter>> RowFilters(
        ObjectTypeDefinition type, IReadOnlyDictionary<string, OntologyValueKind> kinds, OntologyCaller caller)
    {
        var security = type.Security;
        if (security?.Rows is not { Count: > 0 } rows || caller.Role is { } role && (security.AllRowsRoles ?? []).Contains(role))
            return Result<IReadOnlyList<OntologyObjectFilter>>.Success([]);
        var filters = new List<OntologyObjectFilter>(rows.Count);
        foreach (var row in rows)
        {
            if (!TryResolve(row.Value, caller, out var value))
                return Result<IReadOnlyList<OntologyObjectFilter>>.Success([MatchesNothing(type, kinds)]);
            var built = OntologyObjectService.BuildFilter(type, kinds, new ObjectFilterRequest(row.Property, row.Operator, value));
            if (!built.IsSuccess) return Result<IReadOnlyList<OntologyObjectFilter>>.Failure(built.Error!);
            filters.Add(built.Value!);
        }
        return Result<IReadOnlyList<OntologyObjectFilter>>.Success(filters);
    }

    public static bool HasPolicies(OntologyModel model) => model.ObjectTypes.Any(type => type.Security is not null);

    // Properties of the type the caller may not see (none without a caller: the version has no policies).
    public static IReadOnlySet<string> HiddenProperties(ObjectTypeDefinition type, OntologyCaller? caller) => caller is null
        ? new HashSet<string>(StringComparer.Ordinal)
        : HiddenFor(type, caller);

    private static IReadOnlySet<string> HiddenFor(ObjectTypeDefinition type, OntologyCaller caller) =>
        (type.Security?.RestrictedProperties ?? [])
            .Where(group => caller.Role is not { } role || !(group.VisibleTo ?? []).Contains(role))
            .SelectMany(group => group.Properties ?? [])
            .ToHashSet(StringComparer.Ordinal);

    // Publish-time check of one row condition with the engine's own filter rules; null when it is valid.
    public static string? CheckRow(ObjectTypeDefinition type, IReadOnlyDictionary<string, OntologyValueKind> kinds, RowConditionDefinition row)
    {
        if (!kinds.TryGetValue(row.Property, out var kind)) return null;
        if (CallerValues(row.Value).Any())
        {
            if (row.Operator is not (OntologyFilterOperator.Equals or OntologyFilterOperator.NotEquals or OntologyFilterOperator.In
                or OntologyFilterOperator.Contains))
                return $"A caller value works only with Equals, NotEquals, In or Contains, not {row.Operator}.";
            if (kind is not (OntologyValueKind.Text or OntologyValueKind.TextArray))
                return $"A caller value needs a text property; '{row.Property}' is {kind}.";
        }
        TryResolve(row.Value, SampleCaller, out var sample);
        var built = OntologyObjectService.BuildFilter(type, kinds, new ObjectFilterRequest(row.Property, row.Operator, sample));
        return built.IsSuccess ? null : built.Error!.Message;
    }

    // Every string in the condition value that names the caller ("$user.…"), known or not.
    public static IEnumerable<string> CallerValues(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.String } text when text.GetString()!.StartsWith(OntologyCallerValues.Prefix, StringComparison.Ordinal) =>
            [text.GetString()!],
        { ValueKind: JsonValueKind.Array } list => list.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String && item.GetString()!.StartsWith(OntologyCallerValues.Prefix, StringComparison.Ordinal))
            .Select(item => item.GetString()!).ToArray(),
        _ => []
    };

    private static bool TryResolve(JsonElement? value, OntologyCaller caller, out JsonElement? resolved)
    {
        resolved = value;
        if (value is not { } element || !CallerValues(element).Any()) return true;
        string? Resolve(string text) => text switch
        {
            OntologyCallerValues.UserId => caller.UserId.ToString(),
            OntologyCallerValues.UserEmail => string.IsNullOrWhiteSpace(caller.Email) ? null : caller.Email,
            _ => null
        };
        if (element.ValueKind == JsonValueKind.String)
        {
            if (Resolve(element.GetString()!) is not { } single) return false;
            resolved = JsonSerializer.SerializeToElement(single);
            return true;
        }
        var items = new List<JsonElement>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString()!.StartsWith(OntologyCallerValues.Prefix, StringComparison.Ordinal))
            {
                if (Resolve(item.GetString()!) is not { } text) return false;
                items.Add(JsonSerializer.SerializeToElement(text));
            }
            else items.Add(item);
        }
        resolved = JsonSerializer.SerializeToElement(items);
        return true;
    }

    // The primary key is required, so no object has it null.
    private static OntologyObjectFilter MatchesNothing(ObjectTypeDefinition type, IReadOnlyDictionary<string, OntologyValueKind> kinds) =>
        new(type.PrimaryKeyProperty, OntologyFilterOperator.IsNull, kinds.GetValueOrDefault(type.PrimaryKeyProperty, OntologyValueKind.Text), []);
}

/// <summary>
/// Applies a version's policies to stored object snapshots (the before and after of action log edits) for one caller.
/// VisibleObjects holds the objects of row-restricted types the caller can see now.
/// </summary>
public sealed class OntologySnapshotMask(OntologyModel model, OntologyCaller caller, IReadOnlySet<(string Type, string Key)> visibleObjects)
{
    // False when the caller may not see the object (the edit is left out); otherwise the snapshots without the properties
    // hidden from the caller. The object counts as visible when the caller can see it now, or when a snapshot holding
    // every property the row conditions read satisfies them (a deleted object, or one created then changed).
    public bool TryMask(string objectType, string primaryKey, JsonElement? before, JsonElement? after,
        out JsonElement? visibleBefore, out JsonElement? visibleAfter)
    {
        visibleBefore = before;
        visibleAfter = after;
        var type = model.ObjectTypes.FirstOrDefault(item => item.ApiName == objectType);
        if (type?.Security is null) return true;
        var rows = OntologyObjectSecurity.RowFilters(type, OntologyValues.KindsOf(type, model), caller);
        if (!rows.IsSuccess) return false;
        bool Visible(JsonElement? snapshot) => snapshot is { ValueKind: JsonValueKind.Object } properties &&
            rows.Value!.All(filter => properties.TryGetProperty(filter.Property, out _) && OntologyObjectEvaluator.Matches(properties, filter));
        if (rows.Value!.Count > 0 && !visibleObjects.Contains((objectType, primaryKey)) && !Visible(before) && !Visible(after)) return false;
        var hidden = OntologyObjectSecurity.HiddenProperties(type, caller);
        visibleBefore = Strip(before, hidden);
        visibleAfter = Strip(after, hidden);
        return true;
    }

    private static JsonElement? Strip(JsonElement? snapshot, IReadOnlySet<string> hidden)
    {
        if (hidden.Count == 0 || snapshot is not { ValueKind: JsonValueKind.Object } properties) return snapshot;
        var kept = new JsonObject();
        foreach (var property in properties.EnumerateObject().Where(property => !hidden.Contains(property.Name)))
            kept[property.Name] = JsonNode.Parse(property.Value.GetRawText());
        return JsonSerializer.SerializeToElement(kept);
    }
}
