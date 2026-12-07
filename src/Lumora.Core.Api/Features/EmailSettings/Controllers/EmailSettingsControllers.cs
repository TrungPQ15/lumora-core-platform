using System.Text;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.EmailSettings.Controllers;

/// <summary>The current workspace's sender, branding, delivery rules and suppression list.</summary>
[ApiController]
[Authorize]
[Route(ApiRoutes.EmailSettings)]
public sealed class EmailSettingsController(IEmailSettingsService service, ICurrentTenantService currentTenant) : ControllerBase
{
    private Guid? TenantId => currentTenant.TenantId;

    [HttpGet]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Read the workspace's email settings")]
    public async Task<ActionResult<EmailSettingsResponse>> Get(CancellationToken cancellationToken) =>
        Respond(await service.GetAsync(TenantId, cancellationToken));

    [HttpPut]
    [Authorize(Policy = Permissions.EmailTemplate.Manage)]
    [EndpointSummary("Change the workspace's sender, branding and delivery rules")]
    public async Task<ActionResult<EmailSettingsResponse>> Update(UpdateEmailSettingsRequest request, CancellationToken cancellationToken) =>
        Respond(await service.UpdateAsync(TenantId, request, cancellationToken));

    [HttpGet("domains")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Look up the DNS records of each sender domain now")]
    public async Task<ActionResult<IReadOnlyList<EmailSenderDomainResponse>>> Domains(CancellationToken cancellationToken) =>
        Ok(await service.CheckDomainsAsync(cancellationToken));

    [HttpGet("suppressions")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("List the addresses this workspace never emails")]
    public async Task<ActionResult<PagedResult<EmailSuppressionResponse>>> Suppressions([FromQuery] string? searchTerm,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default) =>
        Respond(await service.ListSuppressionsAsync(TenantId, searchTerm, page, pageSize, cancellationToken));

    [HttpPost("suppressions")]
    [Authorize(Policy = Permissions.EmailTemplate.Manage)]
    [EndpointSummary("Stop emailing an address")]
    public async Task<ActionResult<EmailSuppressionResponse>> AddSuppression(AddEmailSuppressionRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.AddSuppressionAsync(TenantId, request, cancellationToken));

    [HttpDelete("suppressions/{id:guid}")]
    [Authorize(Policy = Permissions.EmailTemplate.Manage)]
    [EndpointSummary("Allow emails to an address again")]
    public async Task<IActionResult> RemoveSuppression(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.RemoveSuppressionAsync(TenantId, id, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    private ActionResult<T> Respond<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
}

/// <summary>The platform email layout every email is placed in. Changes need CAN_MANAGE_EMAIL_TEMPLATE_DEFAULTS.</summary>
[ApiController]
[Authorize]
[Route(ApiRoutes.EmailLayout)]
public sealed class EmailLayoutController(IEmailSettingsService service, ICurrentTenantService currentTenant) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Read the layout in use and its slots")]
    public async Task<ActionResult<EmailLayoutResponse>> Get(CancellationToken cancellationToken) =>
        Ok(await service.GetLayoutAsync(cancellationToken));

    [HttpPut]
    [Authorize(Policy = Permissions.EmailTemplate.ManageDefaults)]
    [EndpointSummary("Save the layout as a new version, used from the next email")]
    public async Task<ActionResult<EmailLayoutResponse>> Save(SaveEmailLayoutRequest request, CancellationToken cancellationToken) =>
        Respond(await service.SaveLayoutAsync(request, cancellationToken));

    [HttpGet("versions")]
    [Authorize(Policy = Permissions.EmailTemplate.ManageDefaults)]
    [EndpointSummary("List the saved layout versions")]
    public async Task<ActionResult<IReadOnlyList<EmailLayoutVersionResponse>>> Versions(CancellationToken cancellationToken) =>
        Ok(await service.ListLayoutVersionsAsync(cancellationToken));

    [HttpPost("versions/{version:int}/restore")]
    [Authorize(Policy = Permissions.EmailTemplate.ManageDefaults)]
    [EndpointSummary("Use an earlier version again (0 is the built-in layout)")]
    public async Task<ActionResult<EmailLayoutResponse>> Restore(int version, CancellationToken cancellationToken) =>
        Respond(await service.RestoreLayoutAsync(version, cancellationToken));

    [HttpPost("preview")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Render a sample email in unsaved layout HTML with this workspace's branding")]
    public async Task<ActionResult<EmailLayoutPreviewResponse>> Preview(PreviewEmailLayoutRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.PreviewLayoutAsync(currentTenant.TenantId, request, cancellationToken));

    private ActionResult<T> Respond<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
}

/// <summary>
/// Every email Lumora tried to send: <c>scope=tenant</c> (default) for the current workspace, <c>scope=default</c> for
/// platform emails without a workspace (needs CAN_MANAGE_EMAIL_TEMPLATE_DEFAULTS).
/// </summary>
[ApiController]
[Authorize]
[Route(ApiRoutes.EmailDeliveries)]
public sealed class EmailDeliveriesController(IEmailSettingsService service, ICurrentTenantService currentTenant) : ControllerBase
{
    private Guid? TenantId => currentTenant.TenantId;

    [HttpGet]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("List sent, failed and skipped emails, newest first")]
    public async Task<ActionResult<PagedResult<EmailDeliveryResponse>>> List([FromQuery] EmailTemplateScope scope,
        [FromQuery] EmailDeliveryStatus? status, [FromQuery] string? eventKey, [FromQuery] string? searchTerm,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        Respond(await service.ListDeliveriesAsync(scope, TenantId, Filter(status, eventKey, searchTerm, from, to), page, pageSize,
            cancellationToken));

    [HttpGet("stats")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Count sent, failed and skipped emails for the filters")]
    public async Task<ActionResult<EmailDeliveryStatsResponse>> Stats([FromQuery] EmailTemplateScope scope,
        [FromQuery] string? eventKey, [FromQuery] string? searchTerm, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        CancellationToken cancellationToken) =>
        Respond(await service.DeliveryStatsAsync(scope, TenantId, Filter(null, eventKey, searchTerm, from, to), cancellationToken));

    [HttpGet("export")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Download the filtered log as CSV (up to 10,000 rows)")]
    public async Task<IActionResult> Export([FromQuery] EmailTemplateScope scope, [FromQuery] EmailDeliveryStatus? status,
        [FromQuery] string? eventKey, [FromQuery] string? searchTerm, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        CancellationToken cancellationToken)
    {
        var result = await service.ExportDeliveriesAsync(scope, TenantId, Filter(status, eventKey, searchTerm, from, to),
            cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult(result.Error!);
        // A byte-order mark so spreadsheet apps read the UTF-8 names correctly.
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(result.Value!)).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"email-deliveries-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
    }

    private static EmailDeliveryFilter Filter(EmailDeliveryStatus? status, string? eventKey, string? search, DateTime? from,
        DateTime? to) =>
        new(status, eventKey, search, ToUtc(from), ToUtc(to));

    private static DateTime? ToUtc(DateTime? value) => value is { } time
        ? time.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : time.ToUniversalTime()
        : null;

    private ActionResult<T> Respond<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
}
