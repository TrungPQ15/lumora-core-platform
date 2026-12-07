using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Ontology.Controllers;

// Phase 13 (P13-D2): sharing one ontology with people, as the earlier product does. ONTO_SHARE is checked by the service.
[ApiController]
[Authorize(Policy = Permissions.Ontology.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.OntologyPacks)]
public sealed class OntologyPackSharesController(
    IOntologyPackShareService shares,
    IOntologyPackQueryService queries,
    TenantRequestScope scope) : ControllerBase
{
    [HttpGet(ApiRoutes.OntologyPacksSharedWithMe)]
    [EndpointSummary("Ontologies shared with me in workspaces I cannot open")]
    public async Task<ActionResult<IReadOnlyList<OntologyPackResponse>>> SharedWithMe(CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<IReadOnlyList<OntologyPackResponse>>(error);
        var result = await queries.ListSharedWithMeAsync(tenantId, userId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<OntologyPackResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologyPackShares)]
    [EndpointSummary("The ontology's owner and the people it is shared with")]
    public async Task<ActionResult<OntologyPackSharesResponse>> List(Guid packId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackSharesResponse>(error);
        var result = await shares.ListAsync(tenantId, userId, packId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackSharesResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologyPackShareCandidates)]
    [EndpointSummary("Members of this organization the ontology can be shared with")]
    public async Task<ActionResult<IReadOnlyList<OntologyPackPersonResponse>>> Candidates(Guid packId, [FromQuery] string? search, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<IReadOnlyList<OntologyPackPersonResponse>>(error);
        var result = await shares.ListCandidatesAsync(tenantId, userId, packId, search, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<OntologyPackPersonResponse>>(result.Error!);
    }

    [HttpPut(ApiRoutes.OntologyPackShare)]
    [EndpointSummary("Share the ontology with a person (exactly these permissions; none removes the share)")]
    public async Task<ActionResult<OntologyPackSharesResponse>> Set(Guid packId, Guid userId, [FromBody] SetOntologyPackShareRequest request,
        CancellationToken cancellationToken)
    {
        var (tenantId, callerId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackSharesResponse>(error);
        var result = await shares.SetAsync(tenantId, callerId, packId, userId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackSharesResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.OntologyPackShare)]
    [EndpointSummary("Stop sharing the ontology with a person")]
    public async Task<ActionResult<OntologyPackSharesResponse>> Remove(Guid packId, Guid userId, CancellationToken cancellationToken)
    {
        var (tenantId, callerId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackSharesResponse>(error);
        var result = await shares.RemoveAsync(tenantId, callerId, packId, userId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackSharesResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologyPackDepartmentShareCandidates)]
    [EndpointSummary("Departments of this organization the ontology can be shared with")]
    public async Task<ActionResult<IReadOnlyList<OntologyPackDepartmentResponse>>> DepartmentCandidates(Guid packId, [FromQuery] string? search,
        CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<IReadOnlyList<OntologyPackDepartmentResponse>>(error);
        var result = await shares.ListDepartmentCandidatesAsync(tenantId, userId, packId, search, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<OntologyPackDepartmentResponse>>(result.Error!);
    }

    [HttpPut(ApiRoutes.OntologyPackDepartmentShare)]
    [EndpointSummary("Share the ontology with a department: its direct members get exactly these permissions (none removes it)")]
    public async Task<ActionResult<OntologyPackSharesResponse>> SetDepartment(Guid packId, Guid departmentId,
        [FromBody] SetOntologyPackShareRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, callerId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackSharesResponse>(error);
        var result = await shares.SetDepartmentAsync(tenantId, callerId, packId, departmentId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackSharesResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.OntologyPackDepartmentShare)]
    [EndpointSummary("Stop sharing the ontology with a department")]
    public async Task<ActionResult<OntologyPackSharesResponse>> RemoveDepartment(Guid packId, Guid departmentId, CancellationToken cancellationToken)
    {
        var (tenantId, callerId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackSharesResponse>(error);
        var result = await shares.RemoveDepartmentAsync(tenantId, callerId, packId, departmentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackSharesResponse>(result.Error!);
    }
}
