using System.Collections.Concurrent;
using System.Reflection;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Ontology.Packs;

/// <summary>
/// Phase 23 (P23-D4): an ontology that ships with the code. Model and Mapping are Turtle (OWL and R2RML with Lumora's
/// mapping terms); Database names the configured database its Sql bindings read when the mapping does not say.
/// </summary>
public sealed record OntologySystemPackRegistration(
    string ApiName,
    string DisplayName,
    string? Description,
    Func<string> Model,
    Func<string>? Mapping,
    string Database,
    // Object types holding one person's records (type API name → the property with the user ID): someone the pack is
    // shared with as a Viewer sees only their own rows; Editors, Owners and ontology managers see all of them.
    IReadOnlyDictionary<string, string>? PersonalRows = null);

public static class OntologySystemPacks
{
    // The product's own database (configured as "OntologyDatabases:app", Shared), which system packs read.
    public const string AppDatabase = "app";
}

public static class OntologySystemPackServiceCollectionExtensions
{
    /// <summary>
    /// Ships an ontology with the code. Each tenant gets it as a read-only pack, published again when its content changes.
    /// Register a pack after the packs it imports (Core registers lumora_core first).
    /// </summary>
    public static IServiceCollection AddLumoraOntologyPack(this IServiceCollection services, OntologySystemPackRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        services.AddSingleton(registration);
        return services;
    }

