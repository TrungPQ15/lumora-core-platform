using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Packs;

/// <summary>An ontology an agent chose: the published version it reads, already narrowed to the actions it may propose.</summary>
public sealed record OntologySelectedPack(Guid PackId, Guid VersionId, int VersionNumber, OntologyModel Model);

/// <summary>
/// A pack's model with what it imports (P23-D5) or, for an agent, all its chosen ontologies together (P25-D1). TypePacks names the pack
/// each object type that is not the pack's own comes from; objects of those types are stored or read under that pack and
/// need Viewer there. Issues are errors about the imports themselves (missing, cyclic, conflicting).
/// </summary>
public sealed record OntologyComposition(OntologyModel Model, IReadOnlyDictionary<string, Guid> TypePacks, IReadOnlyList<OntologyIssue> Issues,
    // "kind:name" → the pack it came from (the empty GUID for the pack's own definitions).
    IReadOnlyDictionary<string, Guid>? NameOrigins = null,
    // Agent ontologies only (Phase 25): every pack that contributed, chosen ones first, and where each action is defined.
    IReadOnlyList<OntologyContextPack>? Packs = null,
    IReadOnlyDictionary<string, OntologyPackVersionRef>? ActionPacks = null)
{
    public static OntologyComposition Own(OntologyModel model) => new(model, new Dictionary<string, Guid>(), []);

    public bool IsImported(string objectType) => TypePacks.ContainsKey(objectType);
}

public interface IOntologyModelComposer
{
    // The model with the latest published versions of the packs it imports (recursively).
    Task<OntologyComposition> ComposeAsync(Guid tenantId, Guid packId, OntologyModel own, CancellationToken cancellationToken);

    // Every chosen ontology with its imports: object types, links, value types, interfaces, bindings, actions and
    // functions. All count alike; a name two packs define differently is an issue and the first one chosen keeps it.
    Task<OntologyComposition> CombineAsync(Guid tenantId, IReadOnlyList<OntologySelectedPack> selected, CancellationToken cancellationToken);

    // Errors for a draft that imports packs: the composition's issues plus actions and automations that would change an
    // imported type.
    IReadOnlyList<OntologyIssue> WriteIssues(OntologyModel own, OntologyComposition composition);
}

public sealed class OntologyModelComposer(IOntologyPackRepository packs) : IOntologyModelComposer
{
    public const int MaxImports = 5;
    public const int MaxDepth = 3;
    // A bound on one request, far above what the instructions have room for.
    public const int MaxAgentPacks = 50;

    public async Task<OntologyComposition> ComposeAsync(Guid tenantId, Guid packId, OntologyModel own, CancellationToken cancellationToken)
    {
        if (own.ImportList.Count == 0) return OntologyComposition.Own(own);
        var state = new State(own, packId);
        await ImportAsync(tenantId, state, own, [own.Pack.ApiName], 1, cancellationToken);
        return state.Result();
    }

    public async Task<OntologyComposition> CombineAsync(Guid tenantId, IReadOnlyList<OntologySelectedPack> selected,
        CancellationToken cancellationToken)
    {
        if (selected.Count == 0) throw new ArgumentException("Choose at least one ontology.", nameof(selected));
        var first = selected[0];
        var actions = first.Model.ActionTypes.ToDictionary(item => item.ApiName,
            _ => new OntologyPackVersionRef(first.PackId, first.VersionId), StringComparer.Ordinal);
        // One ontology reads as it is (the cached model itself when it imports nothing).
        if (selected.Count == 1)
            return await ComposeAsync(tenantId, first.PackId, first.Model, cancellationToken) with { ActionPacks = actions };
        var state = new State(first.Model, first.PackId) { Remedy = "choose only one" };
        state.Describe(first.PackId, first.Model, first.VersionNumber, first.Model.OperationalSpec);
        // The chosen packs' own definitions come first, so a pinned version wins over the same pack read as an import.
        foreach (var pack in selected.Skip(1))
        {
            state.Imported.Add(pack.Model.Pack.ApiName);
            state.Describe(pack.PackId, pack.Model, pack.VersionNumber, pack.Model.OperationalSpec);
            state.Merge(OntologyComposition.Own(pack.Model), pack.PackId, pack.Model.Pack.ApiName);
            foreach (var action in state.MergeLogic(pack.Model, pack.PackId))
                actions[action] = new OntologyPackVersionRef(pack.PackId, pack.VersionId);
        }
        foreach (var pack in selected)
            await ImportAsync(tenantId, state, pack.Model, [pack.Model.Pack.ApiName], 1, cancellationToken);
        var result = state.Result();
        // The first pack is where unlisted types are read, so its own types are not in TypePacks.
        return result with { Packs = state.Packs, ActionPacks = actions };
    }

