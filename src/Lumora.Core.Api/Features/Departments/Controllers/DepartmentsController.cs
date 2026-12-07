using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Departments;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Departments.Controllers;

/// <summary>The current tenant's departments and their members.</summary>
[ApiController]
[Authorize]
[Route(ApiRoutes.Departments)]
public sealed class DepartmentsController(IDepartmentService service, ICurrentTenantService currentTenant) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.Department.View)]
    [EndpointSummary("List the tenant's departments with their member counts")]
    public async Task<ActionResult<IReadOnlyList<DepartmentResponse>>> List(CancellationToken cancellationToken) =>
        currentTenant.TenantId is Guid tenantId
            ? Ok(await service.ListAsync(tenantId, cancellationToken))
            : this.ToErrorResult<IReadOnlyList<DepartmentResponse>>(AgentErrors.TenantContextRequired);

    [HttpPost]
    [Authorize(Policy = Permissions.Department.Manage)]
    [EndpointSummary("Create a department, optionally under a parent")]
    public Task<ActionResult<DepartmentResponse>> Create(SaveDepartmentRequest request, CancellationToken cancellationToken) =>
        Run(tenantId => service.CreateAsync(tenantId, request, cancellationToken), created: true);

    [HttpPut("{departmentId:guid}")]
    [Authorize(Policy = Permissions.Department.Manage)]
    [EndpointSummary("Rename a department, change its description or move it under another parent")]
    public Task<ActionResult<DepartmentResponse>> Update(Guid departmentId, SaveDepartmentRequest request,
        CancellationToken cancellationToken) =>
        Run(tenantId => service.UpdateAsync(tenantId, departmentId, request, cancellationToken));

    [HttpDelete("{departmentId:guid}")]
    [Authorize(Policy = Permissions.Department.Manage)]
    [EndpointSummary("Delete a department without sub-departments; its memberships are removed")]
    public async Task<IActionResult> Delete(Guid departmentId, CancellationToken cancellationToken)
    {
        if (currentTenant.TenantId is not Guid tenantId) return this.ToErrorResult(AgentErrors.TenantContextRequired);
        var result = await service.DeleteAsync(tenantId, departmentId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet("user-paths")]
    [Authorize(Policy = Permissions.Department.View)]
    [EndpointSummary("Each user's departments as dot-joined paths (for example Sales.North), for people lists")]
    public Task<ActionResult<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>> UserPaths([FromQuery] Guid[] userIds,
        CancellationToken cancellationToken) =>
        Run(tenantId => service.GetUserPathsAsync(tenantId, userIds, cancellationToken));

    [HttpGet("{departmentId:guid}/members")]
    [Authorize(Policy = Permissions.Department.View)]
    [EndpointSummary("List a department's members (search, paged)")]
    public Task<ActionResult<PagedResult<DepartmentMemberResponse>>> Members(Guid departmentId,
        [FromQuery] DepartmentMembersQuery query, CancellationToken cancellationToken) =>
        Run(tenantId => service.ListMembersAsync(tenantId, departmentId, query, cancellationToken));

    [HttpGet("{departmentId:guid}/member-candidates")]
    [Authorize(Policy = Permissions.Department.Manage)]
    [EndpointSummary("Search the tenant's active members who are not in the department yet")]
    public Task<ActionResult<IReadOnlyList<DepartmentMemberCandidateResponse>>> Candidates(Guid departmentId,
        [FromQuery] string? searchTerm, [FromQuery] bool includeAssigned, CancellationToken cancellationToken) =>
        Run(tenantId => service.ListCandidatesAsync(tenantId, departmentId, searchTerm, includeAssigned, cancellationToken));

    [HttpPost("{departmentId:guid}/members/{userId:guid}/transfer")]
    [Authorize(Policy = Permissions.Department.Manage)]
    [EndpointSummary("Move a member to another department (a person is in one department at a time)")]
    public async Task<IActionResult> Transfer(Guid departmentId, Guid userId, TransferDepartmentMemberRequest request,
        CancellationToken cancellationToken)
    {
        if (currentTenant.TenantId is not Guid tenantId) return this.ToErrorResult(AgentErrors.TenantContextRequired);
        var result = await service.TransferMemberAsync(tenantId, departmentId, userId, request, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPost("{departmentId:guid}/members")]
    [Authorize(Policy = Permissions.Department.Manage)]
    [EndpointSummary("Add several members to a department at once")]
    public Task<ActionResult<AddDepartmentMembersResponse>> AddMembers(Guid departmentId, AddDepartmentMembersRequest request,
        CancellationToken cancellationToken) =>
        Run(tenantId => service.AddMembersAsync(tenantId, departmentId, request, cancellationToken));

    [HttpDelete("{departmentId:guid}/members/{userId:guid}")]
    [Authorize(Policy = Permissions.Department.Manage)]
    [EndpointSummary("Remove a member from a department")]
    public async Task<IActionResult> RemoveMember(Guid departmentId, Guid userId, CancellationToken cancellationToken)
    {
        if (currentTenant.TenantId is not Guid tenantId) return this.ToErrorResult(AgentErrors.TenantContextRequired);
        var result = await service.RemoveMemberAsync(tenantId, departmentId, userId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    private async Task<ActionResult<T>> Run<T>(Func<Guid, Task<Lumora.Core.Application.Common.Result<T>>> action,
        bool created = false)
    {
        if (currentTenant.TenantId is not Guid tenantId) return this.ToErrorResult<T>(AgentErrors.TenantContextRequired);
        var result = await action(tenantId);
        if (!result.IsSuccess) return this.ToErrorResult<T>(result.Error!);
        return created ? StatusCode(StatusCodes.Status201Created, result.Value) : Ok(result.Value);
    }
}
