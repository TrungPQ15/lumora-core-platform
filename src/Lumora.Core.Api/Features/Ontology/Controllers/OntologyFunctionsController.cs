using Lumora.Core.Api.Constants;
using Lumora.Core.Application.Features.Ontology.Contracts;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Ontology.Controllers;

// The LumoraOntology function catalog, narrowed to the function tools the current tenant offers its agents.
[ApiController]
[Authorize(Policy = Permissions.Agent.View)]
[Route(ApiRoutes.OntologyFunctions)]
public sealed class OntologyFunctionsController(IOntologyFunctionRegistry functions, ICurrentTenantService currentTenant) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("List the LumoraOntology functions this tenant's agents can be allowed to call")]
    public async Task<ActionResult<IReadOnlyList<OntologyFunctionResponse>>> List(CancellationToken cancellationToken)
    {
        var catalog = currentTenant.TenantId is Guid tenantId
            ? await functions.CatalogForTenantAsync(tenantId, cancellationToken)
            : functions.Catalog;
        return Ok(catalog.Select(OntologyFunctionResponse.From).ToArray());
    }
}