    public IReadOnlyList<OntologyIssue> WriteIssues(OntologyModel own, OntologyComposition composition)
    {
        var issues = new List<OntologyIssue>(composition.Issues);
        foreach (var action in own.ActionTypes)
            foreach (var rule in action.Rules ?? [])
                if (rule.ObjectType is { } type && composition.IsImported(type))
                    issues.Add(Error($"actionTypes.{action.ApiName}.rules", $"'{type}' comes from an imported pack; actions cannot change it."));
        foreach (var automation in own.AutomationList)
            if (automation.Trigger.ObjectType is { } type && composition.IsImported(type))
                issues.Add(Error($"automations.{automation.ApiName}.trigger", $"'{type}' comes from an imported pack; automations cannot watch it."));
        return issues;
    }

    private async Task ImportAsync(Guid tenantId, State state, OntologyModel model, IReadOnlyList<string> chain, int depth,
        CancellationToken cancellationToken)
    {
        var imports = model.ImportList;
        if (imports.Count > MaxImports)
            state.Issues.Add(Error($"imports", $"{model.Pack.ApiName} imports more than {MaxImports} packs."));
        foreach (var name in imports.Take(MaxImports))
        {
            if (chain.Contains(name, StringComparer.Ordinal))
            {
                state.Issues.Add(Error($"imports.{name}", $"Importing {name} would form a cycle ({string.Join(" → ", chain.Append(name))})."));
                continue;
            }
            if (depth > MaxDepth)
            {
                state.Issues.Add(Error($"imports.{name}", $"Imports can be at most {MaxDepth} levels deep."));
                continue;
            }
            if (state.Imported.Contains(name)) continue;
            var pack = await packs.GetByApiNameAsync(tenantId, name, cancellationToken);
            var version = pack is null || pack.ArchivedAt is not null ? null : await packs.GetLatestPublishedAsync(tenantId, pack.Id, cancellationToken);
            if (pack is null || version is null)
            {
                state.Issues.Add(Error($"imports.{name}", $"There is no published pack named '{name}'."));
                continue;
            }
            state.Imported.Add(name);
            var imported = OntologyModelCodec.FromVersion(pack, version);
            // An import brings no operational spec: only the ontologies an agent chose speak in it.
            state.Describe(pack.Id, imported, version.Number, null);
            state.Merge(OntologyComposition.Own(imported), pack.Id, pack.ApiName);
            await ImportAsync(tenantId, state, imported, [.. chain, name], depth + 1, cancellationToken);
        }
    }

    private sealed class State
    {
        private readonly OntologyModel _base;
        private readonly List<ValueTypeDefinition> _valueTypes;
        private readonly List<ObjectTypeDefinition> _objectTypes;
        private readonly List<LinkTypeDefinition> _linkTypes;
        private readonly List<DatasourceBindingDefinition> _datasources;
        private readonly List<InterfaceDefinition> _interfaces;
        private readonly List<ActionTypeDefinition> _actionTypes;
        private readonly List<FunctionDefinition> _functions;
        private readonly Dictionary<string, Guid> _typePacks;
        // Which pack each name came from (own pack: the empty GUID), so the same pack read twice is not a conflict.
        private readonly Dictionary<string, Guid> _owners = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _ownerNames = new(StringComparer.Ordinal);

        public List<OntologyIssue> Issues { get; } = [];
        // What the reader can do about a name conflict besides renaming: pack authors import, agent editors choose.
        public string Remedy { get; init; } = "import only one";
        public HashSet<string> Imported { get; } = new(StringComparer.Ordinal);
        public List<OntologyContextPack> Packs { get; } = [];

        public void Describe(Guid packId, OntologyModel model, int versionNumber, string? operationalSpec)
        {
            if (Packs.All(item => item.PackId != packId))
                Packs.Add(new OntologyContextPack(packId, model.Pack.ApiName, model.Pack.DisplayName, model.Pack.Description,
                    versionNumber, operationalSpec));
        }

