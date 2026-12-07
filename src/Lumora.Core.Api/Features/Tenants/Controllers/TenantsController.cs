using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Api.Features.Shared.Attributes;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Tenants.Contracts;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Features.Tenants.Queries;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Tenants.Controllers;

[ApiController]
[Authorize]
[TenantScopeOptional]
[Route(ApiRoutes.Tenants)]
public sealed class TenantsController(
    ITenantQueryService tenantQueryService,
    ITenantManagementService tenantManagementService,
    ITenantMembershipManagementService tenantMembershipManagementService) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet(ApiRoutes.ResolveTenant)]
    [EndpointSummary("Resolve tenant configuration from a host")]
    [EndpointDescription("Returns active tenant branding and access mode for the supplied domain or host.")]
    public async Task<ActionResult<TenantResolutionResponse>> Resolve(
        [FromQuery] ResolveTenantByHostQuery query,
        CancellationToken cancellationToken)
    {
        var result = await tenantQueryService.ResolveByHostAsync(query, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<TenantResolutionResponse>(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.View)]
    [HttpGet]
    [EndpointSummary("List tenants")]
    [EndpointDescription("Returns a paginated tenant catalog with active-domain and active-member counts.")]
    public async Task<ActionResult<PagedResult<TenantListItemResponse>>> List(
        [FromQuery] PageQuery query,
        CancellationToken cancellationToken)
    {
        var result = await tenantManagementService.ListAsync(query, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<PagedResult<TenantListItemResponse>>(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.View)]
    [HttpGet("{tenantId:guid}")]
    [EndpointSummary("Get tenant details")]
    [EndpointDescription("Returns tenant identity, access mode, branding, active state, and configured domains.")]
    public async Task<ActionResult<TenantManagementResponse>> GetById(
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var result = await tenantManagementService.GetByIdAsync(tenantId, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<TenantManagementResponse>(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.Create)]
    [HttpPost]
    [EndpointSummary("Create a tenant")]
    [EndpointDescription("Creates a tenant with Public or Private access and optional primary-color branding.")]
    public async Task<ActionResult<TenantManagementResponse>> Create(
        [FromBody] CreateTenantRequest request,
        CancellationToken cancellationToken)
    {
        var result = await tenantManagementService.CreateAsync(request, cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(GetById), new { tenantId = result.Value!.Id }, result.Value)
            : this.ToErrorResult<TenantManagementResponse>(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.Update)]
    [HttpPut("{tenantId:guid}")]
    [EndpointSummary("Update a tenant")]
    [EndpointDescription("Updates tenant identity, access mode and branding. Status changes require the activate/deactivate action.")]
    public async Task<ActionResult<TenantManagementResponse>> Update(
        Guid tenantId,
        [FromBody] UpdateTenantRequest request,
        CancellationToken cancellationToken)
    {
        var result = await tenantManagementService.UpdateAsync(tenantId, request, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<TenantManagementResponse>(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.Delete)]
    [HttpDelete("{tenantId:guid}")]
    [EndpointSummary("Deactivate a tenant")]
    [EndpointDescription("Soft-deactivates a tenant without deleting its domains, memberships, or related records.")]
    public async Task<IActionResult> Deactivate(
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var result = await tenantManagementService.DeactivateAsync(tenantId, cancellationToken);
        return result.IsSuccess
            ? NoContent()
            : this.ToErrorResult(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.Activate)]
    [HttpPost("{tenantId:guid}/activate")]
    [EndpointSummary("Reactivate a tenant without changing memberships or domains")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Activate(Guid tenantId, CancellationToken cancellationToken)
    {
        var result = await tenantManagementService.ActivateAsync(tenantId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.Deactivate)]
    [HttpPost("{tenantId:guid}/deactivate")]
    [EndpointSummary("Deactivate a tenant while retaining its data")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeactivateStatus(Guid tenantId, CancellationToken cancellationToken)
    {
        var result = await tenantManagementService.DeactivateAsync(tenantId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.ManageDomains)]
    [HttpPost("{tenantId:guid}/domains")]
    [EndpointSummary("Add a tenant domain")]
    [EndpointDescription("Adds a normalized host name and optionally makes it the tenant's primary domain.")]
    public async Task<ActionResult<TenantDomainManagementResponse>> AddDomain(
        Guid tenantId,
        [FromBody] CreateTenantDomainRequest request,
        CancellationToken cancellationToken)
    {
        var result = await tenantManagementService.AddDomainAsync(tenantId, request, cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(GetById), new { tenantId }, result.Value)
            : this.ToErrorResult<TenantDomainManagementResponse>(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.ManageDomains)]
    [HttpPut("{tenantId:guid}/domains/{domainId:guid}")]
    [EndpointSummary("Update a tenant domain")]
    [EndpointDescription("Changes a domain host, active state, or primary-domain selection.")]
    public async Task<ActionResult<TenantDomainManagementResponse>> UpdateDomain(
        Guid tenantId,
        Guid domainId,
        [FromBody] UpdateTenantDomainRequest request,
        CancellationToken cancellationToken)
    {
        var result = await tenantManagementService.UpdateDomainAsync(
            tenantId,
            domainId,
            request,
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<TenantDomainManagementResponse>(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.ManageDomains)]
    [HttpDelete("{tenantId:guid}/domains/{domainId:guid}")]
    [EndpointSummary("Remove a tenant domain")]
    [EndpointDescription("Removes a domain assignment and promotes another active domain if needed.")]
    public async Task<IActionResult> RemoveDomain(
        Guid tenantId,
        Guid domainId,
        CancellationToken cancellationToken)
    {
        var result = await tenantManagementService.RemoveDomainAsync(tenantId, domainId, cancellationToken);
        return result.IsSuccess
            ? NoContent()
            : this.ToErrorResult(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.ManageMembers)]
    [HttpGet("{tenantId:guid}/member-candidates")]
    [EndpointSummary("Accounts that can be added to the tenant")]
    [EndpointDescription("Active, verified accounts that are not members yet, matching the search (name or email); at most 20.")]
    public async Task<ActionResult<IReadOnlyList<TenantMemberCandidateResponse>>> ListMemberCandidates(
        Guid tenantId,
        [FromQuery] string? search,
        CancellationToken cancellationToken)
    {
        var result = await tenantMembershipManagementService.ListCandidatesAsync(tenantId, search, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<IReadOnlyList<TenantMemberCandidateResponse>>(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.ManageMembers)]
    [HttpGet("{tenantId:guid}/members")]
    [EndpointSummary("List tenant memberships")]
    [EndpointDescription("Returns a paginated, searchable list of tenant membership states for managers.")]
    public async Task<ActionResult<PagedResult<TenantManagementMemberResponse>>> ListMembers(
        Guid tenantId,
        [FromQuery] PageQuery query,
        CancellationToken cancellationToken)
    {
        var result = await tenantMembershipManagementService.ListAsync(
            tenantId,
            query,
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<PagedResult<TenantManagementMemberResponse>>(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.ManageMembers)]
    [HttpPost("{tenantId:guid}/members")]
    [EndpointSummary("Add a tenant member")]
    [EndpointDescription("Assigns an existing account; unverified users remain invited until email verification.")]
    public async Task<ActionResult<TenantManagementMemberResponse>> AddMember(
        Guid tenantId,
        [FromBody] AddTenantMemberRequest request,
        CancellationToken cancellationToken)
    {
        var result = await tenantMembershipManagementService.AddAsync(tenantId, request, cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(
                nameof(ListMembers),
                new { tenantId, page = 1, pageSize = 20, searchTerm = result.Value!.Email },
                result.Value)
            : this.ToErrorResult<TenantManagementMemberResponse>(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.ManageMembers)]
    [HttpPut("{tenantId:guid}/members/{userId:guid}")]
    [EndpointSummary("Update a tenant membership")]
    [EndpointDescription("Changes membership status or selects the user's default active tenant.")]
    public async Task<ActionResult<TenantManagementMemberResponse>> UpdateMember(
        Guid tenantId,
        Guid userId,
        [FromBody] UpdateTenantMemberRequest request,
        CancellationToken cancellationToken)
    {
        var result = await tenantMembershipManagementService.UpdateAsync(
            tenantId,
            userId,
            request,
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<TenantManagementMemberResponse>(result.Error!);
    }

    [Authorize(Policy = Permissions.Tenant.ManageMembers)]
    [HttpDelete("{tenantId:guid}/members/{userId:guid}")]
    [EndpointSummary("Remove a tenant member")]
    [EndpointDescription("Marks the membership as removed without deleting the user account or tenant history.")]
    public async Task<IActionResult> RemoveMember(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var result = await tenantMembershipManagementService.RemoveAsync(tenantId, userId, cancellationToken);
        return result.IsSuccess
            ? NoContent()
            : this.ToErrorResult(result.Error!);
    }
}
