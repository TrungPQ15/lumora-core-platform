using System.Collections.Concurrent;
using System.Text.Json;
using Lumora.AI.Platform.Ingestion;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Ontology.Integrations;

public sealed record ConnectorSyncResponse(string ObjectType, string Connector, string? Path, OntologySourceFileStatus Status,
    int ObjectCount, int ErrorCount, string? ErrorMessage, DateTime? SyncedAt, bool CurrentVersion);

public interface IOntologyConnectorSyncService
{
    // Worker: queues External types whose latest version is not synced yet or whose data is older than the interval.
    Task<int> QueueDueAsync(DateTime now, CancellationToken cancellationToken);

    // Worker: syncs one queued type; false when none was queued.
    Task<bool> SyncNextAsync(CancellationToken cancellationToken);

    // A pack's External types and their sync state (workspace Viewer).
    Task<Result<IReadOnlyList<ConnectorSyncResponse>>> ListAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);

    // Queues every External type of the pack now (workspace Editor).
    Task<Result<IReadOnlyList<ConnectorSyncResponse>>> SyncNowAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);
}

/// <summary>
/// Reads External object types from registered REST connectors (P8-D7, read-only): GET {baseUrl}/{path} with the
/// credential from configuration, JSON records mapped through the binding like file rows, then every object of the type
/// replaced in one transaction. The connector's host must be on the tenant allow-list at every sync.
/// </summary>
public sealed class OntologyConnectorSyncService(
    IOntologyIntegrationRepository integrations,
    IOntologyAutomationRepository versions,
    IOntologyPackRepository packs,
    IOntologyObjectRepository objects,
    IOntologyAccessService workspaceAccess,
    IOntologyOutboundSender outbound,
    IConfiguration configuration,
    ILogger<OntologyConnectorSyncService> logger,
    TimeProvider? clock = null) : IOntologyConnectorSyncService
{
    public const int MaxResponseBytes = 10 * 1024 * 1024;
    public const int MaxRecords = 50_000;
    public const int MaxPages = 100;
    // Client credential tokens, per connector, until shortly before they expire.
    private static readonly ConcurrentDictionary<Guid, (string Token, DateTime ExpiresAt)> Tokens = new();
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(1);
    public static readonly TimeSpan SyncLease = TimeSpan.FromMinutes(10);
    private static readonly string[] RecordFields = ["items", "data", "value", "records", "results"];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<int> QueueDueAsync(DateTime now, CancellationToken cancellationToken)
    {
        var queued = 0;
        foreach (var (pack, version) in await versions.ListLatestVersionsWithAsync(OntologyDefinitionKind.Datasource, cancellationToken))
        {
            var model = OntologyModelCodec.FromVersion(pack, version);
            foreach (var binding in model.Datasources.Where(item => item.Kind == OntologyBackingSourceKind.External))
            {
                var sync = await integrations.GetSyncAsync(pack.TenantId, pack.Id, binding.ObjectType, cancellationToken);
                if (sync is null)
                {
                    integrations.Add(new OntologyConnectorSyncEntity
                    {
                        TenantId = pack.TenantId,
                        PackId = pack.Id,
                        ObjectType = binding.ObjectType,
                        RequestedByUserId = version.PublishedByUserId ?? Guid.Empty,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                    queued++;
                }
                else if (sync.Status is OntologySourceFileStatus.Indexed or OntologySourceFileStatus.Failed &&
                         (sync.SyncedVersionId != version.Id || sync.UpdatedAt < now - RefreshInterval))
                {
                    sync.Status = OntologySourceFileStatus.Queued;
                    sync.UpdatedAt = now;
                    queued++;
                }
            }
        }
        if (queued > 0) await integrations.TrySaveChangesAsync(cancellationToken);
        return queued;
    }

    public async Task<bool> SyncNextAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var sync = await integrations.ClaimNextSyncAsync(now, now - SyncLease, cancellationToken);
        if (sync is null) return false;
        try
        {
            await SyncAsync(sync, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Connector sync failed. SyncId={SyncId}, ErrorType={ErrorType}", sync.Id, exception.GetType().Name);
            Fail(sync, "Something went wrong while syncing; it will be tried again.");
        }
        sync.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
        await integrations.TrySaveChangesAsync(CancellationToken.None);
        return true;
    }

    private async Task SyncAsync(OntologyConnectorSyncEntity sync, CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(sync.TenantId, sync.PackId, cancellationToken);
        var version = pack is null ? null : await packs.GetLatestPublishedAsync(sync.TenantId, sync.PackId, cancellationToken);
        var model = version is null ? null : OntologyModelCodec.FromVersion(pack!, version);
        var binding = model?.Datasources.FirstOrDefault(item => item.ObjectType == sync.ObjectType && item.Kind == OntologyBackingSourceKind.External);
        if (binding is null)
        {
            Fail(sync, "The latest published version no longer reads this type from a connector.");
            return;
        }
        var connector = await integrations.GetConnectorByNameAsync(sync.TenantId, binding.Source, cancellationToken);
        if (connector is null || connector.DisabledAt is not null)
        {
            Fail(sync, $"No connector named '{binding.Source}' is registered for this tenant.");
            return;
        }
        var url = $"{connector.BaseUrl.TrimEnd('/')}/{(binding.Path ?? "").TrimStart('/')}";
        if (await OntologyOutboundPolicy.CheckAsync(integrations, sync.TenantId, url, cancellationToken) is { } refused)
        {
            Fail(sync, refused.Message);
            return;
        }
        var headers = new Dictionary<string, string> { ["Accept"] = "application/json" };
        if (connector.CredentialReference is { } reference)
        {
            var credential = await CredentialAsync(sync.TenantId, connector, reference, cancellationToken);
            if (credential.Error is not null)
            {
                Fail(sync, credential.Error);
                return;
            }
            headers[credential.Header!] = credential.Value!;
        }
        // Pages follow the binding's next field: an absolute URL on the connector's host, or a cursor parameter (P9-D2).
        var records = new List<JsonElement>();
        var next = new Uri(url);
        for (var page = 0; next is not null; page++)
        {
            if (page == MaxPages)
            {
                Fail(sync, $"The connector returned more than {MaxPages} pages.");
                return;
            }
            var response = await outbound.SendAsync(new OutboundRequest(HttpMethod.Get, next, headers, null, MaxResponseBytes), cancellationToken);
            if (response.StatusCode is not (>= 200 and < 300) || response.Body is null)
            {
                Fail(sync, response.StatusCode is { } status ? $"The connector answered {status}." : $"The connector could not be reached ({response.ErrorCode}).");
                return;
            }
            var pageRecords = Records(response.Body, binding.RecordsField, out var problem);
            if (pageRecords is null)
            {
                Fail(sync, problem!);
                return;
            }
            records.AddRange(pageRecords);
            if (records.Count > MaxRecords)
            {
                Fail(sync, $"The connector returned more than {MaxRecords} records.");
                return;
            }
            next = NextPage(response.Body, binding, new Uri(url), out var pageProblem);
            if (pageProblem is not null)
            {
                Fail(sync, pageProblem);
                return;
            }
        }
        var result = OntologyIndexer.IndexBindings(model!, [binding with { Sheet = null, HeaderRow = 1 }], [ToSheet(records)]);
        var now = _clock.GetUtcNow().UtcDateTime;
        await objects.ReplaceForTypeAsync(sync.TenantId, sync.PackId, sync.ObjectType, result.Objects.Select(item => new OntologyObjectEntity
        {
            TenantId = sync.TenantId,
            PackId = sync.PackId,
            ObjectType = item.ObjectType,
            PrimaryKey = item.PrimaryKey,
            Title = item.Title,
            Properties = JsonSerializer.SerializeToDocument(item.Properties),
            CreatedAt = now,
            UpdatedAt = now
        }).ToArray(), cancellationToken);
        sync.Status = OntologySourceFileStatus.Indexed;
        sync.SyncedVersionId = version!.Id;
        sync.ObjectCount = result.Objects.Count;
        sync.ErrorCount = result.ErrorCount;
        sync.ErrorMessage = result.Errors.FirstOrDefault() is { } first ? $"Record {first.Row - 1}: {first.Message}" : null;
        sync.SyncedAt = now;
    }

    // The array of records: the response itself, the named field, or a conventional one.
    public static IReadOnlyList<JsonElement>? Records(string body, string? field, out string? problem)
    {
        problem = null;
        JsonElement root;
        try
        {
            root = JsonDocument.Parse(body).RootElement.Clone();
        }
        catch (JsonException)
        {
            problem = "The connector did not answer with JSON.";
            return null;
        }
        var array = root.ValueKind == JsonValueKind.Array ? root
            : field is not null ? Path(root, field)
            : RecordFields.Select(name => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) ? value : default)
                .FirstOrDefault(value => value.ValueKind == JsonValueKind.Array);
        if (array.ValueKind != JsonValueKind.Array)
        {
            problem = field is null ? "The answer has no array of records; set recordsField." : $"'{field}' is not an array of records.";
            return null;
        }
        if (array.GetArrayLength() > MaxRecords)
        {
            problem = $"The connector returned more than {MaxRecords} records.";
            return null;
        }
        return array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).ToArray();
    }


    // The next page's URL, or null at the end. An absolute next link must stay on the first page's host and scheme.
    public static Uri? NextPage(string body, DatasourceBindingDefinition binding, Uri first, out string? problem)
    {
        problem = null;
        if (binding.NextField is not { Length: > 0 } field) return null;
        JsonElement value;
        try
        {
            value = Path(JsonDocument.Parse(body).RootElement, field);
        }
        catch (JsonException)
        {
            return null;
        }
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (Uri.TryCreate(text, UriKind.Absolute, out var link) && link.Scheme is "http" or "https")
        {
            if (link.Host != first.Host || link.Scheme != first.Scheme || link.Port != first.Port)
            {
                problem = "A next-page link points to another host; it is not followed.";
                return null;
            }
            return link;
        }
        if (binding.CursorParameter is not { Length: > 0 } parameter)
        {
            problem = "The next field holds a cursor, but the binding names no cursorParameter.";
            return null;
        }
        var builder = new UriBuilder(first);
        var query = string.IsNullOrEmpty(builder.Query) ? "" : builder.Query.TrimStart('?') + "&";
        builder.Query = $"{query}{Uri.EscapeDataString(parameter)}={Uri.EscapeDataString(text)}";
        return builder.Uri;
    }

    private async Task<(string? Header, string? Value, string? Error)> CredentialAsync(Guid tenantId, OntologyConnectorEntity connector,
        string reference, CancellationToken cancellationToken)
    {
        if (connector.CredentialHeader != OntologyIntegrationService.OAuth2)
            return configuration[reference] is { Length: > 0 } value
                ? (connector.CredentialHeader ?? "Authorization", value, null)
                : (null, null, $"The credential '{reference}' is not configured.");
        var now = _clock.GetUtcNow().UtcDateTime;
        if (Tokens.TryGetValue(connector.Id, out var cached) && cached.ExpiresAt > now) return ("Authorization", $"Bearer {cached.Token}", null);
        var tokenUrl = configuration[$"{reference}:TokenUrl"];
        var clientId = configuration[$"{reference}:ClientId"];
        var clientSecret = configuration[$"{reference}:ClientSecret"];
        if (string.IsNullOrEmpty(tokenUrl) || string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret))
            return (null, null, $"The OAuth settings under '{reference}' (TokenUrl, ClientId, ClientSecret) are not configured.");
        if (await OntologyOutboundPolicy.CheckAsync(integrations, tenantId, tokenUrl, cancellationToken) is { } refused)
            return (null, null, $"Token URL: {refused.Message}");
        var form = new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = clientId, ["client_secret"] = clientSecret };
        if (configuration[$"{reference}:Scope"] is { Length: > 0 } scope) form["scope"] = scope;
        var response = await outbound.SendAsync(new OutboundRequest(HttpMethod.Post, new Uri(tokenUrl),
            new Dictionary<string, string> { ["Accept"] = "application/json" }, null, 64 * 1024, form), cancellationToken);
        if (response.StatusCode is not (>= 200 and < 300) || response.Body is null)
            return (null, null, response.StatusCode is { } status ? $"The token endpoint answered {status}." : "The token endpoint could not be reached.");
        try
        {
            var json = JsonDocument.Parse(response.Body).RootElement;
            var token = json.TryGetProperty("access_token", out var accessToken) ? accessToken.GetString() : null;
            if (string.IsNullOrEmpty(token)) return (null, null, "The token endpoint returned no access_token.");
            var lifetime = json.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var seconds) ? seconds : 300;
            Tokens[connector.Id] = (token, now.AddSeconds(Math.Max(30, lifetime - 60)));
            return ("Authorization", $"Bearer {token}", null);
        }
        catch (JsonException)
        {
            return (null, null, "The token endpoint did not answer with JSON.");
        }
    }

    private static JsonElement Path(JsonElement element, string path)
    {
        foreach (var part in path.Split('.'))
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(part, out element)) return default;
        return element;
    }

    // One sheet: the first row lists every field ("a.b" for nested ones), each record is a row of text values.
    public static TabularSheet ToSheet(IReadOnlyList<JsonElement> records)
    {
        var rows = records.Select(record =>
        {
            var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
            Flatten(record, "", fields);
            return fields;
        }).ToArray();
        var headers = rows.SelectMany(row => row.Keys).Distinct(StringComparer.Ordinal).ToArray();
        var table = new List<IReadOnlyList<string?>> { headers };
        table.AddRange(rows.Select(row => headers.Select(header => row.GetValueOrDefault(header)).ToArray()));
        return new TabularSheet("records", table);
    }

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string?> fields)
    {
        foreach (var property in element.EnumerateObject())
        {
            var name = prefix.Length == 0 ? property.Name : $"{prefix}.{property.Name}";
            switch (property.Value.ValueKind)
            {
                case JsonValueKind.Object when prefix.Count(character => character == '.') < 3:
                    Flatten(property.Value, name, fields);
                    break;
                case JsonValueKind.Null or JsonValueKind.Undefined:
                    fields[name] = null;
                    break;
                case JsonValueKind.String:
                    fields[name] = property.Value.GetString();
                    break;
                case JsonValueKind.Array:
                    // Lists of scalars become comma-separated text, as list properties read them from files.
                    fields[name] = property.Value.EnumerateArray().All(item => item.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                        ? string.Join(", ", property.Value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : item.GetRawText()))
                        : property.Value.GetRawText();
                    break;
                default:
                    fields[name] = property.Value.GetRawText();
                    break;
            }
        }
    }

    private void Fail(OntologyConnectorSyncEntity sync, string message)
    {
        sync.Status = OntologySourceFileStatus.Failed;
        sync.ErrorMessage = message.Length <= 1000 ? message : message[..999] + "…";
        sync.SyncedAt = _clock.GetUtcNow().UtcDateTime;
    }

    public async Task<Result<IReadOnlyList<ConnectorSyncResponse>>> ListAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var (model, version, error) = await LoadAsync(tenantId, userId, packId, OntologyAccessRequirement.View, cancellationToken);
        if (error is not null) return Result<IReadOnlyList<ConnectorSyncResponse>>.Failure(error);
        return Result<IReadOnlyList<ConnectorSyncResponse>>.Success(await DescribeAsync(tenantId, packId, model, version, cancellationToken));
    }

    public async Task<Result<IReadOnlyList<ConnectorSyncResponse>>> SyncNowAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var (model, version, error) = await LoadAsync(tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (error is not null) return Result<IReadOnlyList<ConnectorSyncResponse>>.Failure(error);
        var now = _clock.GetUtcNow().UtcDateTime;
        foreach (var binding in model?.Datasources.Where(item => item.Kind == OntologyBackingSourceKind.External) ?? [])
        {
            var sync = await integrations.GetSyncAsync(tenantId, packId, binding.ObjectType, cancellationToken);
            if (sync is null)
                integrations.Add(new OntologyConnectorSyncEntity
                {
                    TenantId = tenantId,
                    PackId = packId,
                    ObjectType = binding.ObjectType,
                    RequestedByUserId = userId,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            else if (sync.Status != OntologySourceFileStatus.Indexing)
            {
                (sync.Status, sync.RequestedByUserId, sync.UpdatedAt) = (OntologySourceFileStatus.Queued, userId, now);
            }
        }
        await integrations.TrySaveChangesAsync(cancellationToken);
        return Result<IReadOnlyList<ConnectorSyncResponse>>.Success(await DescribeAsync(tenantId, packId, model, version, cancellationToken));
    }

    private async Task<(OntologyModel? Model, OntologyPackVersionEntity? Version, Common.AppError? Error)> LoadAsync(
        Guid tenantId, Guid userId, Guid packId, OntologyAccessRequirement requirement, CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        if (pack is null || await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.View, cancellationToken) is not null)
            return (null, null, OntologyErrors.PackNotFound);
        if (requirement != OntologyAccessRequirement.View &&
            await workspaceAccess.AuthorizeAsync(pack, userId, requirement, cancellationToken) is { } denied)
            return (null, null, denied);
        var version = await packs.GetLatestPublishedAsync(tenantId, packId, cancellationToken);
        return (version is null ? null : OntologyModelCodec.FromVersion(pack, version), version, null);
    }

    private async Task<IReadOnlyList<ConnectorSyncResponse>> DescribeAsync(Guid tenantId, Guid packId, OntologyModel? model,
        OntologyPackVersionEntity? version, CancellationToken cancellationToken)
    {
        var syncs = (await integrations.ListSyncsAsync(tenantId, packId, cancellationToken)).ToDictionary(item => item.ObjectType, StringComparer.Ordinal);
        return (model?.Datasources.Where(item => item.Kind == OntologyBackingSourceKind.External) ?? []).Select(binding =>
        {
            var sync = syncs.GetValueOrDefault(binding.ObjectType);
            return new ConnectorSyncResponse(binding.ObjectType, binding.Source, binding.Path, sync?.Status ?? OntologySourceFileStatus.Queued,
                sync?.ObjectCount ?? 0, sync?.ErrorCount ?? 0, sync?.ErrorMessage, sync?.SyncedAt, sync?.SyncedVersionId == version?.Id);
        }).ToArray();
    }
}
