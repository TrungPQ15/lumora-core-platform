using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Ontology.Controllers;

public sealed class UploadOntologySourceRequest
{
    public IFormFile? File { get; set; }
}

// Pack data: source files that feed File bindings, and object reads. Access to the ontology is checked by the services
// (Viewer reads, Editor uploads and re-indexes).
[ApiController]
[Authorize(Policy = Permissions.Ontology.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.OntologyPacks)]
public sealed class OntologyDataController(
    IOntologySourceService sources,
    IOntologyObjectService objects,
    TenantRequestScope scope) : ControllerBase
{
    private const long MaxUploadRequestBytes = OntologySourceService.MaxFileBytes + 64 * 1024;

    [HttpGet(ApiRoutes.OntologyPackSources)]
    [EndpointSummary("List the pack's source files, the files its bindings expect, and object counts")]
    public async Task<ActionResult<OntologySourcesResponse>> ListSources(Guid packId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologySourcesResponse>(error);
        var result = await sources.ListAsync(tenantId, userId, packId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologySourcesResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackSources)]
    [RequestSizeLimit(MaxUploadRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadRequestBytes)]
    [EndpointSummary("Upload (or replace) a source file and index it with the latest published version")]
    public async Task<ActionResult<OntologySourceFileResponse>> UploadSource(
        Guid packId, [FromForm] UploadOntologySourceRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologySourceFileResponse>(error);
        if (request.File is not { Length: > 0 and <= OntologySourceService.MaxFileBytes } file)
            return this.ToErrorResult<OntologySourceFileResponse>(OntologyEngineErrors.Invalid("ONTOLOGY_DATA_FILE_INVALID", "Choose an .xlsx or .csv file of at most 10 MiB."));
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, cancellationToken);
        var result = await sources.UploadAsync(tenantId, userId, packId, file.FileName, buffer.ToArray(), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologySourceFileResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackSourceReindex)]
    public async Task<ActionResult<OntologySourceFileResponse>> ReindexSource(Guid packId, Guid fileId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologySourceFileResponse>(error);
        var result = await sources.ReindexAsync(tenantId, userId, packId, fileId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologySourceFileResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.OntologyPackSource)]
    [EndpointSummary("Delete a source file and the objects it produced")]
    public async Task<IActionResult> DeleteSource(Guid packId, Guid fileId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult(error);
        var result = await sources.DeleteAsync(tenantId, userId, packId, fileId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackObjectsQuery)]
    [EndpointSummary("Query, aggregate or traverse objects with the latest published version")]
    public async Task<ActionResult<ObjectQueryResponse>> Query(
        Guid packId, [FromBody] ObjectQueryRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ObjectQueryResponse>(error);
        var result = await objects.QueryAsync(tenantId, userId, packId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ObjectQueryResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologyPackObject)]
    public async Task<ActionResult<ObjectRowResponse>> GetObject(
        Guid packId, string objectType, string primaryKey, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ObjectRowResponse>(error);
        var result = await objects.GetAsync(tenantId, userId, packId, objectType, primaryKey, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ObjectRowResponse>(result.Error!);
    }
}
