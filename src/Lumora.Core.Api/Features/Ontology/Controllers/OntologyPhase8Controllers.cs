using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Ontology.Automations;
using Lumora.Core.Application.Features.Ontology.Integrations;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Ontology.Controllers;

internal static class Phase8Results
{
    public static async Task<ActionResult<T>> RunAsync<T>(this ControllerBase controller, TenantRequestScope scope,
        Func<Guid, Guid, Task<Result<T>>> work, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return controller.ToErrorResult<T>(error);
        var result = await work(tenantId, userId);
        return result.IsSuccess ? controller.Ok(result.Value) : controller.ToErrorResult<T>(result.Error!);
    }
}

// Pack automations and connector syncs (Phase 8). The services check the workspace role: Viewer reads, Editor syncs,
// Owner runs an automation now.
[ApiController]
[Authorize(Policy = Permissions.Ontology.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.OntologyPacks)]
public sealed class OntologyAutomationsController(
    IOntologyAutomationService automations, IOntologyConnectorSyncService syncs, TenantRequestScope scope) : ControllerBase
{
    [HttpGet(ApiRoutes.OntologyPackAutomations)]
    [EndpointSummary("List the pack's automations and their run log")]
    public Task<ActionResult<AutomationRunsResponse>> List(Guid packId, [FromQuery] Guid? before, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => automations.ListAsync(tenantId, userId, packId, before, cancellationToken), cancellationToken);

    [HttpPost(ApiRoutes.OntologyPackAutomationRun)]
    [EndpointSummary("Queue a scheduled automation now (workspace Owner)")]
    public Task<ActionResult<AutomationRunResponse>> RunNow(Guid packId, string automation, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => automations.RunNowAsync(tenantId, userId, packId, automation, cancellationToken), cancellationToken);

    [HttpGet(ApiRoutes.OntologyPackConnectorSyncs)]
    [EndpointSummary("List the pack's External object types and their sync state")]
    public Task<ActionResult<IReadOnlyList<ConnectorSyncResponse>>> Syncs(Guid packId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => syncs.ListAsync(tenantId, userId, packId, cancellationToken), cancellationToken);

    [HttpPost(ApiRoutes.OntologyPackConnectorSyncs)]
    [EndpointSummary("Sync the pack's External object types now (workspace Editor)")]
    public Task<ActionResult<IReadOnlyList<ConnectorSyncResponse>>> SyncNow(Guid packId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => syncs.SyncNowAsync(tenantId, userId, packId, cancellationToken), cancellationToken);
}

// Tenant integrations: the outbound host allow-list, webhooks and connectors. Reading needs settings view, changing
// needs settings update; secrets never come back except a webhook's signing secret once, at creation.
[ApiController]
// Tenant integrations are Ontology administration; Settings.* alone is held by every Member (personal settings).
[Authorize(Policy = Permissions.Ontology.View)]
[Authorize(Policy = Permissions.Settings.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.OntologyIntegrations)]
public sealed class OntologyIntegrationsController(IOntologyIntegrationService integrations, TenantRequestScope scope) : ControllerBase
{
    [HttpGet]
    public Task<ActionResult<OntologyIntegrationsResponse>> List(CancellationToken cancellationToken) =>
        this.RunAsync(scope, async (tenantId, _) => Result<OntologyIntegrationsResponse>.Success(await integrations.ListAsync(tenantId, cancellationToken)),
            cancellationToken);

    [HttpPost(ApiRoutes.OntologyIntegrationHosts)]
    [Authorize(Policy = Permissions.Settings.Update)]
    public Task<ActionResult<OutboundHostResponse>> AddHost([FromBody] AddOutboundHostRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => integrations.AddHostAsync(tenantId, userId, request, cancellationToken), cancellationToken);

    [HttpDelete(ApiRoutes.OntologyIntegrationHost)]
    [Authorize(Policy = Permissions.Settings.Update)]
    public Task<ActionResult<bool>> RemoveHost(Guid id, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, _) => integrations.RemoveHostAsync(tenantId, id, cancellationToken), cancellationToken);

    [HttpPost(ApiRoutes.OntologyIntegrationWebhooks)]
    [Authorize(Policy = Permissions.Settings.Update)]
    public Task<ActionResult<CreatedWebhookResponse>> CreateWebhook([FromBody] CreateWebhookRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => integrations.CreateWebhookAsync(tenantId, userId, request, cancellationToken), cancellationToken);

    [HttpDelete(ApiRoutes.OntologyIntegrationWebhook)]
    [Authorize(Policy = Permissions.Settings.Update)]
    public Task<ActionResult<bool>> DeleteWebhook(Guid id, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, _) => integrations.DeleteWebhookAsync(tenantId, id, cancellationToken), cancellationToken);

    [HttpPost(ApiRoutes.OntologyIntegrationWebhookRotate)]
    [Authorize(Policy = Permissions.Settings.Update)]
    [EndpointSummary("Rotate a webhook's signing secret; the new one is returned once")]
    public Task<ActionResult<CreatedWebhookResponse>> RotateWebhook(Guid id, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, _) => integrations.RotateWebhookSecretAsync(tenantId, id, cancellationToken), cancellationToken);

    [HttpPost(ApiRoutes.OntologyIntegrationConnectors)]
    [Authorize(Policy = Permissions.Settings.Update)]
    public Task<ActionResult<ConnectorResponse>> CreateConnector([FromBody] SaveConnectorRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => integrations.SaveConnectorAsync(tenantId, userId, null, request, cancellationToken), cancellationToken);

    [HttpPut(ApiRoutes.OntologyIntegrationConnector)]
    [Authorize(Policy = Permissions.Settings.Update)]
    public Task<ActionResult<ConnectorResponse>> UpdateConnector(Guid id, [FromBody] SaveConnectorRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => integrations.SaveConnectorAsync(tenantId, userId, id, request, cancellationToken), cancellationToken);

    [HttpDelete(ApiRoutes.OntologyIntegrationConnector)]
    [Authorize(Policy = Permissions.Settings.Update)]
    public Task<ActionResult<bool>> DeleteConnector(Guid id, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, _) => integrations.DeleteConnectorAsync(tenantId, id, cancellationToken), cancellationToken);
}
