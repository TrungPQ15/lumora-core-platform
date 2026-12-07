using Lumora.Core.Application.Features.Ontology.Language;

namespace Lumora.Core.Application.Features.Agents.Sessions;

// Narrows a pack's model to the object types and properties one agent may read (Phase 16, after Palantir's object query
// tool). The narrowed model drives the pack summary in the instructions, objects.query, variables and action parameters,
// so a type outside the scope does not exist for the agent. Excluded properties of a kept type are removed from its
// definition and added as a restricted group no role may see: the engine then strips them from every row and refuses
// filters, sorts and aggregates on them, even though the stored objects still hold them.
public static class AgentObjectScopeNarrowing
{
    public static OntologyModel Apply(OntologyModel model, IReadOnlyList<AgentObjectScopeEntry>? scope)
    {
        if (scope is null) return model;
        var allowed = scope.ToDictionary(entry => entry.ObjectType, entry => entry.Properties, StringComparer.Ordinal);
        var types = new List<ObjectTypeDefinition>();
        foreach (var type in model.ObjectTypes)
        {
            if (!allowed.TryGetValue(type.ApiName, out var properties)) continue;
            if (properties is null)
            {
                types.Add(type);
                continue;
            }
            // The primary key and title identify objects and links, so they always stay readable.
            var keep = properties.Append(type.PrimaryKeyProperty).Append(type.TitleProperty).ToHashSet(StringComparer.Ordinal);
            var removed = type.Properties.Where(property => !keep.Contains(property.ApiName)).Select(property => property.ApiName).ToArray();
            if (removed.Length == 0)
            {
                types.Add(type);
                continue;
            }
            var security = type.Security ?? new ObjectSecurityDefinition();
            types.Add(type with
            {
                Properties = type.Properties.Where(property => keep.Contains(property.ApiName)).ToArray(),
                Security = security with
                {
                    RestrictedProperties = [.. security.RestrictedProperties ?? [], new RestrictedPropertiesDefinition(removed, [])]
                }
            });
        }
        var kept = types.Select(type => type.ApiName).ToHashSet(StringComparer.Ordinal);
        return model with
        {
            ObjectTypes = types,
            // A link is usable only when both ends (and its join type, for many-to-many links) are in scope.
            LinkTypes = model.LinkTypes.Where(link => kept.Contains(link.Source.ObjectType) && kept.Contains(link.Target.ObjectType) &&
                (link.Through is null || kept.Contains(link.Through.ObjectType))).ToArray(),
            Datasources = model.Datasources.Where(binding => kept.Contains(binding.ObjectType)).ToArray()
        };
    }
}