        // Adds another chosen pack's actions and functions; returns the action names it contributed.
        public IReadOnlyList<string> MergeLogic(OntologyModel model, Guid packId)
        {
            var added = new List<string>();
            foreach (var item in model.ActionTypes)
                if (Claim("action", item.ApiName, packId, model.Pack.ApiName))
                {
                    _actionTypes.Add(item);
                    added.Add(item.ApiName);
                }
            foreach (var item in model.Functions)
                if (Claim("function", item.ApiName, packId, model.Pack.ApiName)) _functions.Add(item);
            return added;
        }

        public State(OntologyModel own, Guid packId) : this(OntologyComposition.Own(own), packId)
        {
            Imported.Add(own.Pack.ApiName);
        }

        // The pack's own names carry its ID, so another pack that imports this one again is not a conflict.
        public State(OntologyComposition start, Guid packId)
        {
            _base = start.Model;
            _valueTypes = [.. start.Model.ValueTypes];
            _objectTypes = [.. start.Model.ObjectTypes];
            _linkTypes = [.. start.Model.LinkTypes];
            _datasources = [.. start.Model.Datasources];
            _interfaces = [.. start.Model.InterfaceList];
            _actionTypes = [.. start.Model.ActionTypes];
            _functions = [.. start.Model.Functions];
            _typePacks = new Dictionary<string, Guid>(start.TypePacks, StringComparer.Ordinal);
            Issues.AddRange(start.Issues);
            void Own(string kind, string name)
            {
                var key = $"{kind}:{name}";
                _owners[key] = start.NameOrigins?.TryGetValue(key, out var origin) == true && origin != Guid.Empty ? origin : packId;
                _ownerNames[key] = _base.Pack.ApiName;
            }
            foreach (var item in _valueTypes) Own("value", item.ApiName);
            foreach (var item in _objectTypes) Own("type", item.ApiName);
            foreach (var item in _linkTypes) Own("link", item.ApiName);
            foreach (var item in _interfaces) Own("interface", item.ApiName);
            foreach (var item in _actionTypes) Own("action", item.ApiName);
            foreach (var item in _functions) Own("function", item.ApiName);
        }

        // Adds what another pack defines; names that pack itself imported keep their own origin.
        public void Merge(OntologyComposition other, Guid packId, string packName)
        {
            Guid OriginOf(string kind, string name) =>
                other.NameOrigins?.TryGetValue($"{kind}:{name}", out var origin) == true && origin != Guid.Empty ? origin : packId;
            var model = other.Model;
            foreach (var item in model.ValueTypes)
                if (Claim("value", item.ApiName, OriginOf("value", item.ApiName), packName)) _valueTypes.Add(item);
            foreach (var item in model.InterfaceList)
                if (Claim("interface", item.ApiName, OriginOf("interface", item.ApiName), packName)) _interfaces.Add(item);
            foreach (var item in model.ObjectTypes)
            {
                var origin = OriginOf("type", item.ApiName);
                if (!Claim("type", item.ApiName, origin, packName)) continue;
                _objectTypes.Add(item);
                _typePacks[item.ApiName] = origin;
                if (model.Datasources.FirstOrDefault(binding => binding.ObjectType == item.ApiName) is { } binding) _datasources.Add(binding);
            }
            foreach (var item in model.LinkTypes)
                if (Claim("link", item.ApiName, OriginOf("link", item.ApiName), packName)) _linkTypes.Add(item);
        }

        // True when the name is new; the same origin again is skipped quietly; another origin is a conflict.
        private bool Claim(string kind, string name, Guid origin, string packName)
        {
            var key = $"{kind}:{name}";
            if (!_owners.TryGetValue(key, out var existing))
            {
                _owners[key] = origin;
                _ownerNames[key] = packName;
                return true;
            }
            if (existing != origin)
                Issues.Add(Error($"imports.{packName}",
                    $"'{name}' is defined in both {_ownerNames[key]} and {packName}; rename one of them or {Remedy}."));
            return false;
        }

        public OntologyComposition Result() => new(_base with
        {
            ValueTypes = _valueTypes,
            ObjectTypes = _objectTypes,
            LinkTypes = _linkTypes,
            Datasources = _datasources,
            Interfaces = _interfaces.Count == 0 ? null : _interfaces,
            ActionTypes = _actionTypes,
            Functions = _functions
        }, _typePacks, Issues, _owners);
    }

    private static OntologyIssue Error(string path, string message) =>
        new(OntologyIssueSeverity.Error, OntologyIssueCodes.UnknownReference, path, message);
}
