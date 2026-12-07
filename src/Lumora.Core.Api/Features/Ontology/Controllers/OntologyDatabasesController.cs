using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Ontology.Controllers;

// Phase 23 (P23-D3): the databases configured for this organization (names only), their schema, and a draft pack built
// from chosen tables. Connection strings stay in configuration.
[ApiController]
[Authorize(Policy = Permissions.Ontology.Create)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.OntologyDatabases)]
public sealed class OntologyDatabasesController(IOntologyDatabasePackService service, TenantRequestScope scope) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("List the databases this organization's ontologies may read")]
    public async Task<ActionResult<OntologyDatabasesResponse>> List(CancellationToken cancellationToken)
    {
        var (tenantId, _, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyDatabasesResponse>(error);
        return Ok(service.List(tenantId));
    }

    [HttpGet(ApiRoutes.OntologyDatabaseSchema)]
    [EndpointSummary("Read a database's tables, columns and keys (read-only)")]
    public async Task<ActionResult<OntologyDatabaseSchemaResponse>> Schema(string name, CancellationToken cancellationToken)
    {
        var (tenantId, _, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyDatabaseSchemaResponse>(error);
        var result = await service.SchemaAsync(tenantId, name, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyDatabaseSchemaResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyDatabasePack)]
    [EndpointSummary("Create a draft pack from chosen tables of a database")]
    public async Task<ActionResult<ImportOntologyResponse>> CreatePack(
        [FromBody] CreatePackFromDatabaseRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ImportOntologyResponse>(error);
        var result = await service.CreatePackAsync(tenantId, userId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ImportOntologyResponse>(result.Error!);
    }
}
