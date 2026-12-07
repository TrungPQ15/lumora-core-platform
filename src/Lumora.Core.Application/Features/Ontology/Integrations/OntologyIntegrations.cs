using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Configuration;

namespace Lumora.Core.Application.Features.Ontology.Integrations;

// ---- contracts ----

public sealed record OutboundHostResponse(Guid Id, string Host, DateTime CreatedAt);
public sealed record AddOutboundHostRequest(string Host);

public sealed record WebhookResponse(Guid Id, string Name, string Url, string? Description, DateTime CreatedAt, bool Disabled);
public sealed record CreateWebhookRequest(string Name, string Url, string? Description);
// The signing secret is returned once; only its protected form is stored.
public sealed record CreatedWebhookResponse(WebhookResponse Webhook, string SigningSecret);

public sealed record ConnectorResponse(Guid Id, string Name, string BaseUrl, string? Description, string? CredentialHeader,
    string? CredentialReference, bool CredentialConfigured, DateTime CreatedAt, bool Disabled);
public sealed record SaveConnectorRequest(string Name, string BaseUrl, string? Description, string? CredentialHeader, string? CredentialReference);

public sealed record OntologyIntegrationsResponse(
    IReadOnlyList<OutboundHostResponse> Hosts, IReadOnlyList<WebhookResponse> Webhooks, IReadOnlyList<ConnectorResponse> Connectors);

/// <summary>Protects secrets stored in the database (ASP.NET Data Protection in the API).</summary>
public interface IOntologySecretProtector
{
    string Protect(string secret);
    string? Unprotect(string protectedSecret);
}

public sealed record OutboundRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string? JsonBody, int MaxResponseBytes,
    IReadOnlyDictionary<string, string>? FormBody = null);
public sealed record OutboundResponse(int? StatusCode, string? Body, string? ErrorCode);

/// <summary>Sends one outbound HTTP request: no redirects, a short timeout, a bounded response.</summary>
public interface IOntologyOutboundSender
{
    Task<OutboundResponse> SendAsync(OutboundRequest request, CancellationToken cancellationToken);
}

public static class OntologyIntegrationErrors
{
    public static readonly AppError NotFound = new("ONTOLOGY_INTEGRATION_NOT_FOUND", "The integration was not found.", ErrorType.NotFound);
    public static readonly AppError Duplicate = new("ONTOLOGY_INTEGRATION_DUPLICATE", "An integration with this name or host already exists.", ErrorType.Conflict);
    public static AppError Invalid(string message) => new(ErrorCode.VALIDATION_ERROR, message, ErrorType.Validation);
    public static AppError Invalid(string code, string message, params (string Name, object? Value)[] values) =>
        AppError.Validation(code, message, values);
}

/// <summary>
/// Where Lumora may call out (webhooks and connectors): an absolute HTTPS URL, or HTTP to a loopback host for local
/// development, without credentials in the URL, to a host on the tenant's allow-list.
/// </summary>
public static partial class OntologyOutboundPolicy
{
    [GeneratedRegex("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*$")]
    private static partial Regex HostName();

    public static string? NormalizeHost(string? host)
    {
        var value = (host ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        return value.Length is > 0 and <= 253 && (HostName().IsMatch(value) || IPAddress.TryParse(value, out _)) ? value : null;
    }

    public static bool IsLoopback(string host) =>
        host == "localhost" || IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);

    // The reason the URL may not be used, ignoring the allow-list; null when its form is acceptable.
    public static AppError? CheckForm(string? url, out Uri? uri)
    {
        uri = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)) return AppError.Validation("OUTBOUND_URL_NOT_ABSOLUTE", "Enter an absolute URL.");
        if (!string.IsNullOrEmpty(parsed.UserInfo)) return AppError.Validation("OUTBOUND_URL_HAS_CREDENTIALS", "Put credentials in the connector's credential reference, not in the URL.");
        if (parsed.Scheme != Uri.UriSchemeHttps && !(parsed.Scheme == Uri.UriSchemeHttp && IsLoopback(parsed.Host)))
            return AppError.Validation("OUTBOUND_URL_NOT_HTTPS", "Use HTTPS (HTTP is allowed only for a local loopback host).");
        uri = parsed;
        return null;
    }

    public static async Task<AppError?> CheckAsync(IOntologyIntegrationRepository repository, Guid tenantId, string? url,
        CancellationToken cancellationToken)
    {
        if (CheckForm(url, out var uri) is { } problem) return problem;
        var host = NormalizeHost(uri!.Host)!;
        return await repository.IsHostAllowedAsync(tenantId, host, cancellationToken)
            ? null
            : AppError.Validation("OUTBOUND_HOST_NOT_ALLOWED", $"'{host}' is not on the tenant's list of allowed hosts.", ("host", host));
    }
}

