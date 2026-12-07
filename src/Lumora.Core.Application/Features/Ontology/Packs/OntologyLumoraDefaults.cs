using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Packs;

// Phase 24: an item of a pack compared with its Lumora default. Key is "<Kind>:<apiName>", "spec" or "imports".
// Change: Added (not in the default), Changed, Removed (in the default, not in the pack).
public sealed record LumoraDefaultItem(string Key, string? Kind, string Name, string Change);

public sealed record LumoraDefaultStatusResponse(
    string SystemKey,
    bool FollowsDefault,
    IReadOnlyList<LumoraDefaultItem> Customized,
    bool UpdateAvailable,
    IReadOnlyList<LumoraDefaultItem> UpdateChanges,
    bool HasDraft);

public sealed record LumoraDefaultApplyResponse(Guid VersionId, int Number, IReadOnlyList<LumoraDefaultItem> Conflicts);

// Key: one item to restore; null restores the whole pack.
public sealed record RestoreLumoraDefaultRequest(string? Key = null);

/// <summary>
/// Phase 24 (P24-D2 to D4): the parts of a pack, keyed so two versions can be compared: each definition's canonical JSON,
/// the operational spec and the imports.
/// </summary>
public static class OntologyPackParts
{
    public const string Spec = "spec";
    public const string Imports = "imports";

    public static Dictionary<string, (OntologyDefinitionKind? Kind, string Name, string Text)> Of(OntologyModel model)
    {
        var parts = new Dictionary<string, (OntologyDefinitionKind?, string, string)>(StringComparer.Ordinal);
        foreach (var (kind, body) in OntologyModelCodec.Definitions(model))
        {
            var name = OntologyJson.ApiNameOf(body);
            parts[$"{kind}:{name}"] = (kind, name, OntologyModelCodec.ToBody(kind, body).RootElement.GetRawText());
        }
        if (!string.IsNullOrWhiteSpace(model.OperationalSpec)) parts[Spec] = (null, Spec, model.OperationalSpec.Trim());
        if (model.ImportList.Count > 0) parts[Imports] = (null, Imports, string.Join(",", model.ImportList.Order(StringComparer.Ordinal)));
        return parts;
    }

    // What the pack's definitions are, whatever its name or description: equal hashes mean equal content.
    public static string Hash(OntologyModel model) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        OntologyModelCodec.Serialize(OntologyModelCodec.ToFile(model with { Pack = new OntologyPackHeader("pack", "pack") })))));

    public static JsonDocument File(OntologyModel model) =>
        JsonSerializer.SerializeToDocument(OntologyModelCodec.ToFile(model), OntologyJson.Options);

    public static OntologyModel? FromFile(JsonDocument? file) =>
        file is null ? null : OntologyModelCodec.FromFile(file.RootElement, null, out _);

    // The items that differ from `from` to `to`.
    public static IReadOnlyList<LumoraDefaultItem> Diff(OntologyModel from, OntologyModel to)
    {
        var left = Of(from);
        var right = Of(to);
        var items = new List<LumoraDefaultItem>();
        foreach (var (key, part) in right)
            if (!left.TryGetValue(key, out var old)) items.Add(new(key, part.Kind?.ToString(), part.Name, "Added"));
            else if (old.Text != part.Text) items.Add(new(key, part.Kind?.ToString(), part.Name, "Changed"));
        foreach (var (key, part) in left)
            if (!right.ContainsKey(key)) items.Add(new(key, part.Kind?.ToString(), part.Name, "Removed"));
        return items.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Three-way merge (P24-D3): untouched by the pack → the new default; changed by the pack only → the pack's; changed by
    /// both → the pack's, reported as a conflict; removed by Lumora and untouched → removed; the pack's own → kept.
    /// </summary>
    public static (Dictionary<string, (OntologyDefinitionKind? Kind, string Name, string Text)> Parts, IReadOnlyList<LumoraDefaultItem> Conflicts)
        Merge(OntologyModel oldDefault, OntologyModel newDefault, OntologyModel mine)
    {
        var @base = Of(oldDefault);
        var theirs = Of(newDefault);
        var ours = Of(mine);
        var result = new Dictionary<string, (OntologyDefinitionKind?, string, string)>(StringComparer.Ordinal);
        var conflicts = new List<LumoraDefaultItem>();
        foreach (var key in @base.Keys.Concat(theirs.Keys).Concat(ours.Keys).Distinct(StringComparer.Ordinal))
        {
            var inBase = @base.TryGetValue(key, out var b);
            var inTheirs = theirs.TryGetValue(key, out var t);
            var inOurs = ours.TryGetValue(key, out var o);
            var oursChanged = inBase != inOurs || inBase && b.Text != o.Text;
            var theirsChanged = inBase != inTheirs || inBase && b.Text != t.Text;
            if (!oursChanged)
            {
                if (inTheirs) result[key] = t;
            }
            else if (!theirsChanged || inTheirs == inOurs && (!inTheirs || t.Text == o.Text))
            {
                if (inOurs) result[key] = o;
            }
            else
            {
                if (inOurs) result[key] = o;
                var part = inOurs ? o : inTheirs ? t : b;
                conflicts.Add(new LumoraDefaultItem(key, part.Kind?.ToString(), part.Name, "Changed"));
            }
        }
        return (result, conflicts.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray());
    }
}