    /// <summary>Reads an embedded resource (by file name suffix) as text.</summary>
    public static string ReadResource(Assembly assembly, string fileName)
    {
        var name = assembly.GetManifestResourceNames().FirstOrDefault(item => item.EndsWith(fileName, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"The embedded resource '{fileName}' is missing from {assembly.GetName().Name}.");
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

public sealed record OntologySystemPack(string ApiName, OntologyModel? Model, string? ContentHash, string? Error,
    IReadOnlyList<string> Warnings);

/// <summary>The shipped packs converted once per process, in registration order (imports resolved by ontology IRI).</summary>
public sealed class OntologySystemPackCatalog
{
    private readonly Lazy<IReadOnlyList<OntologySystemPack>> _packs;

    public OntologySystemPackCatalog(IEnumerable<OntologySystemPackRegistration> registrations) =>
        _packs = new Lazy<IReadOnlyList<OntologySystemPack>>(() => Build(registrations.ToArray()));

    public IReadOnlyList<OntologySystemPack> Packs => _packs.Value;

    private static IReadOnlyList<OntologySystemPack> Build(IReadOnlyList<OntologySystemPackRegistration> registrations)
    {
        var result = new List<OntologySystemPack>();
        var classes = new Dictionary<string, string>(StringComparer.Ordinal);      // class IRI → API name, of earlier packs
        var ontologies = new Dictionary<string, string>(StringComparer.Ordinal);   // ontology IRI → pack API name
        foreach (var registration in registrations.DistinctBy(item => item.ApiName))
        {
            var header = new OntologyPackHeader(registration.ApiName, registration.DisplayName, registration.Description,
                Groups: ["Lumora"]);
            var converted = OntologyTurtleConverter.Convert(registration.Model(), registration.Mapping?.Invoke(), header,
                new OntologyTurtleContext(classes, registration.Database));
            if (converted.Model is null)
            {
                result.Add(new OntologySystemPack(registration.ApiName, null, null, converted.Error, []));
                continue;
            }
            var imports = converted.Imports.Select(iri => ontologies.GetValueOrDefault(iri)).OfType<string>().ToArray();
            var model = converted.Model with { Imports = imports.Length == 0 ? null : imports };
            if (registration.PersonalRows is { Count: > 0 } personal)
                model = model with
                {
                    ObjectTypes = model.ObjectTypes.Select(type => personal.TryGetValue(type.ApiName, out var property)
                        ? type with
                        {
                            Security = new ObjectSecurityDefinition(
                                [new RowConditionDefinition(property, Domain.Interfaces.OntologyFilterOperator.Equals,
                                    global::System.Text.Json.JsonSerializer.SerializeToElement(OntologyCallerValues.UserId))],
                                [OntologyRole.Editor, OntologyRole.Owner])
                        }
                        : type).ToList()
                };
            var issues = OntologyModelValidator.ValidateStructure(model).Where(issue => issue.Severity == OntologyIssueSeverity.Error)
                .Select(issue => $"{issue.Path}: {issue.Message}").ToArray();
            result.Add(issues.Length > 0
                ? new OntologySystemPack(registration.ApiName, null, null, string.Join(" ", issues.Take(5)), converted.Report?.Warnings ?? [])
                : new OntologySystemPack(registration.ApiName, model, OntologyModelCodec.ContentHash(model), null, converted.Report?.Warnings ?? []));
            foreach (var (apiName, iri) in converted.ClassIris) classes.TryAdd(iri, apiName);
            if (OntologyIri(registration.Model()) is { } ontologyIri) ontologies[ontologyIri] = registration.ApiName;
        }
        return result;
    }

    // The subject of "a owl:Ontology" in the model, read with the Turtle reader.
    private static string? OntologyIri(string model)
    {
        var read = Lumora.AI.Platform.Ingestion.TurtleReader.Read(model);
        return read.IsSuccess
            ? read.Triples!.FirstOrDefault(t => t.Predicate == Lumora.AI.Platform.Ingestion.TurtleReader.RdfType &&
                t.Object.Value == "http://www.w3.org/2002/07/owl#Ontology")?.Subject.Value
            : null;
    }
}

public interface IOntologySystemPackSync
{
    // Creates or re-publishes the tenant's copies of the shipped packs when their content changed. Cheap after the first call.
    Task EnsureAsync(Guid tenantId, CancellationToken cancellationToken);
}

public sealed class OntologySystemPackSync(
    OntologySystemPackCatalog catalog,
    IOntologyPackRepository packs,
    ILogger<OntologySystemPackSync> logger) : IOntologySystemPackSync
{
    // Tenants already checked in this process, with the content they were checked against.
    private static readonly ConcurrentDictionary<Guid, string> Checked = new();

    public async Task EnsureAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var shipped = catalog.Packs;
        if (shipped.Count == 0) return;
        var stamp = string.Join(",", shipped.Select(pack => pack.ContentHash ?? pack.Error));
        if (Checked.TryGetValue(tenantId, out var done) && done == stamp) return;
        var complete = true;
        foreach (var system in shipped)
        {
            if (system.Model is null)
            {
                logger.LogError("A shipped ontology could not be read. Pack={Pack}, Error={Error}", system.ApiName, system.Error);
                continue;
            }
            complete &= await EnsurePackAsync(tenantId, system, cancellationToken);
        }
        if (complete) Checked[tenantId] = stamp;
    }

    private async Task<bool> EnsurePackAsync(Guid tenantId, OntologySystemPack system, CancellationToken cancellationToken)
    {
        var model = system.Model!;
        var defaultHash = OntologyPackParts.Hash(model);
        var now = DateTime.UtcNow;
        var pack = await packs.GetByApiNameAsync(tenantId, system.ApiName, cancellationToken);
        if (pack is not null && pack.SystemKey is null)
        {
            // A tenant pack already uses the name; it is left alone.
            logger.LogWarning("A tenant ontology uses a shipped pack's name; the shipped pack is not added. TenantId={TenantId}, Pack={Pack}",
                tenantId, system.ApiName);
            return true;
        }
        if (pack is not null && pack.SystemBaseHash == defaultHash) return true;
        if (pack is null)
        {
            pack = new OntologyPackEntity
            {
                TenantId = tenantId,
                ApiName = system.ApiName,
                DisplayName = model.Pack.DisplayName,
                Description = model.Pack.Description,
                Groups = [.. model.Pack.Groups ?? []],
                SystemKey = system.ApiName,
                CreatedByUserId = Guid.Empty,
                CreatedAt = now,
                UpdatedAt = now
            };
            packs.Add(pack);
        }
        else
        {
            // Phase 24 (P24-D2): a pack someone changed keeps its changes; the new default waits to be applied from the pack page.
            var latest = await packs.GetLatestPublishedAsync(tenantId, pack.Id, cancellationToken);
            var latestModel = latest is null ? null : OntologyModelCodec.FromVersion(latest.Pack, latest);
            var latestHash = latestModel is null ? null : OntologyPackParts.Hash(latestModel);
            // Packs made before Phase 24 have no recorded default: the last version Lumora published is it.
            var baseHash = pack.SystemBaseHash ?? (latest?.PublishedByUserId == Guid.Empty ? latestHash : null);
            var customized = pack.Versions.Any(version => version.Status == OntologyPackVersionStatus.Draft) || latestHash != baseHash;
            if (customized)
            {
                if (pack.SystemBase is null && latestModel is not null && latest!.PublishedByUserId == Guid.Empty)
                {
                    pack.SystemBase = OntologyPackParts.File(latestModel);
                    pack.SystemBaseHash = latestHash;
                    await packs.SaveChangesAsync(cancellationToken);
                }
                return true;
            }
        }

        var version = OntologyPackCommandService.NewVersion(pack, (pack.Versions.Count == 0 ? 0 : pack.Versions.Max(item => item.Number)) + 1,
            model.OperationalSpec, Guid.Empty, now);
        version.Imports = [.. model.ImportList];
        foreach (var (kind, body) in OntologyModelCodec.Definitions(model))
            version.Definitions.Add(OntologyPackCommandService.NewDefinition(version, kind, OntologyJson.ApiNameOf(body),
                OntologyModelCodec.ToBody(kind, body), now));
        version.Status = OntologyPackVersionStatus.Published;
        version.PublishedAt = now;
        version.PublishedByUserId = Guid.Empty;
        version.ContentHash = system.ContentHash;
        pack.SystemBase = OntologyPackParts.File(model);
        pack.SystemBaseHash = defaultHash;
        pack.UpdatedAt = now;
        packs.AddVersion(version);
        if (await packs.SaveChangesAsync(cancellationToken))
        {
            logger.LogInformation("Shipped ontology published for a tenant. TenantId={TenantId}, Pack={Pack}, Version={Version}",
                tenantId, system.ApiName, version.Number);
            return true;
        }
        // Another request added it at the same time; the next call checks again.
        return false;
    }
}
