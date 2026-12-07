using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Ontology;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Ontology.Controllers;

public sealed class UploadOntologyModelFileRequest
{
    public IFormFile? File { get; set; }
}

// Phase 12: an ontology's uploaded model (OWL/Turtle) and mapping (R2RML). Access to the ontology is checked by the service
// (Viewer reads, Editor uploads and removes).
[ApiController]
[Authorize(Policy = Permissions.Ontology.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.OntologyPacks)]
public sealed class OntologyModelFilesController(IOntologyModelFileService files, TenantRequestScope scope) : ControllerBase
{
    private const long MaxUploadRequestBytes = OntologyLimits.MaxFileBytes + 64 * 1024;

    [HttpGet(ApiRoutes.OntologyPackModelFiles)]
    [EndpointSummary("The ontology's model and mapping files and what they define")]
    public async Task<ActionResult<OntologyModelFilesResponse>> Get(Guid packId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyModelFilesResponse>(error);
        var result = await files.GetAsync(tenantId, userId, packId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyModelFilesResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.OntologyPackModelFile)]
    [RequestSizeLimit(MaxUploadRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadRequestBytes)]
    [EndpointSummary("Upload (or replace) the model or mapping file; the draft version is rebuilt from the files")]
    public async Task<ActionResult<OntologyModelFilesResponse>> Upload(
        Guid packId, string kind, [FromForm] UploadOntologyModelFileRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyModelFilesResponse>(error);
        if (Kind(kind) is not { } fileKind) return NotFound();
        if (request.File is not { Length: > 0 and <= OntologyLimits.MaxFileBytes } file)
            return this.ToErrorResult<OntologyModelFilesResponse>(OntologyErrors.Invalid("ONTOLOGY_MODEL_FILE_INVALID", "Choose a .ttl file of at most 2 MiB."));
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, cancellationToken);
        var result = await files.UploadAsync(tenantId, userId, packId, fileKind, file.FileName, buffer.ToArray(), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyModelFilesResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.OntologyPackModelFile)]
    [EndpointSummary("Remove the mapping (types stay, without data binding) or the model (with its mapping)")]
    public async Task<ActionResult<OntologyModelFilesResponse>> Delete(Guid packId, string kind, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyModelFilesResponse>(error);
        if (Kind(kind) is not { } fileKind) return NotFound();
        var result = await files.DeleteAsync(tenantId, userId, packId, fileKind, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyModelFilesResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackRegenerateSpec)]
    [EndpointSummary("Write the spec generated from the model and mapping to the working model, replacing a hand-edited one")]
    public async Task<ActionResult<OntologyModelFilesResponse>> RegenerateSpec(Guid packId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyModelFilesResponse>(error);
        var result = await files.RegenerateSpecAsync(tenantId, userId, packId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyModelFilesResponse>(result.Error!);
    }

    private static OntologyModelFileKind? Kind(string kind) => kind switch
    {
        "model" => OntologyModelFileKind.Model,
        "mapping" => OntologyModelFileKind.Mapping,
        _ => null
    };
}