public interface IOntologyLumoraDefaultService
{
    Task<Result<LumoraDefaultStatusResponse>> StatusAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);
    Task<Result<LumoraDefaultApplyResponse>> ApplyUpdateAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);
    Task<Result<LumoraDefaultApplyResponse>> RestoreAsync(Guid tenantId, Guid userId, Guid packId, RestoreLumoraDefaultRequest request,
        CancellationToken cancellationToken);
}

public sealed class OntologyLumoraDefaultService(
    IOntologyPackRepository packs,
    IOntologyAccessService access,
    OntologySystemPackCatalog catalog) : IOntologyLumoraDefaultService
{
    public async Task<Result<LumoraDefaultStatusResponse>> StatusAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var context = await ContextAsync(tenantId, userId, packId, OntologyAccessRequirement.View, cancellationToken);
        if (!context.IsSuccess) return Result<LumoraDefaultStatusResponse>.Failure(context.Error!);
        var (pack, current, baseModel) = context.Value!;
        var working = await WorkingModelAsync(pack, cancellationToken);
        var customized = working is null ? [] : OntologyPackParts.Diff(baseModel, working);
        var updateChanges = OntologyPackParts.Hash(baseModel) == OntologyPackParts.Hash(current) ? [] : OntologyPackParts.Diff(baseModel, current);
        return Result<LumoraDefaultStatusResponse>.Success(new LumoraDefaultStatusResponse(pack.SystemKey!, customized.Count == 0, customized,
            updateChanges.Count > 0, updateChanges, pack.Versions.Any(version => version.Status == OntologyPackVersionStatus.Draft)));
    }

    public async Task<Result<LumoraDefaultApplyResponse>> ApplyUpdateAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var context = await ContextAsync(tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (!context.IsSuccess) return Result<LumoraDefaultApplyResponse>.Failure(context.Error!);
        var (pack, current, baseModel) = context.Value!;
        var mine = await WorkingModelAsync(pack, cancellationToken) ?? baseModel;
        var (parts, conflicts) = OntologyPackParts.Merge(baseModel, current, mine);
        var draft = await DraftAsync(pack, userId, cancellationToken);
        Apply(draft, parts, null);
        pack.SystemBase = OntologyPackParts.File(current);
        pack.SystemBaseHash = OntologyPackParts.Hash(current);
        pack.UpdatedAt = draft.UpdatedAt = DateTime.UtcNow;
        await packs.SaveChangesAsync(cancellationToken);
        return Result<LumoraDefaultApplyResponse>.Success(new LumoraDefaultApplyResponse(draft.Id, draft.Number, conflicts));
    }

    public async Task<Result<LumoraDefaultApplyResponse>> RestoreAsync(Guid tenantId, Guid userId, Guid packId, RestoreLumoraDefaultRequest request,
        CancellationToken cancellationToken)
    {
        var context = await ContextAsync(tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (!context.IsSuccess) return Result<LumoraDefaultApplyResponse>.Failure(context.Error!);
        var (pack, current, _) = context.Value!;
        var defaults = OntologyPackParts.Of(current);
        var draft = await DraftAsync(pack, userId, cancellationToken);
        if (request.Key is null)
        {
            Apply(draft, defaults, null);
            pack.SystemBase = OntologyPackParts.File(current);
            pack.SystemBaseHash = OntologyPackParts.Hash(current);
        }
        else
        {
            var mine = OntologyPackParts.Of(OntologyModelCodec.FromVersion(pack, draft));
            if (!defaults.ContainsKey(request.Key) && !mine.ContainsKey(request.Key))
                return Result<LumoraDefaultApplyResponse>.Failure(OntologyErrors.DefinitionNotFound);
            if (defaults.TryGetValue(request.Key, out var item)) mine[request.Key] = item;
            else mine.Remove(request.Key);
            Apply(draft, mine, request.Key);
        }
        pack.UpdatedAt = draft.UpdatedAt = DateTime.UtcNow;
        await packs.SaveChangesAsync(cancellationToken);
        return Result<LumoraDefaultApplyResponse>.Success(new LumoraDefaultApplyResponse(draft.Id, draft.Number, []));
    }

    // The pack, the current Lumora default for it, and the default it is based on.
    private async Task<Result<(OntologyPackEntity Pack, OntologyModel Current, OntologyModel Base)>> ContextAsync(Guid tenantId, Guid userId,
        Guid packId, OntologyAccessRequirement requirement, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(packs, access, tenantId, userId, packId, requirement, cancellationToken);
        if (error is not null) return Result<(OntologyPackEntity, OntologyModel, OntologyModel)>.Failure(error);
        var shipped = catalog.Packs.FirstOrDefault(item => item.ApiName == pack!.SystemKey)?.Model;
        if (pack!.SystemKey is null || shipped is null)
            return Result<(OntologyPackEntity, OntologyModel, OntologyModel)>.Failure(OntologyErrors.Invalid("ONTOLOGY_NO_LUMORA_DEFAULT", "This ontology has no Lumora default."));
        var current = shipped with { Pack = OntologyModelCodec.Header(pack) };
        var @base = OntologyPackParts.FromFile(pack.SystemBase) ?? current;
        return Result<(OntologyPackEntity, OntologyModel, OntologyModel)>.Success((pack, current, @base with { Pack = current.Pack }));
    }

    // The draft when there is one, else the latest published version.
    private async Task<OntologyModel?> WorkingModelAsync(OntologyPackEntity pack, CancellationToken cancellationToken)
    {
        var draft = pack.Versions.FirstOrDefault(version => version.Status == OntologyPackVersionStatus.Draft);
        var version = draft is not null
            ? await packs.GetVersionAsync(pack.TenantId, pack.Id, draft.Id, true, cancellationToken)
            : await packs.GetLatestPublishedAsync(pack.TenantId, pack.Id, cancellationToken);
        return version is null ? null : OntologyModelCodec.FromVersion(pack, version);
    }

    // The pack's draft (tracked, with definitions), created from the latest version when there is none.
    private async Task<OntologyPackVersionEntity> DraftAsync(OntologyPackEntity pack, Guid userId, CancellationToken cancellationToken)
    {
        var existing = pack.Versions.FirstOrDefault(version => version.Status == OntologyPackVersionStatus.Draft);
        if (existing is not null) return (await packs.GetVersionAsync(pack.TenantId, pack.Id, existing.Id, true, cancellationToken))!;
        var now = DateTime.UtcNow;
        var latest = pack.Versions.MaxBy(version => version.Number);
        var draft = OntologyPackCommandService.NewVersion(pack, (latest?.Number ?? 0) + 1, null, userId, now);
        if (latest is not null)
        {
            var source = (await packs.GetVersionAsync(pack.TenantId, pack.Id, latest.Id, true, cancellationToken))!;
            draft.OperationalSpec = source.OperationalSpec;
            draft.Imports = [.. source.Imports];
            foreach (var definition in source.Definitions)
                draft.Definitions.Add(OntologyPackCommandService.NewDefinition(draft, definition.Kind, definition.ApiName,
                    JsonDocument.Parse(definition.Body.RootElement.GetRawText()), now));
        }
        packs.AddVersion(draft);
        return draft;
    }

    // Makes the draft hold exactly these parts (or only changes `onlyKey`).
    private void Apply(OntologyPackVersionEntity draft, IReadOnlyDictionary<string, (OntologyDefinitionKind? Kind, string Name, string Text)> parts,
        string? onlyKey)
    {
        var now = DateTime.UtcNow;
        bool Touches(string key) => onlyKey is null || key == onlyKey;
        foreach (var definition in draft.Definitions.ToArray())
        {
            var key = $"{definition.Kind}:{definition.ApiName}";
            if (!Touches(key)) continue;
            if (!parts.TryGetValue(key, out var part))
            {
                draft.Definitions.Remove(definition);
                packs.RemoveDefinition(definition);
            }
            else if (definition.Body.RootElement.GetRawText() != part.Text)
            {
                definition.Body = JsonDocument.Parse(part.Text);
                definition.UpdatedAt = now;
            }
        }
        foreach (var (key, part) in parts)
        {
            if (!Touches(key) || part.Kind is not { } kind || draft.Definitions.Any(item => item.Kind == kind && item.ApiName == part.Name)) continue;
            var definition = OntologyPackCommandService.NewDefinition(draft, kind, part.Name, JsonDocument.Parse(part.Text), now);
            draft.Definitions.Add(definition);
            packs.AddDefinition(definition);
        }
        if (Touches(OntologyPackParts.Spec))
            draft.OperationalSpec = parts.TryGetValue(OntologyPackParts.Spec, out var spec) ? spec.Text : null;
        if (Touches(OntologyPackParts.Imports))
            draft.Imports = parts.TryGetValue(OntologyPackParts.Imports, out var imports) ? [.. imports.Text.Split(',')] : [];
    }
}