public interface IOntologyIntegrationService
{
    Task<OntologyIntegrationsResponse> ListAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<Result<OutboundHostResponse>> AddHostAsync(Guid tenantId, Guid userId, AddOutboundHostRequest request, CancellationToken cancellationToken);
    Task<Result<bool>> RemoveHostAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    Task<Result<CreatedWebhookResponse>> CreateWebhookAsync(Guid tenantId, Guid userId, CreateWebhookRequest request, CancellationToken cancellationToken);
    Task<Result<bool>> DeleteWebhookAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    // A new signing secret, returned once; the old one stops working at once (P9-D3).
    Task<Result<CreatedWebhookResponse>> RotateWebhookSecretAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    Task<Result<ConnectorResponse>> SaveConnectorAsync(Guid tenantId, Guid userId, Guid? id, SaveConnectorRequest request, CancellationToken cancellationToken);
    Task<Result<bool>> DeleteConnectorAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
}

public sealed partial class OntologyIntegrationService(
    IOntologyIntegrationRepository repository, IOntologySecretProtector secrets, IConfiguration configuration) : IOntologyIntegrationService
{
    [GeneratedRegex("^[a-z][a-zA-Z0-9_]{0,99}$")]
    private static partial Regex ApiName();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.:-]{0,199}$")]
    private static partial Regex ConfigurationKey();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9-]{0,99}$")]
    private static partial Regex HeaderName();

    public async Task<OntologyIntegrationsResponse> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        new((await repository.ListHostsAsync(tenantId, cancellationToken)).Select(Map).ToArray(),
            (await repository.ListWebhooksAsync(tenantId, cancellationToken)).Select(Map).ToArray(),
            (await repository.ListConnectorsAsync(tenantId, cancellationToken)).Select(Map).ToArray());

    public async Task<Result<OutboundHostResponse>> AddHostAsync(Guid tenantId, Guid userId, AddOutboundHostRequest request,
        CancellationToken cancellationToken)
    {
        if (OntologyOutboundPolicy.NormalizeHost(request.Host) is not { } host)
            return Result<OutboundHostResponse>.Failure(OntologyIntegrationErrors.Invalid("ONTOLOGY_INTEGRATION_HOST_INVALID", "Enter a host name such as api.example.com, without a scheme or path."));
        var entity = new OntologyOutboundHostEntity { TenantId = tenantId, Host = host, CreatedByUserId = userId };
        repository.Add(entity);
        return await repository.TrySaveChangesAsync(cancellationToken)
            ? Result<OutboundHostResponse>.Success(Map(entity))
            : Result<OutboundHostResponse>.Failure(OntologyIntegrationErrors.Duplicate);
    }

    public async Task<Result<bool>> RemoveHostAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        var host = await repository.GetHostAsync(tenantId, id, cancellationToken);
        if (host is null) return Result<bool>.Failure(OntologyIntegrationErrors.NotFound);
        repository.Remove(host);
        await repository.TrySaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<Result<CreatedWebhookResponse>> CreateWebhookAsync(Guid tenantId, Guid userId, CreateWebhookRequest request,
        CancellationToken cancellationToken)
    {
        if (!ApiName().IsMatch(request.Name ?? ""))
            return Result<CreatedWebhookResponse>.Failure(OntologyIntegrationErrors.Invalid("ONTOLOGY_INTEGRATION_NAME_INVALID", "The name is a camelCase API name, for example erpOrders."));
        if (await OntologyOutboundPolicy.CheckAsync(repository, tenantId, request.Url, cancellationToken) is { } problem)
            return Result<CreatedWebhookResponse>.Failure(problem);
        if ((request.Description?.Length ?? 0) > 500)
            return Result<CreatedWebhookResponse>.Failure(OntologyIntegrationErrors.Invalid("ONTOLOGY_INTEGRATION_DESCRIPTION_TOO_LONG", "The description is too long."));
        var secret = NewSecret();
        var entity = new OntologyWebhookEntity
        {
            TenantId = tenantId,
            Name = request.Name!,
            Url = request.Url.Trim(),
            Description = request.Description?.Trim(),
            ProtectedSecret = secrets.Protect(secret),
            CreatedByUserId = userId
        };
        repository.Add(entity);
        return await repository.TrySaveChangesAsync(cancellationToken)
            ? Result<CreatedWebhookResponse>.Success(new(Map(entity), secret))
            : Result<CreatedWebhookResponse>.Failure(OntologyIntegrationErrors.Duplicate);
    }

    private static string NewSecret() =>
        "whsec_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public async Task<Result<CreatedWebhookResponse>> RotateWebhookSecretAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        var webhook = await repository.GetWebhookAsync(tenantId, id, cancellationToken);
        if (webhook is null) return Result<CreatedWebhookResponse>.Failure(OntologyIntegrationErrors.NotFound);
        var secret = NewSecret();
        webhook.ProtectedSecret = secrets.Protect(secret);
        await repository.TrySaveChangesAsync(cancellationToken);
        return Result<CreatedWebhookResponse>.Success(new(Map(webhook), secret));
    }

    public async Task<Result<bool>> DeleteWebhookAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        var webhook = await repository.GetWebhookAsync(tenantId, id, cancellationToken);
        if (webhook is null) return Result<bool>.Failure(OntologyIntegrationErrors.NotFound);
        repository.Remove(webhook);
        await repository.TrySaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<Result<ConnectorResponse>> SaveConnectorAsync(Guid tenantId, Guid userId, Guid? id, SaveConnectorRequest request,
        CancellationToken cancellationToken)
    {
        if (!ApiName().IsMatch(request.Name ?? ""))
            return Result<ConnectorResponse>.Failure(OntologyIntegrationErrors.Invalid("ONTOLOGY_CREDENTIAL_NAME_INVALID", "The name is a camelCase API name, for example erp."));
        if (await OntologyOutboundPolicy.CheckAsync(repository, tenantId, request.BaseUrl, cancellationToken) is { } problem)
            return Result<ConnectorResponse>.Failure(problem);
        if (request.CredentialReference is { Length: > 0 } reference && !ConfigurationKey().IsMatch(reference))
            return Result<ConnectorResponse>.Failure(OntologyIntegrationErrors.Invalid("ONTOLOGY_CREDENTIAL_REFERENCE_INVALID", "The credential reference is a configuration key such as Connectors:Erp:ApiKey (stored in Key Vault), never the secret itself."));
        if (request.CredentialHeader is { Length: > 0 } header && !HeaderName().IsMatch(header) && header != OAuth2)
            return Result<ConnectorResponse>.Failure(OntologyIntegrationErrors.Invalid("ONTOLOGY_CREDENTIAL_HEADER_INVALID", "The credential header is an HTTP header name."));
        var entity = id is { } existing ? await repository.GetConnectorAsync(tenantId, existing, cancellationToken) : null;
        if (id is not null && entity is null) return Result<ConnectorResponse>.Failure(OntologyIntegrationErrors.NotFound);
        if (entity is null)
        {
            entity = new OntologyConnectorEntity { TenantId = tenantId, CreatedByUserId = userId };
            repository.Add(entity);
        }
        entity.Name = request.Name!;
        entity.BaseUrl = request.BaseUrl.Trim().TrimEnd('/');
        entity.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        entity.CredentialHeader = string.IsNullOrWhiteSpace(request.CredentialHeader) ? null : request.CredentialHeader.Trim();
        entity.CredentialReference = string.IsNullOrWhiteSpace(request.CredentialReference) ? null : request.CredentialReference.Trim();
        return await repository.TrySaveChangesAsync(cancellationToken)
            ? Result<ConnectorResponse>.Success(Map(entity))
            : Result<ConnectorResponse>.Failure(OntologyIntegrationErrors.Duplicate);
    }

    public async Task<Result<bool>> DeleteConnectorAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        var connector = await repository.GetConnectorAsync(tenantId, id, cancellationToken);
        if (connector is null) return Result<bool>.Failure(OntologyIntegrationErrors.NotFound);
        repository.Remove(connector);
        await repository.TrySaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    private static OutboundHostResponse Map(OntologyOutboundHostEntity item) => new(item.Id, item.Host, item.CreatedAt);

    private static WebhookResponse Map(OntologyWebhookEntity item) =>
        new(item.Id, item.Name, item.Url, item.Description, item.CreatedAt, item.DisabledAt is not null);

    // A connector whose credential header is "OAuth2" gets a bearer token with the client credentials grant (P9-D2):
    // its credential reference names a configuration section with TokenUrl, ClientId, ClientSecret and optional Scope.
    public const string OAuth2 = "OAuth2";

    private ConnectorResponse Map(OntologyConnectorEntity item) => new(item.Id, item.Name, item.BaseUrl, item.Description,
        item.CredentialHeader, item.CredentialReference, CredentialConfigured(item, configuration), item.CreatedAt, item.DisabledAt is not null);

    public static bool CredentialConfigured(OntologyConnectorEntity item, IConfiguration configuration) => item.CredentialReference is { } key &&
        (item.CredentialHeader == OAuth2
            ? new[] { "TokenUrl", "ClientId", "ClientSecret" }.All(name => !string.IsNullOrEmpty(configuration[$"{key}:{name}"]))
            : !string.IsNullOrEmpty(configuration[key]));
}
