using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Api.Features.Ontology.Controllers;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.DataLifecycle;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.DataLifecycle.Controllers;

/// <summary>
/// Deletion and retention (2026-11-26): Settings → Retention and the trash. Each kind's own permission is checked by the
/// service (a tenant kind's retention needs CAN_UPDATE_SETTINGS).
/// </summary>
[ApiController]
// Retention lives in Settings; each kind's own permission is checked on top of this by the service.
[Authorize(Policy = Permissions.Settings.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.DataLifecycle)]
public sealed class DataLifecycleController(IDataLifecycleService lifecycle, TenantRequestScope scope) : ControllerBase
{
    [HttpGet("retention")]
    [Authorize(Policy = Permissions.Settings.View)]
    [EndpointSummary("Retention days per kind, with how many objects each has in the trash")]
    public Task<ActionResult<RetentionResponse>> Retention(CancellationToken cancellationToken) =>
        Run((tenantId, _) => lifecycle.GetRetentionAsync(tenantId, cancellationToken), cancellationToken);

    [HttpPut("retention/{kind}")]
    [Authorize(Policy = Permissions.Settings.View)]
    [EndpointSummary("Set how many days a kind stays in the trash (0 = until deleted by hand)")]
    public Task<ActionResult<RetentionKindResponse>> UpdateRetention(string kind, [FromBody] UpdateRetentionRequest request,
        CancellationToken cancellationToken) =>
        Run((tenantId, userId) => lifecycle.UpdateRetentionAsync(tenantId, userId, kind, request, cancellationToken), cancellationToken);

    [HttpGet("trash")]
    [Authorize(Policy = Permissions.Settings.View)]
    [EndpointSummary("One page of the trash, newest first, optionally of one kind or matching a name")]
    public Task<ActionResult<TrashPageResponse>> Trash([FromQuery] string? kind, [FromQuery] string? search, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default) =>
        Run((tenantId, _) => lifecycle.ListTrashAsync(tenantId, new TrashQuery(kind, search, page, pageSize), cancellationToken), cancellationToken);

    [HttpGet("purges")]
    [Authorize(Policy = Permissions.Settings.View)]
    [EndpointSummary("Recent permanent deletions and their progress")]
    public Task<ActionResult<IReadOnlyList<PurgeResponse>>> Purges(CancellationToken cancellationToken) =>
        Run((tenantId, _) => lifecycle.ListPurgesAsync(tenantId, cancellationToken), cancellationToken);

    [HttpGet("{kind}/{id:guid}/preview")]
    [Authorize(Policy = Permissions.Settings.View)]
    [EndpointSummary("What deleting it for good also removes, or why it cannot be deleted")]
    public Task<ActionResult<DeletionPreviewResponse>> Preview(string kind, Guid id, CancellationToken cancellationToken) =>
        Run((tenantId, _) => lifecycle.PreviewAsync(tenantId, kind, id, cancellationToken), cancellationToken);

    [HttpPost("{kind}/{id:guid}/trash")]
    [Authorize(Policy = Permissions.Settings.View)]
    [EndpointSummary("Move it to the trash; it is deleted for good when its retention period ends")]
    public async Task<IActionResult> MoveToTrash(string kind, Guid id, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult(error);
        var result = await lifecycle.TrashAsync(tenantId, userId, kind, id, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPost("{kind}/{id:guid}/restore")]
    [Authorize(Policy = Permissions.Settings.View)]
    [EndpointSummary("Take it out of the trash")]
    public async Task<IActionResult> Restore(string kind, Guid id, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult(error);
        var result = await lifecycle.RestoreAsync(tenantId, userId, kind, id, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPost("{kind}/{id:guid}/purge")]
    [Authorize(Policy = Permissions.Settings.View)]
    [EndpointSummary("Delete it for good now, with everything related (runs in the background)")]
    public Task<ActionResult<PurgeResponse>> Purge(string kind, Guid id, [FromBody] PurgeRequest request, CancellationToken cancellationToken) =>
        Run((tenantId, userId) => lifecycle.PurgeAsync(tenantId, userId, kind, id, request, cancellationToken), cancellationToken);

    private async Task<ActionResult<T>> Run<T>(Func<Guid, Guid, Task<Result<T>>> action, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<T>(error);
        var result = await action(tenantId, userId);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
    }
}
